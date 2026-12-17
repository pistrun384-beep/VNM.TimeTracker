using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VNM.TimeTracker.Application;
using VNM.TimeTracker.Domain;

namespace VNM.TimeTracker.Desktop;

public sealed class OrderChoice(OrderReport report, bool included) : ObservableObject
{
    private bool isIncluded = included;
    public Order Order { get; } = report.Order;
    private readonly OrderReport original = report;
    public decimal AllHours => original.TotalHours;
    public IReadOnlyList<ReportRow> Completed { get; private set; } = report.Rows;
    public decimal Hours { get; private set; } = report.TotalHours;

    internal void Filter(Func<ReportRow, bool>? matches)
    {
        Completed = matches == null ? original.Rows : original.Rows.Where(matches).ToArray();
        Hours = matches == null ? AllHours : Completed.Sum(r => r.Work.Hours);
        OnPropertyChanged(nameof(Completed));
        OnPropertyChanged(nameof(Hours));
    }
    public string Label => $"№ {Order.Number}  ·  {Order.Name}";
    public string Status => Order.IsCompleted ? "Закрыт" : "Открыт";

    public bool IsIncluded
    {
        get => isIncluded;
        set => SetProperty(ref isIncluded, value);
    }
}

public partial class ReportSelection : ObservableObject
{
    private bool selectingAll;
    private bool resetting;
    private Dictionary<string, bool>? selectionBeforeFailure;
    public event Action? SelectionChanged;
    public OrderChoice[] Choices { get; private set; } = [];
    public int SelectedCount => Choices.Count(c => c.IsIncluded);
    public decimal TotalHours => Choices.Where(c => c.IsIncluded).Sum(c => c.Hours);
    public IEnumerable<ReportRow> CompletedWorks => Choices.Where(c => c.IsIncluded).SelectMany(c => c.Completed);

    [ObservableProperty] private DateTime? fromDate;
    [ObservableProperty] private DateTime? toDate;
    [ObservableProperty] private string query = "";

    public bool InvalidPeriod => FromDate?.Date > ToDate?.Date;
    public bool HasFilters => FromDate != null || ToDate != null || Query.Length > 0;
    public bool CanExport => !InvalidPeriod && SelectedCount > 0;
    public int RowCount => Choices.Where(c => c.IsIncluded).Sum(c => c.Completed.Count);
    public string FilterLabel => $"Дата завершения с {FromDate?.ToString("dd.MM.yyyy") ?? "начала учёта"} " +
        $"по {ToDate?.ToString("dd.MM.yyyy") ?? "последнюю дату"}" +
        (string.IsNullOrWhiteSpace(Query) ? "" : $"   •   Поиск «{Query.Trim()}»");

    public OrderReport[] Snapshot() => Choices.Where(c => c.IsIncluded)
        .Select(c => new OrderReport(c.Order, c.Completed, c.Hours)).ToArray();

    partial void OnFromDateChanged(DateTime? value) => ApplyFilters();
    partial void OnToDateChanged(DateTime? value) => ApplyFilters();
    partial void OnQueryChanged(string value) => ApplyFilters();

    [RelayCommand]
    private void ResetFilters()
    {
        if (!HasFilters) return;
        resetting = true;
        try
        {
            Query = "";
            FromDate = null;
            ToDate = null;
        }
        finally { resetting = false; }
        ApplyFilters();
    }

    private void ApplyFilters()
    {
        if (resetting) return;
        var query = Query.Trim();
        var from = DateOnly.FromDateTime(FromDate ?? DateTime.MinValue);
        var to = DateOnly.FromDateTime(ToDate ?? DateTime.MaxValue);
        bool Contains(string text) => text.Contains(query, StringComparison.OrdinalIgnoreCase);
        bool Matches(ReportRow row) =>
            (row.Work.Finished is { } date ? date >= from && date <= to : FromDate == null && ToDate == null) &&
            (query.Length == 0 || Contains(row.Work.Name) || Contains(row.EmployeeName)
                || Contains(row.DepartmentName) || Contains(row.WorkTypeName));

        foreach (var choice in Choices)
            choice.Filter(FromDate != null || ToDate != null || query.Length > 0 ? Matches : null);
        OnPropertyChanged(nameof(HasFilters));
        OnPropertyChanged(nameof(InvalidPeriod));
        RefreshTotals();
    }

    private Dictionary<string, bool> CaptureSelection() =>
        Choices.ToDictionary(c => c.Order.Number, c => c.IsIncluded);

    internal void Invalidate()
    {
        // A second failed refresh must not overwrite the last successful selection.
        selectionBeforeFailure ??= CaptureSelection();
        ReplaceChoices([]);
    }

    public void Load(IEnumerable<OrderReport> reports)
    {
        var previous = selectionBeforeFailure ?? CaptureSelection();
        bool includeNew = previous.Values.All(included => included);
        var next = reports.DistinctBy(r => r.Order.Number)
            .Select(r => new OrderChoice(r,
                previous.GetValueOrDefault(r.Order.Number, includeNew))).ToArray();
        ReplaceChoices(next);
        selectionBeforeFailure = null;
    }

    private void ReplaceChoices(OrderChoice[] next)
    {

        foreach (var choice in Choices)
            choice.PropertyChanged -= ChoiceChanged;
        Choices = next;
        foreach (var choice in Choices)
            choice.PropertyChanged += ChoiceChanged;

        OnPropertyChanged(nameof(Choices));
        ApplyFilters();
    }

    private void ChoiceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (!selectingAll && e.PropertyName == nameof(OrderChoice.IsIncluded)) RefreshTotals();
    }

    [RelayCommand]
    private void SelectAll() => SetSelection(true);

    [RelayCommand]
    private void ClearSelection() => SetSelection(false);

    public void SelectOnly(string number)
    {
        ResetFilters();
        SetSelection(true, number);
    }

    private void SetSelection(bool value, string? onlyNumber = null)
    {
        selectingAll = true;
        try
        {
            foreach (var choice in Choices)
                choice.IsIncluded = value && (onlyNumber == null || choice.Order.Number == onlyNumber);
        }
        finally { selectingAll = false; }
        RefreshTotals();
    }

    private void RefreshTotals()
    {
        OnPropertyChanged(nameof(CanExport));
        OnPropertyChanged(nameof(RowCount));
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(TotalHours));
        OnPropertyChanged(nameof(CompletedWorks));
        SelectionChanged?.Invoke();
    }
}
