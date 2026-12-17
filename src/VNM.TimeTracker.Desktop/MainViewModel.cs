using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VNM.TimeTracker.Application;
using VNM.TimeTracker.Domain;

namespace VNM.TimeTracker.Desktop;

public partial class MainViewModel : ObservableObject
{
    private readonly IOrderService orders;
    private readonly IWorkService works;

    public MainViewModel(IOrderService orders, IWorkService works)
    {
        this.orders = orders;
        this.works = works;
        Summary.SelectionChanged += UpdateJournal;
    }

    private Work[] all = [];
    public string[] Roles { get; } = ["Руководитель", "Инженер", "Экономист"];
    public string[] States { get; } = ["В работе", "Приостановлена", "Завершена", "Отменена"];

    [ObservableProperty] private int roleIndex;
    [ObservableProperty] private Order[] items = [];
    [ObservableProperty] private Order? selected;
    [ObservableProperty] private string number = "";
    [ObservableProperty] private string designation = "";
    [ObservableProperty] private string title = "";
    [ObservableProperty] private string taskName = "";
    [ObservableProperty] private string hours = "";
    [ObservableProperty] private int stateIndex = (int)WorkState.Completed;
    [ObservableProperty] private DateTime? started = DateTime.Today;
    [ObservableProperty] private DateTime? finished = DateTime.Today;
    [ObservableProperty] private string message = "";
    [ObservableProperty] private bool ready;
    [ObservableProperty] private bool confirming;
    [ObservableProperty] private bool busy;

    public bool Manager => RoleIndex == 0;
    public bool Engineer => RoleIndex == 1;
    public bool Economist => RoleIndex == 2;
    public bool ShowSingleOrder => !Economist;
    public string JournalTitle => Economist ? "Завершённые работы по выбранным заказам" : "Работы по заказу";
    public string EmptyHint => Economist && Summary.SelectedCount == 0
        ? "Выберите заказы для отчёта" : "Нет работ для отображения";
    public ReportSelection Summary { get; } = new();
    public bool Editable => Ready && Selected is { IsCompleted: false };
    public bool NeedsEnd => StateIndex is (int)WorkState.Completed or (int)WorkState.Cancelled;
    public string Heading => RoleIndex switch
    {
        1 => "Журнал работ", 2 => "Отчёт по завершённым работам", _ => "Управление заказами"
    };
    public string Status => Selected switch
    {
        null => "Нет заказа", { IsCompleted: true } => "Закрыт", _ => "Открыт"
    };
    public string Total => Selected is null ? "—" : Format(Report.Total(all, Selected.Number));
    public string Overall => Format(Items.Sum(o => Report.Total(all, o.Number)));
    private static string Format(decimal value) => value.ToString("0.##", CultureInfo.GetCultureInfo("ru-RU")) + " ч";

    public IEnumerable<object> Rows => (Economist
        ? Summary.CompletedWorks
        : all.Where(w => w.OrderNumber == Selected?.Number))
        .Select(w => new
        {
            Name = Economist ? $"№ {w.OrderNumber}  ·  {w.Name}" : w.Name,
            State = States[(int)w.State], Time = Format(w.Hours),
            Start = w.Started.ToString("dd.MM.yyyy"), End = w.Finished?.ToString("dd.MM.yyyy") ?? "—"
        });

    private void UpdateScreen()
    {
        Confirming = false;
        Message = "";
        OnPropertyChanged(nameof(Manager));
        OnPropertyChanged(nameof(Engineer));
        OnPropertyChanged(nameof(Economist));
        OnPropertyChanged(nameof(ShowSingleOrder));
        OnPropertyChanged(nameof(JournalTitle));
        OnPropertyChanged(nameof(Heading));
        OnPropertyChanged(nameof(Editable));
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

    partial void OnRoleIndexChanged(int value) => UpdateScreen();
    partial void OnStateIndexChanged(int value) => OnPropertyChanged(nameof(NeedsEnd));
    partial void OnSelectedChanged(Order? value)
    {
        ResetWork();
        UpdateScreen();
    }

    private void ResetWork()
    {
        TaskName = Hours = "";
        Started = Finished = DateTime.Today;
        StateIndex = (int)WorkState.Completed;
    }

    [RelayCommand]
    private Task RefreshAsync() => RunAsync(Selected?.Number);

    private async Task RunAsync(string? number, Func<Task>? save = null, string success = "")
    {
        if (Busy) return;
        Busy = true;
        Message = "Загрузка…";
        try
        {
            if (save != null) await save();
            var list = (await orders.ListAsync()).ToArray();
            var rows = new List<Work>();
            foreach (var order in list)
                rows.AddRange(await works.ListAsync(order.Number));
            all = rows.ToArray();
            Summary.Load(list, all);
            Items = list;
            Selected = list.FirstOrDefault(o => o.Number == number) ?? list.FirstOrDefault();
            Ready = true;
            UpdateScreen();
            Message = list.Length == 0 ? "Руководитель может создать первый заказ." : success;
        }
        catch (Exception)
        {
            Ready = false;
            all = [];
            Summary.Load([], []);
            Items = [];
            Selected = null;
            UpdateScreen();
            Message = "Не удалось получить актуальные данные. Обновите список перед повтором.";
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
            Message = "Заполните номер, обозначение и название.";
            return;
        }
        if (Items.Any(o => o.Number == order.Number))
        {
            Message = "Этот номер уже занят.";
            return;
        }
        await RunAsync(order.Number, () => orders.CreateAsync(order), "Заказ создан.");
        if (Ready) Number = Designation = Title = "";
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
            Message = "Укажите название работы и состояние.";
            return;
        }
        var state = (WorkState)StateIndex;
        var input = Hours.Trim().Replace(',', '.');
        if (!decimal.TryParse(input, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var time)
            || time > 99999999.99m || (input.Contains('.') && input.Length - input.IndexOf('.') > 3)
            || (state == WorkState.Completed && time == 0))
        {
            Message = "Укажите часы от 0 до 99 999 999,99 с точностью до сотых. Для завершённой работы нужно больше нуля.";
            return;
        }
        if (Started is not DateTime start || (NeedsEnd && (Finished is null || Finished < start)))
        {
            Message = "Проверьте даты. Окончание не может быть раньше начала.";
            return;
        }
        // Demo fixture uses work type 1 and employee 1 until directories are available.
        var work = new Work(0, TaskName.Trim(), 1, time, order.Number, 1, state,
            DateOnly.FromDateTime(start), NeedsEnd ? DateOnly.FromDateTime(Finished!.Value) : null);
        await RunAsync(order.Number, () => works.AddAsync(work), "Работа добавлена.");
        if (Ready) ResetWork();
    }
}
