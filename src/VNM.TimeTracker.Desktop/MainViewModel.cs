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
    private readonly IWorkService works;

    private readonly IEmployeeService employees;
    private readonly IWorkTypeService workTypes;
    private readonly IReportService reports;

    public MainViewModel(IOrderService orders, IWorkService works, IEmployeeService employees,
        IWorkTypeService workTypes, IReportService reports)
    {
        this.orders = orders;
        this.works = works;
        this.employees = employees;
        this.workTypes = workTypes;
        this.reports = reports;
        Summary.SelectionChanged += UpdateJournal;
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

    private IReadOnlyList<Work> journal = [];
    private bool journalReady;
    private bool journalLoading;
    private long journalVersion;
    private long viewVersion;
    private IReadOnlyList<OrderReport> currentReport = [];
    private readonly Dictionary<int, (string Name, string Department)> reportedEmployees = new();
    [ObservableProperty] private Employee[] engineers = [];
    [ObservableProperty] private WorkType[] types = [];
    [ObservableProperty] private Employee? executor;
    [ObservableProperty] private WorkType? selectedType;

    public string DirectoryHint => Engineers.Length == 0 ? "Нет активных инженеров. Обновите справочник."
        : Types.Length == 0 ? "Нет типов работ. Обновите справочник."
        : Executor == null ? "Выберите исполнителя."
        : "";
    public bool CanAdd => Editable && Executor != null && SelectedType != null &&
        !string.IsNullOrWhiteSpace(TaskName) && !string.IsNullOrWhiteSpace(Hours) &&
        StateIndex >= 0 && StateIndex < States.Length && Started != null && (!NeedsEnd || Finished != null);
    partial void OnExecutorChanged(Employee? value) => UpdateAssignment();
    partial void OnSelectedTypeChanged(WorkType? value) => UpdateAssignment();

    private void UpdateAssignment()
    {
        OnPropertyChanged(nameof(CanAdd));
        OnPropertyChanged(nameof(DirectoryHint));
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
    [ObservableProperty] private string syncLabel = "Загрузка данных…";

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

    partial void OnOrderQueryChanged(string value) => FilterOrders();
    partial void OnOrderFilterChanged(int value) => FilterOrders();
    partial void OnItemsChanged(Order[] value) => FilterOrders();

    private void FilterOrders()
    {
        string query = OrderQuery.Trim();
        bool Match(string field) => field.Contains(query, StringComparison.OrdinalIgnoreCase);
        VisibleOrders = Items.Where(o =>
            (OrderFilter == 0 || (OrderFilter == 2) == o.IsCompleted) &&
            (Match(o.Number) || Match(o.Designation) || Match(o.Name))).ToArray();
        OnPropertyChanged(nameof(OrderCount));
        OnPropertyChanged(nameof(HighlightedOrder));
    }

    [RelayCommand]
    private void ClearFilters()
    {
        OrderQuery = "";
        OrderFilter = 0;
    }

    public bool Manager => RoleIndex == 0;
    public bool Engineer => RoleIndex == 1;
    public bool Economist => RoleIndex == 2;
    public bool ShowSingleOrder => !Economist;
    public string JournalTitle => Economist ? "Завершённые работы по выбранным заказам" : "Работы по заказу";
    public string EmptyHint => !Ready ? "Данные недоступны. Нажмите «Обновить»." :
        !Economist && journalLoading ? "Загрузка журнала…" :
        !Economist && Selected != null && !journalReady ? "Журнал недоступен. Нажмите «Обновить»." :
        Economist ? Summary switch
    {
        { InvalidPeriod: true } => "Проверьте даты отчёта",
        { SelectedCount: 0 } => "Выберите заказы для отчёта",
        { HasFilters: true } => "Нет работ по заданным условиям. Измените даты или сбросьте фильтры.",
        _ => "В выбранных заказах ещё нет завершённых работ"
    } : "Нет работ для отображения";
    public ReportSelection Summary { get; } = new();
    public bool Editable => Ready && journalReady && Selected is { IsCompleted: false };
    public bool NeedsEnd => StateIndex is (int)WorkState.Completed or (int)WorkState.Cancelled;
    public string Heading => RoleIndex switch
    {
        1 => "Журнал работ", 2 => "Отчёт по завершённым работам", _ => "Управление заказами"
    };
    public string Status => Selected switch
    {
        null => "Нет заказа", { IsCompleted: true } => "Закрыт", _ => "Открыт"
    };
    public string Total => !journalReady || Selected is null ? "—" : Format(Report.Total(journal, Selected.Number));
    public string Overall => Dashboard.Hours;
    private static string Format(decimal value) => value.ToString("0.##", CultureInfo.GetCultureInfo("ru-RU")) + " ч";

    public IEnumerable<object> Rows => Economist
        ? Summary.CompletedWorks.Select(r => DisplayRow(r.Work, r.EmployeeName, r.DepartmentName, r.WorkTypeName))
        : journal.Select(w =>
        {
            var employee = Engineers.FirstOrDefault(e => e.Id == w.EmployeeId);
            var type = Types.FirstOrDefault(t => t.Id == w.WorkTypeId);
            reportedEmployees.TryGetValue(w.EmployeeId, out var historical);
            return DisplayRow(w, employee?.FullName ?? historical.Name ?? $"Сотрудник № {w.EmployeeId}",
                employee?.DepartmentName ?? historical.Department ?? "—", type?.Name ?? $"Тип № {w.WorkTypeId}");
        });

    private object DisplayRow(Work w, string employee, string department, string type) => new
    {
        Name = Economist ? $"№ {w.OrderNumber}  ·  {w.Name}" : w.Name,
        EmployeeName = employee, Department = department, WorkTypeName = type,
        StateCode = w.State, State = States[(int)w.State], Time = Format(w.Hours),
        Dates = $"{w.Started:dd.MM.yyyy} → {w.Finished?.ToString("dd.MM.yyyy") ?? "—"}"
    };

    private void UpdateScreen()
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
        UpdateAssignment();
        OnPropertyChanged(nameof(HighlightedOrder));
        OnPropertyChanged(nameof(CurrentOrder));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(Total));
        OnPropertyChanged(nameof(Overall));
        UpdateJournal();
    }

    private void UpdateJournal()
    {
        OnPropertyChanged(nameof(EmptyHint));
        OnPropertyChanged(nameof(Rows));
    }

    partial void OnRoleIndexChanged(int value)
    {
        viewVersion++;
        OnPropertyChanged(nameof(WorkspaceLabel));
        UpdateScreen();
    }

    partial void OnOverviewChanged(bool value)
    {
        viewVersion++;
        if (Ready) Message = "";
    }

    partial void OnStateIndexChanged(int value) => OnPropertyChanged(nameof(NeedsEnd));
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
        journalLoading = value != null && Ready;
        journal = [];
        UpdateScreen();
        if (value != null && Ready) _ = LoadJournalAsync(value, version);
    }

    private void ApplyReport(IReadOnlyList<OrderReport> report)
    {
        // Keep the displayed snapshot independent of mutable service collections.
        currentReport = report.Select(r => r with { Rows = r.Rows.ToArray() }).ToArray();
        reportedEmployees.Clear();
        foreach (var order in currentReport)
            foreach (var row in order.Rows)
                reportedEmployees.TryAdd(row.Work.EmployeeId, (row.EmployeeName, row.DepartmentName));
        Dashboard = new DashboardSnapshot(currentReport);
        Summary.Load(currentReport);
        OnPropertyChanged(nameof(Overall));
    }

    private static bool MatchesJournal(IReadOnlyList<OrderReport> report, string number,
        IReadOnlyList<Work> rows)
    {
        var entry = report.FirstOrDefault(r => r.Order.Number == number);
        return entry != null && entry.Rows.Select(r => r.Work)
            .SequenceEqual(rows.Where(w => w.State == WorkState.Completed));
    }

    private async Task LoadJournalAsync(Order order, long version)
    {
        long view = viewVersion;
        // Only the journal is pending. Navigation stays active even on slow connections.
        try
        {
            var rows = await works.ListAsync(order.Number);
            if (version != journalVersion) return;
            // Compare unfiltered rows so report filters never affect the dashboard.
            if (!MatchesJournal(currentReport, order.Number, rows))
            {
                var report = await reports.BuildAsync(Items.Select(o => o.Number).ToArray());
                if (version != journalVersion) return;
                if (!MatchesJournal(report, order.Number, rows))
                {
                    rows = await works.ListAsync(order.Number);
                    if (version != journalVersion) return;
                    if (!MatchesJournal(report, order.Number, rows))
                        throw new InvalidOperationException("Journal changed during refresh.");
                }
                ApplyReport(report);
            }
            journal = rows;
            journalReady = true;
        }
        catch (Exception)
        {
            if (version != journalVersion) return;
            if (view == viewVersion && InWorkspace && !Economist)
                Message = "Не удалось загрузить журнал. Нажмите «Обновить».";
        }

        journalLoading = false;
        OnPropertyChanged(nameof(Editable));
        OnPropertyChanged(nameof(CanAdd));
        OnPropertyChanged(nameof(Total));
        UpdateJournal();
    }

    private void ResetWork()
    {
        TaskName = Hours = "";
        editorDay = DateTime.Today;
        Started = Finished = editorDay;
        StateIndex = (int)WorkState.Completed;
    }

    [RelayCommand]
    private Task RefreshAsync() => RunAsync(Selected?.Number ?? retryNumber);

    private async Task<bool> RunAsync(string? number, Func<Task>? save = null, string success = "")
    {
        if (Busy) return false;
        // A full refresh or save supersedes any pending selection, even for the same order.
        journalVersion++;
        journalLoading = false;
        Busy = true;
        SuccessNotice = false;
        Message = "Загрузка…";
        bool saved = false;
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
                    saved = true;
                }
                catch (ArgumentException)
                {
                    rejection = "Проверьте поля формы, исполнителя и тип работы.";
                }
                catch (InvalidOperationException)
                {
                    rejection = "Операция отклонена. Проверьте номер и статус заказа.";
                }
                // Reload the authoritative status after a conflict. Never replay a write.
                if (!saved) number = Selected?.Number;
                failure = readError;
            }

            var list = (await orders.ListAsync()).ToArray();
            var staff = (await employees.ListAsync()).Where(e => e.IsActive && e.Role == UserRole.Engineer).ToArray();
            var types = (await workTypes.ListAsync()).ToArray();
            const string reportError = "Не удалось сформировать отчёт. Нажмите «Обновить».";
            failure = reportError;
            var report = await reports.BuildAsync(list.Select(o => o.Number).ToArray());
            failure = readError;
            var current = list.FirstOrDefault(o => o.Number == number) ?? list.FirstOrDefault();
            failure = "Не удалось загрузить журнал. Нажмите «Обновить».";
            journal = current == null ? [] : await works.ListAsync(current.Number);
            if (current != null && !MatchesJournal(report, current.Number, journal))
            {
                report = await reports.BuildAsync(list.Select(o => o.Number).ToArray());
                if (!MatchesJournal(report, current.Number, journal))
                    throw new InvalidOperationException("Journal changed during refresh.");
            }
            journalReady = current != null;

            // Changing ItemsSource can clear two-way ComboBox selections synchronously.
            RememberDraft(Selected);
            Engineers = staff;
            Types = types;
            Items = list;
            Selected = current;
            OpenEditor(current);
            retryNumber = null;
            if (saved && HighlightedOrder == null) ClearFilters();
            failure = reportError;
            ApplyReport(report);
            Ready = true;
            UpdateScreen();
            SyncLabel = $"Обновлено в {DateTime.Now:HH:mm:ss}";
            SuccessNotice = saved;
            Message = rejection ?? success;
            return rejection == null;
        }
        catch (Exception)
        {
            SyncLabel = "Данные недоступны";
            Ready = false;
            retryNumber = saved ? number : Selected?.Number ?? retryNumber;
            RememberDraft(Selected);
            journalReady = false;
            journal = [];
            currentReport = [];
            reportedEmployees.Clear();
            Dashboard = new DashboardSnapshot([]);
            Summary.Invalidate();
            Items = [];
            Selected = null;
            OpenEditor(null);
            UpdateScreen();
            Message = saved ? $"Изменения сохранены. {failure}" :
                rejection != null ? $"{rejection} {failure}" : failure;
            return saved;
        }
        finally { Busy = false; }
    }

    [RelayCommand]
    private async Task CreateAsync()
    {
        if (!Manager || !Ready || Busy) return;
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
        if (await RunAsync(order.Number, () => orders.CreateAsync(order), "Заказ создан."))
            Number = Designation = Title = "";
    }

    [RelayCommand]
    private void Confirm() => Confirming = Manager && Editable;

    [RelayCommand]
    private void Cancel() => Confirming = false;

    [RelayCommand]
    private async Task CloseAsync()
    {
        if (!Manager || !Editable || !Confirming || Selected is not { } order) return;
        await RunAsync(order.Number, () => orders.CompleteAsync(order.Number), "Заказ закрыт.");
    }

    [RelayCommand]
    private async Task AddAsync()
    {
        if (!Engineer || !Editable || Busy || Selected is not { } order) return;
        if (string.IsNullOrWhiteSpace(TaskName) || StateIndex < 0 || StateIndex >= States.Length)
        {
            SuccessNotice = false;
            Message = "Укажите название работы и состояние.";
            return;
        }
        var state = (WorkState)StateIndex;
        var input = Hours.Trim().Replace(',', '.');
        if (!decimal.TryParse(input, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var time)
            || time > 99999999.99m || (input.Contains('.') && input.Length - input.IndexOf('.') > 3)
            || (state == WorkState.Completed && time == 0))
        {
            SuccessNotice = false;
            Message = "Укажите часы от 0 до 99 999 999,99 с точностью до сотых. Для завершённой работы нужно больше нуля.";
            return;
        }
        if (Started is not DateTime start || (NeedsEnd && (Finished is null || Finished < start)))
        {
            SuccessNotice = false;
            Message = "Проверьте даты. Окончание не может быть раньше начала.";
            return;
        }
        if (Executor is not { } employee || SelectedType is not { } type)
        {
            SuccessNotice = false;
            Message = "Выберите исполнителя и тип работы.";
            return;
        }
        var work = new Work(0, TaskName.Trim(), type.Id, time, order.Number, employee.Id, state,
            DateOnly.FromDateTime(start), NeedsEnd ? DateOnly.FromDateTime(Finished!.Value) : null);
        await RunAsync(order.Number, async () =>
        {
            await works.AddAsync(work);
            // The write succeeded even if reloading the journal later fails.
            ResetWork();
        }, "Работа добавлена.");
    }
}
