using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VNM.TimeTracker.Application;
using VNM.TimeTracker.Domain;

namespace VNM.TimeTracker.Desktop;

public partial class MainViewModel : ObservableObject
{
    private const string PeriodWarning = "Дата начала периода не может быть позже даты окончания.";

    private readonly IOrderService orders;
    private readonly IWorkEditor works;

    private readonly IEmployeeService employees;
    private readonly IWorkTypeService workTypes;
    private readonly IReportService reports;

    public MainViewModel(IOrderService orders, IWorkEditor works, IEmployeeService employees,
        IWorkTypeService workTypes, IReportService reports, IRoleQueries queries)
    {
        this.orders = orders;
        this.works = works;
        this.employees = employees;
        this.workTypes = workTypes;
        this.reports = reports;
        this.queries = queries;
        // A full reload publishes the journal once, together with the other screen properties.
        Summary.SelectionChanged += () => { if (!loadingReport) UpdateJournal(); };
        bool invalidPeriod = false;
        Summary.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(ReportSelection.InvalidPeriod) || invalidPeriod == Summary.InvalidPeriod)
                return;
            invalidPeriod = Summary.InvalidPeriod;
            if (invalidPeriod && Economist)
            {
                SuccessNotice = false;
                Message = PeriodWarning;
            }
            else if (Message == PeriodWarning) Message = "";
        };
    }

    private IReadOnlyList<ReportRow> journal = [];
    private bool journalReady;
    private bool loadingReport;
    private bool journalLoading;
    private long journalVersion;
    private long viewVersion;
    private readonly IRoleQueries queries;
    private ILookup<string, OverviewWork>? overviewByOrder;
    private long roleVersion;
    public long RoleVersion => roleVersion;
    public Task RoleChange { get; private set; } = Task.CompletedTask;
    public bool CanExport(long version) => version == roleVersion && Access.Allows(Role, Operation.Export) && Ready && Summary.CanExport;

    private const string Denied = Access.Denied;
    public UserRole Role => (UserRole)RoleIndex;
    [ObservableProperty] private Employee[] engineers = [];
    [ObservableProperty] private WorkType[] types = [];
    private const string DepartmentHint = "Для нового исполнителя введите или выберите подразделение.";
    public string DirectoryHint => People != null || match == NameMatch.ChooseId ? "Выберите исполнителя по подразделению и ID."
        : ShowEmployeeConfirmation ? "Такое ФИО есть в другом отделе. Выберите исполнителя из списка или подтвердите создание тёзки."
        : Kinds != null ? "Выберите тип работы по ID."
        : NeedsDepartment ? DepartmentHint
        : string.IsNullOrWhiteSpace(EmployeeText) ? "Введите данные или выберите исполнителя, подразделение и тип работы из списков."
        : "Введите данные или выберите их из списков. У каждого заказа свой черновик.";

    private bool Assigned => People == null && Kinds == null && !NeedsDepartment && !NeedsEmployeeChoice &&
        !string.IsNullOrWhiteSpace(EmployeeText) && !string.IsNullOrWhiteSpace(TypeText);
    public bool CanAdd => Editable && Engineer && Assigned &&
        !string.IsNullOrWhiteSpace(TaskName) && (!NeedsHours || !string.IsNullOrWhiteSpace(Hours)) &&
        StateIndex >= 0 && StateIndex < States.Length && Started != null && (!NeedsEnd || Finished != null);
    private void UpdateAssignment()
    {
        OnPropertyChanged(nameof(CanAdd));
        OnPropertyChanged(nameof(DirectoryHint));
        OnPropertyChanged(nameof(EmployeePick));
        OnPropertyChanged(nameof(TypePick));
        OnPropertyChanged(nameof(CanEnterDepartment));
        OnPropertyChanged(nameof(DepartmentText));
        OnPropertyChanged(nameof(DepartmentId));
    }

    public string[] Roles { get; } = ["Руководитель", "Инженер", "Экономист"];
    public string[] States { get; } = ["В работе", "Приостановлена", "Завершена", "Отменена"];

    [ObservableProperty] private int roleIndex;
    [ObservableProperty] private Order[] items = [];
    [ObservableProperty] private Order? selected;
    [ObservableProperty] private string number = "";
    [ObservableProperty] private string designation = "";
    [ObservableProperty] private string title = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanAdd))] private string taskName = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanAdd))] private string hours = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanAdd))] private int stateIndex = (int)WorkState.Completed;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanAdd))] private DateTime? started = DateTime.Today;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanAdd))] private DateTime? finished = DateTime.Today;
    private string message = "";
    public string Message
    {
        get => message;
        set
        {
            if (value.Length == 0) SuccessNotice = false;
            // Repeating the same validation message starts a new display interval.
            if (!SetProperty(ref message, value) && value.Length != 0) OnPropertyChanged();
        }
    }
    [ObservableProperty] private bool ready;
    [ObservableProperty] private bool confirming;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Available))] private bool busy;
    public bool Available => !Busy;
    [ObservableProperty] private string syncLabel = "";

    [ObservableProperty] private string orderQuery = "";
    [ObservableProperty] private int orderFilter;
    [ObservableProperty] private Order[] visibleOrders = [];
    public string[] Filters { get; } = ["Все заказы", "Открытые", "Закрытые"];
    public string OrderCount => $"Найдено {VisibleOrders.Length} из {Items.Length}";
    public string CurrentOrder => Selected is null ? "Заказ не выбран" : $"№ {Selected.Number}  ·  {Selected.Name}";

    // Filtering may clear the ListBox selection. Only a deliberate choice changes the journal.
    public Order? HighlightedOrder
    {
        get => Selected != null && VisibleOrders.Contains(Selected) ? Selected : null;
        set
        {
            if (!Busy && value != null && VisibleOrders.Contains(value)) Selected = value;
        }
    }

    private bool resettingOrderFilters;

    partial void OnOrderQueryChanged(string? oldValue, string newValue)
    {
        if (resettingOrderFilters) return;
        var previous = oldValue?.Trim() ?? "";
        var query = newValue.Trim();
        if (query.Equals(previous, StringComparison.OrdinalIgnoreCase)) return;

        // Adding text only removes matches. Backspace and replacement need the original list.
        FilterOrders(query.StartsWith(previous, StringComparison.OrdinalIgnoreCase));
    }

    partial void OnOrderFilterChanged(int oldValue, int newValue)
    {
        if (!resettingOrderFilters) FilterOrders(oldValue == 0);
    }

    partial void OnItemsChanged(Order[] value) => FilterOrders();

    private void FilterOrders(bool narrow = false)
    {
        string query = OrderQuery.Trim();
        var source = narrow ? VisibleOrders : Items;
        bool Match(string field) => query.Length == 0 || field.Contains(query, StringComparison.OrdinalIgnoreCase);
        VisibleOrders = query.Length == 0 && OrderFilter == 0 ? Items : source.Where(o =>
            (OrderFilter == 0 || (OrderFilter == 2) == o.IsCompleted) &&
            (Match(o.Number) || Match(o.Designation) || Match(o.Name))).ToArray();
        if (HighlightedOrder == null) Confirming = false;
        OnPropertyChanged(nameof(CanConfirmClose));
        OnPropertyChanged(nameof(OrderCount));
        OnPropertyChanged(nameof(OrderListHint));
        OnPropertyChanged(nameof(HighlightedOrder));
    }

    [RelayCommand]
    private void ClearFilters()
    {
        if (OrderQuery.Length == 0 && OrderFilter == 0) return;
        resettingOrderFilters = true;
        try
        {
            OrderQuery = "";
            OrderFilter = 0;
        }
        finally { resettingOrderFilters = false; }
        FilterOrders();
    }

    public bool Manager => Access.Allows(Role, Operation.Create);
    public bool Engineer => Access.Allows(Role, Operation.Add);
    public bool Economist => Access.Allows(Role, Operation.Report);
    public bool ShowSingleOrder => Manager || Engineer;
    public string JournalTitle => Economist ? "Завершённые работы по выбранным заказам" : "Работы по заказу";
    private bool loadFailed;
    private bool Loading => !Ready && !loadFailed;
    public string OrderListHint => !Enum.IsDefined(Role) ? Denied : Loading ? "Загрузка…" :
        !Ready ? "Заказы недоступны" :
        Items.Length > 0 ? "Нет совпадений. Сбросьте фильтры." :
        Manager ? "Создайте первый заказ" : "Заказов пока нет";

    partial void OnBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(EmptyHint));
        OnPropertyChanged(nameof(OrderListHint));
    }

    public string EmptyHint => !Enum.IsDefined(Role) ? Denied : Loading ? "Загрузка…" :
        !Ready ? "Данные недоступны. Нажмите «Обновить»." :
        !Economist && journalLoading ? "Загрузка журнала…" :
        !Economist && Selected != null && !journalReady ? "Журнал недоступен. Нажмите «Обновить»." :
        Economist ? Summary switch
    {
        { InvalidPeriod: true } => "Проверьте даты отчёта",
        { SelectedCount: 0 } => "Выберите заказы для отчёта",
        { HasFilters: true } => "Нет работ по заданным условиям. Измените даты или сбросьте фильтры.",
        _ => "В выбранных заказах ещё нет завершённых работ"
    } : Selected != null ? "В заказе пока нет работ" :
        Items.Length == 0 ? "" : "Выберите заказ";
    public ReportSelection Summary { get; } = new();
    public bool CanConfirmClose => Manager && Editable && HighlightedOrder != null;
    public bool Editable => Ready && journalReady && Selected is { IsCompleted: false };
    public bool NeedsHours => StateIndex == (int)WorkState.Completed;
    public bool NeedsEnd => StateIndex is (int)WorkState.Completed or (int)WorkState.Cancelled;
    public string Heading => RoleIndex switch
    {
        1 => "Журнал работ", 2 => "Отчёт по завершённым работам", _ => "Управление заказами"
    };
    public string Status => Selected switch
    {
        null => "Нет заказа", _ when !journalReady => "—",
        { IsCompleted: true } => "Закрыт", _ => "Открыт"
    };
    public string Total => !journalReady || Selected is null ? "—" : Format(Report.JournalTotal(journal, Selected.Number));
    public string Overall => Dashboard.Hours;
    private static string Format(decimal value) => value.ToString("0.##", CultureInfo.GetCultureInfo("ru-RU")) + " ч";

    public IEnumerable<object> Rows
    {
        get
        {
            bool report = Economist;
            bool canEdit = Engineer && Editable && !Editing;
            return (report ? Summary.CompletedWorks : journal)
                .Select(row => new JournalRow(row, report, canEdit, States));
        }
    }

    // WPF enumerates the source, but only visible cells need formatted dates and hours.
    private sealed class JournalRow(ReportRow row, bool report, bool canEdit, string[] states)
    {
        private Work Work => row.Work;
        public int WorkId => Work.Id;
        public bool CanEdit => canEdit && Work.State is WorkState.InProgress or WorkState.Paused;
        public string Name => report ? $"№ {Work.OrderNumber}  ·  {Work.Name}" : Work.Name;
        public string EmployeeName => row.EmployeeName;
        public string Department => row.DepartmentName;
        public string WorkTypeName => row.WorkTypeName;
        public WorkState StateCode => Work.State;
        public string State => states[(int)Work.State];
        public string Time => Format(Work.Hours);
        public string Dates => $"{Work.Started:dd.MM.yyyy} → {Work.Finished?.ToString("dd.MM.yyyy") ?? "—"}";
    }

    private void UpdateScreen(bool keepRows = false)
    {
        Confirming = false;
        if (Ready || Busy) Message = "";
        OnPropertyChanged(nameof(Manager));
        OnPropertyChanged(nameof(Engineer));
        OnPropertyChanged(nameof(Economist));
        OnPropertyChanged(nameof(ShowSingleOrder));
        OnPropertyChanged(nameof(JournalTitle));
        OnPropertyChanged(nameof(Heading));
        OnPropertyChanged(nameof(Editable));
        OnPropertyChanged(nameof(CanConfirmClose));
        UpdateAssignment();
        OnPropertyChanged(nameof(HighlightedOrder));
        OnPropertyChanged(nameof(CurrentOrder));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(Total));
        OnPropertyChanged(nameof(Overall));
        if (keepRows) OnPropertyChanged(nameof(EmptyHint));
        else UpdateJournal();
    }

    private void UpdateJournal()
    {
        OnPropertyChanged(nameof(EmptyHint));
        OnPropertyChanged(nameof(Rows));
    }

    partial void OnRoleIndexChanging(int value)
    {
        if (Engineer && Ready) RememberDraft(Selected);
        if (Manager)
        {
            orderDraft = (Number, Designation, Title);
            savedManualNumber = manualNumber;
        }
    }

    partial void OnRoleIndexChanged(int value)
    {
        (Number, Designation, Title) = Manager ? orderDraft : ("", "", "");
        manualNumber = Manager && savedManualNumber;
        var number = Selected?.Number ?? retryNumber;
        roleVersion++;
        viewVersion++;
        journalVersion++;
        Busy = false;
        loadFailed = false;
        Ready = journalReady = journalLoading = false;
        journal = [];
        ResetWork();
        DepartmentOptions = [];
        Engineers = [];
        Types = [];
        overviewByOrder = null;
        Summary.Invalidate();
        Summary.ResetFiltersCommand.Execute(null);
        Summary.Load([]);
        Message = "";
        SyncLabel = "";
        OnPropertyChanged(nameof(OrderListHint));
        OnPropertyChanged(nameof(WorkspaceLabel));
        UpdateScreen();
        if (!Enum.IsDefined(Role))
        {
            RoleChange = Task.CompletedTask;
            retryNumber = number;
            Items = [];
            Selected = null;
            ApplyOverview([]);
            SuccessNotice = false;
            Message = Denied;
            return;
        }
        RoleChange = startedLoading ? RunAsync(number) : Task.CompletedTask;
    }

    private (string Number, string Designation, string Title) orderDraft = ("", "", "");
    private bool startedLoading;
    private bool manualNumber, savedManualNumber;
    partial void OnNumberChanged(string value) => manualNumber = true;

    private void SuggestNumber(Order[] list)
    {
        if (!Manager || manualNumber) return;
        var used = list.Select(o => o.Number).ToHashSet(StringComparer.Ordinal);
        int next = list.Count(o => !o.IsCompleted) + 1;
        while (used.Contains(next.ToString(CultureInfo.InvariantCulture))) next++;
        Number = next.ToString(CultureInfo.InvariantCulture);
        manualNumber = false;
    }

    partial void OnOverviewChanged(bool value)
    {
        viewVersion++;
        if (Ready) Message = "";
    }

    partial void OnStateIndexChanged(int value)
    {
        OnPropertyChanged(nameof(NeedsEnd));
        OnPropertyChanged(nameof(NeedsHours));
    }
    partial void OnSelectedChanging(Order? oldValue, Order? newValue)
    {
        if (!Busy) RememberDraft(oldValue);
    }

    partial void OnSelectedChanged(Order? value)
    {
        if (Busy) return;
        OpenEditor(value);
        long version = ++journalVersion;
        journalReady = false;
        journalLoading = value != null && Ready && ShowSingleOrder;
        journal = [];
        UpdateScreen();
        if (journalLoading && value != null) _ = LoadJournalAsync(value, version);
    }

    private void ApplyOverview(IReadOnlyList<OverviewWork> rows)
    {
        // Economists never open the journal. Keep the per-order index only for journal users.
        overviewByOrder = ShowSingleOrder ? rows.ToLookup(row => row.OrderNumber) : null;
        Dashboard = new DashboardSnapshot(Items, rows);
        OnPropertyChanged(nameof(Overall));
    }

    private static OverviewWork ToOverview(ReportRow row) =>
        new(row.Work.Id, row.Work.OrderNumber, row.Work.Name, row.Work.Finished, row.Work.Hours, row.WorkTypeName);

    private static bool MatchesJournal(IReadOnlyList<OverviewWork> overview, string number,
        IReadOnlyList<ReportRow> rows) =>
        overview.Where(r => r.OrderNumber == number).SequenceEqual(
            rows.Where(r => r.Work.State == WorkState.Completed)
                .Select(ToOverview));

    private static bool ContainsAllOrders(IEnumerable<Order> list, IReadOnlyList<OverviewWork> rows)
    {
        var numbers = list.Select(o => o.Number).ToHashSet();
        return rows.All(row => numbers.Contains(row.OrderNumber));
    }

    // Bracket the overview read with order lists. Retry the reads once, never a write.
    private async Task<(Order[] Orders, IReadOnlyList<OverviewWork> Rows)> ReadOverviewAsync(
        UserRole role, long epoch, Order[] list)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var rows = await queries.OverviewAsync(role);
            if (epoch != roleVersion) return ([], []);
            var latest = (await orders.ListAsync(role)).ToArray();
            if (epoch != roleVersion) return ([], []);
            if (list.SequenceEqual(latest) && ContainsAllOrders(latest, rows)) return (latest, rows);
            list = latest;
        }
        throw new InvalidOperationException("Order list changed during overview refresh.");
    }

    private async Task LoadJournalAsync(Order order, long version)
    {
        long view = viewVersion;
        // Only the journal is pending. Navigation stays active even on slow connections.
        try
        {
            var rows = await queries.JournalAsync(Role, order.Number);
            if (version != journalVersion) return;
            IReadOnlyList<OverviewWork>? refreshed = null;
            // Publish the new overview only after checking the order list.
            if (overviewByOrder == null || !overviewByOrder[order.Number].SequenceEqual(
                rows.Where(r => r.Work.State == WorkState.Completed).Select(ToOverview)))
            {
                var overview = await queries.OverviewAsync(Role);
                if (version != journalVersion) return;
                if (!MatchesJournal(overview, order.Number, rows))
                {
                    rows = await queries.JournalAsync(Role, order.Number);
                    if (version != journalVersion) return;
                    if (!MatchesJournal(overview, order.Number, rows))
                        throw new InvalidOperationException("Journal changed during refresh.");
                }
                refreshed = overview;
            }
            // A different client can close an order without changing a single work row.
            var latest = await orders.ListAsync(Role);
            if (version != journalVersion) return;
            var current = latest.FirstOrDefault(o => o.Number == order.Number);
            if (current == null)
                throw new InvalidOperationException("Selected order is no longer available.");
            if (!Items.SequenceEqual(latest) || refreshed != null && !ContainsAllOrders(latest, refreshed))
            {
                // Refresh the list, filters and dashboard together, retaining the editor draft.
                await RunAsync(order.Number);
                return;
            }
            if (refreshed != null) ApplyOverview(refreshed);
            journal = rows;
            journalReady = true;
        }
        catch (Exception error)
        {
            DiagnosticsLog.Write("Journal", error);
            if (version != journalVersion) return;
            if (view == viewVersion && InWorkspace && !Economist)
                Message = error is UnauthorizedAccessException ? Denied : "Не удалось загрузить журнал. Нажмите «Обновить».";
        }

        journalLoading = false;
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(Editable));
        OnPropertyChanged(nameof(CanConfirmClose));
        OnPropertyChanged(nameof(CanAdd));
        OnPropertyChanged(nameof(Total));
        UpdateJournal();
    }

    private void ResetWork()
    {
        OriginalWork = null;
        creation = null;
        TaskName = Hours = "";
        Executor = null;
        SelectedType = null;
        editorDay = DateTime.Today;
        Started = Finished = editorDay;
        StateIndex = (int)WorkState.Completed;
    }

    internal Func<Task>? PrepareDatabase { get; set; }
    internal event Action? RefreshStarting;
    internal event Action? RefreshFinished;

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (Busy) return;
        RefreshStarting?.Invoke();
        try { await RunAsync(Selected?.Number ?? retryNumber); }
        finally { RefreshFinished?.Invoke(); }
    }

    private async Task<bool> RunAsync(string? number, Func<Task>? save = null, string success = "",
        bool allowRetry = true)
    {
        // The single internal retry continues the same busy interval. All public entries use allowRetry=true.
        if (Busy && allowRetry) return false;
        if (!Enum.IsDefined(Role)) { Message = Denied; return false; }
        startedLoading = true;
        long epoch = roleVersion;
        var role = Role;
        // A full refresh or save supersedes any pending selection, even for the same order.
        journalVersion++;
        journalLoading = false;
        loadFailed = false;
        SyncLabel = "";
        Busy = true;
        SuccessNotice = false;
        Message = "Загрузка…";
        OnPropertyChanged(nameof(EmptyHint));
        bool saved = false;
        bool overviewLoaded = false;
        string? rejection = null;
        const string readError = "Не удалось прочитать данные. Проверьте подключение и нажмите «Обновить».";
        string failure = save == null ? readError : "Не удалось подтвердить сохранение. Обновите список перед повтором.";
        try
        {
            if (save != null)
            {
                try
                {
                    await save();
                    if (epoch != roleVersion) return false;
                    saved = true;
                }
                catch (EmployeeChoiceRequired choice) when (epoch == roleVersion)
                {
                    People = choice.Candidates;
                    rejection = DirectoryHint;
                }
                catch (WorkTypeChoiceRequired choice) when (epoch == roleVersion)
                {
                    Kinds = choice.Candidates;
                    rejection = DirectoryHint;
                }
                catch (WorkVersionConflict)
                {
                    rejection = "Работа изменилась. Ввод сохранён. Сверьте журнал и откройте запись заново.";
                }
                catch (DuplicateWork error) { rejection = error.Message; }
                catch (ActiveWorksPreventClosure error) { rejection = error.Message; }
                catch (ArgumentException)
                {
                    rejection = "Проверьте поля формы, исполнителя, подразделение и тип работы.";
                }
                catch (InvalidOperationException)
                {
                    rejection = "Операция отклонена. Проверьте номер и статус заказа.";
                }
                // Reload the authoritative status after a conflict. Never replay a write.
                if (!saved) number = Selected?.Number;
                failure = readError;
            }

            if (epoch != roleVersion) return false;
            if (PrepareDatabase is { } prepare)
            {
                SyncLabel = "Проверка схемы базы…";
                await prepare();
                if (epoch != roleVersion) return false;
                PrepareDatabase = null;
                SyncLabel = "";
            }
            var list = (await orders.ListAsync(role)).ToArray();
            if (epoch != roleVersion) return false;
            IReadOnlyList<OverviewWork> overview = [];
            if (role != UserRole.Economist)
                (list, overview) = await ReadOverviewAsync(role, epoch, list);
            if (epoch != roleVersion) return false;
            var current = list.FirstOrDefault(o => o.Number == number) ?? list.FirstOrDefault();
            DepartmentOption[] units = [];
            Employee[] staff = [];
            WorkType[] types = [];
            if (role == UserRole.Engineer)
            {
                // A concurrent save may introduce an employee and a department together.
                // Read the referenced directory last so every employee already has a visible unit ID.
                staff = (await employees.ListAsync()).Where(e => e.IsActive && e.Role == UserRole.Engineer).ToArray();
                if (epoch != roleVersion) return false;
                units = (await works.DepartmentsAsync(role)).ToArray();
                if (epoch != roleVersion) return false;
                types = (await workTypes.ListAsync()).ToArray();
                if (epoch != roleVersion) return false;
            }

            IReadOnlyList<ReportRow> entries = [];
            if (role == UserRole.Economist)
            {
                failure = "Не удалось сформировать отчёт. Нажмите «Обновить».";
                IReadOnlyList<OrderReport> report;
                try
                {
                    report = await reports.BuildAsync(role, list.Select(o => o.Number).ToArray());
                }
                catch when (epoch == roleVersion)
                {
                    // Keep the independent overview available when the report cannot be read.
                    var fallback = await ReadOverviewAsync(role, epoch, list);
                    if (epoch != roleVersion) return false;
                    Items = fallback.Orders;
                    ApplyOverview(fallback.Rows);
                    overviewLoaded = true;
                    throw;
                }
                if (epoch != roleVersion) return false;
                // Use the unfiltered snapshot for both screens, including order status.
                var snapshot = report.Select(r => r with { Rows = r.Rows.ToArray() }).ToArray();
                list = snapshot.Select(r => r.Order).ToArray();
                current = list.FirstOrDefault(o => o.Number == number) ?? list.FirstOrDefault();
                overview = snapshot.SelectMany(r => r.Rows).Select(ToOverview).ToArray();
                loadingReport = true;
                try { Summary.Load(snapshot); }
                finally { loadingReport = false; }
            }
            else if (current != null)
            {
                failure = "Не удалось загрузить журнал. Нажмите «Обновить».";
                entries = await queries.JournalAsync(role, current.Number);
                if (epoch != roleVersion) return false;
                if (!MatchesJournal(overview, current.Number, entries))
                {
                    (list, overview) = await ReadOverviewAsync(role, epoch, list);
                    if (epoch != roleVersion) return false;
                    current = list.Single(o => o.Number == current.Number);
                    if (!MatchesJournal(overview, current.Number, entries))
                        throw new InvalidOperationException("Journal changed during refresh.");
                }
            }
            // An unchanged read must not reset selection or scroll in the grid.
            bool keepRows = save == null && Ready && ShowSingleOrder && Equals(Selected, current)
                && journalReady == (current != null) && journal.SequenceEqual(entries);
            bool wasEditing = Editing;
            journal = entries;
            journalReady = current != null && ShowSingleOrder;

            // Changing ItemsSource can clear two-way ComboBox selections synchronously.
            if (Ready) RememberDraft(Selected);
            if (!DepartmentOptions.SequenceEqual(units)) DepartmentOptions = units;
            if (!Engineers.SequenceEqual(staff)) Engineers = staff;
            if (!Types.SequenceEqual(types)) Types = types;
            if (!Items.SequenceEqual(list)) Items = list;
            SuggestNumber(list);
            Selected = current;
            OpenEditor(current);
            retryNumber = null;
            if (saved && HighlightedOrder == null) ClearFilters();
            ApplyOverview(overview);
            Ready = true;
            UpdateScreen(keepRows && wasEditing == Editing);
            SyncLabel = "";
            SuccessNotice = saved;
            Message = rejection ?? success;
            return rejection == null;
        }
        catch (Exception error)
        {
            DiagnosticsLog.Write(save == null ? "Refresh" : "SaveOrReload", error);
            if (epoch != roleVersion) return false;
            // EF may wrap provider errors in InvalidOperationException.
            var cause = error;
            while (cause is not Npgsql.NpgsqlException && cause.InnerException is { } inner)
                cause = inner;
            var transient = cause is Npgsql.NpgsqlException { IsTransient: true } or TimeoutException
                or System.Net.Sockets.SocketException;
            if (error is UnauthorizedAccessException) failure = Denied;
            else if (save == null)
            {
                failure = cause switch
                {
                    _ when error is DatabaseStartupException => error.Message,
                    Npgsql.PostgresException { SqlState: "28P01" or "28000" } =>
                        "Сервер отклонил вход. Проверьте пользователя и локальный ключ.",
                    Npgsql.PostgresException { SqlState: "3D000" } =>
                        "База данных не найдена. Проверьте имя базы и настройку сервера.",
                    Npgsql.PostgresException { SqlState: "42P01" or "42703" } =>
                        "Проверьте версию схемы базы и применение миграций.",
                    _ when transient => "Не удалось получить данные. Проверьте сервер и порт, затем нажмите «Обновить».",
                    _ => failure
                };
            }
            bool retryRead = allowRetry && save == null && transient && error is not DatabaseStartupException;
            if (!retryRead)
            {
                loadFailed = true;
                SyncLabel = "Данные недоступны";
            }
            if (Ready) RememberDraft(Selected);
            Ready = false;
            retryNumber = saved ? number : Selected?.Number ?? retryNumber;
            journalReady = false;
            journal = [];
            if (!overviewLoaded)
            {
                Items = [];
                ApplyOverview([]);
            }
            Summary.Invalidate();
            Selected = null;
            OpenEditor(null);
            UpdateScreen();
            // Only replay a read. A write may have committed even if the response was lost.
            if (retryRead)
            {
                SyncLabel = "Повтор чтения через 1 с…";
                await Task.Delay(TimeSpan.FromSeconds(1));
                if (epoch != roleVersion) return false;
                return await RunAsync(retryNumber, allowRetry: false);
            }
            Message = saved ? $"Изменения сохранены. {failure}" :
                rejection != null ? $"{rejection} {failure}" : failure;
            return saved;
        }
        finally { if (epoch == roleVersion) Busy = false; }
    }

    private bool AllowCommand(Operation operation)
    {
        if (Access.Allows(Role, operation)) return true;
        SuccessNotice = false;
        Message = Denied;
        return false;
    }

    [RelayCommand]
    private async Task CreateAsync()
    {
        if (!AllowCommand(Operation.Create) || !Ready || Busy) return;
        var order = new Order(Number.Trim(), Designation.Trim(), Title.Trim(), false);
        if (order.Number == "" || order.Name == "" || order.Designation == "")
        {
            SuccessNotice = false;
            Message = "Заполните номер, обозначение и название.";
            return;
        }
        if (Items.Any(o => o.Number == order.Number))
        {
            SuccessNotice = false;
            Message = "Этот номер уже занят.";
            return;
        }
        // The submitted number becomes part of the draft, even if proposed automatically.
        manualNumber = true;
        var submitted = (Number, Designation, Title);
        await RunAsync(order.Number, async () =>
        {
            await orders.CreateAsync(Role, order);
            // The manager may have left the editor before the write completed.
            if (orderDraft == submitted)
            {
                orderDraft = ("", "", "");
                savedManualNumber = false;
            }
            if (Manager && (Number, Designation, Title) == submitted)
            {
                Number = Designation = Title = "";
                manualNumber = false;
            }
        }, "Заказ создан.");
        if (Manager && Ready && !SuccessNotice && (Number, Designation, Title) == submitted &&
            Items.Any(o => o.Number == order.Number))
            Message = "Номер уже занят. Измените номер и повторите создание.";
    }

    [RelayCommand]
    private void Confirm() => Confirming = AllowCommand(Operation.Close) && CanConfirmClose && !Busy;

    [RelayCommand]
    private void Cancel() => Confirming = false;

    [RelayCommand]
    private async Task CloseAsync()
    {
        if (!AllowCommand(Operation.Close) || Busy || !Confirming || !CanConfirmClose || Selected is not { } order) return;
        await RunAsync(order.Number, () => orders.CompleteAsync(Role, order.Number), "Заказ закрыт.");
    }

    [RelayCommand]
    private async Task AddAsync()
    {
        if (!AllowCommand(Operation.Add) || !Editable || Busy || Selected is not { } order) return;
        if (string.IsNullOrWhiteSpace(TaskName) || StateIndex < 0 || StateIndex >= States.Length)
        {
            SuccessNotice = false;
            Message = "Укажите название работы и состояние.";
            return;
        }
        var state = (WorkState)StateIndex;
        // A hidden draft value must never overwrite hours recorded by an earlier release.
        decimal time = OriginalWork?.Hours ?? 0m;
        if (NeedsHours)
        {
            var input = Hours.Trim().Replace(',', '.');
            if (input.EndsWith('.') || input.Contains('\0') ||
                !decimal.TryParse(input, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out time)
                || time <= 0m || time > 99999999.99m || (input.Contains('.') && input.Length - input.IndexOf('.') > 3))
            {
                SuccessNotice = false;
                Message = "Введите корректное количество часов.";
                return;
            }
        }
        if (Started is not DateTime start || (NeedsEnd && (Finished is null || Finished < start)))
        {
            SuccessNotice = false;
            Message = "Проверьте даты. Окончание не может быть раньше начала.";
            return;
        }
        if (!Assigned)
        {
            SuccessNotice = false;
            Message = NeedsDepartment || NeedsEmployeeChoice ? DirectoryHint : "Выберите исполнителя и тип работы.";
            return;
        }
        var original = OriginalWork;
        var work = new Work(original?.Id ?? 0, TaskName.Trim(), SelectedType?.Id ?? 0, time,
            order.Number, Executor?.Id ?? 0, state,
            DateOnly.FromDateTime(start), NeedsEnd ? DateOnly.FromDateTime(Finished!.Value) : null);
        var request = new WorkInput(work, Executor == null ? EmployeeText.Trim() : null,
            SelectedType == null ? TypeText.Trim() : null, Executor == null ? EnteredDepartment : null);
        var submitted = CurrentDraft();
        await RunAsync(order.Number, async () =>
        {
            if (original == null) await works.CreateWorkAsync(Role, request);
            else await works.UpdateWorkAsync(Role, original, request);
            // Drop only the saved draft, even if a role change moved it into the cache.
            if (drafts.TryGetValue(order.Number, out var cached) && cached == submitted)
            {
                if (submitted.Creation != null) drafts[order.Number] = submitted.Creation;
                else drafts.Remove(order.Number);
            }
            if (Engineer && Selected?.Number == order.Number && CurrentDraft() == submitted)
            {
                if (submitted.Creation != null) Restore(submitted.Creation);
                else ResetWork();
            }
        }, original == null ? "Работа добавлена." : "Изменения сохранены.");
    }
}
