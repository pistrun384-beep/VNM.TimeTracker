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

    internal void Filter(Func<ReportRow, bool>? matches, bool narrow)
    {
        var source = narrow ? Completed : original.Rows;
        Completed = matches == null ? original.Rows : source.Where(matches).ToArray();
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
    public int SelectedCount { get; private set; }
    public decimal TotalHours { get; private set; }
    public IEnumerable<ReportRow> CompletedWorks => Choices.Where(c => c.IsIncluded).SelectMany(c => c.Completed);

    [ObservableProperty] private DateTime? fromDate;
    [ObservableProperty] private DateTime? toDate;
    [ObservableProperty] private string query = "";

    public bool InvalidPeriod => FromDate?.Date > ToDate?.Date;
    public bool HasFilters => FromDate != null || ToDate != null || Query.Length > 0;
    // Blank input can be reset, but does not narrow the report or invalidate an estimate.
    private bool FiltersApplied => FromDate != null || ToDate != null || !string.IsNullOrWhiteSpace(Query);
    public bool CanExport => !InvalidPeriod && SelectedCount > 0;
    public int RowCount { get; private set; }
    public string FilterLabel => $"Дата завершения с {FromDate?.ToString("dd.MM.yyyy") ?? "начала учёта"} " +
        $"по {ToDate?.ToString("dd.MM.yyyy") ?? "последнюю дату"}" +
        (string.IsNullOrWhiteSpace(Query) ? "" : $"   •   Поиск «{Query.Trim()}»");

    public OrderReport[] Snapshot() => Choices.Where(c => c.IsIncluded)
        .Select(c => new OrderReport(c.Order, c.Completed, c.Hours)).ToArray();

    partial void OnFromDateChanged(DateTime? value) => ApplyFilters();
    partial void OnToDateChanged(DateTime? value) => ApplyFilters();
    partial void OnQueryChanged(string? oldValue, string newValue)
    {
        // Extending a search cannot bring back rows excluded by its prefix.
        var prefix = oldValue?.Trim() ?? "";
        ApplyFilters(prefix.Length > 0 && newValue.Trim().StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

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

    private void ApplyFilters(bool narrow = false)
    {
        if (resetting) return;
        var query = Query.Trim();
        bool period = FromDate != null || ToDate != null;
        var from = DateOnly.FromDateTime(FromDate ?? DateTime.MinValue);
        var to = DateOnly.FromDateTime(ToDate ?? DateTime.MaxValue);
        bool Contains(string text) => text.Length == query.Length
            ? text.Equals(query, StringComparison.OrdinalIgnoreCase)
            : text.Length > query.Length && text.Contains(query, StringComparison.OrdinalIgnoreCase);

        // Adjacent works often share all three labels. Reuse just the last comparison for this query.
        ReportRow? previous = null;
        bool labelsMatch = false;
        bool Matches(ReportRow row)
        {
            if (period && (row.Work.Finished is not { } date || date < from || date > to)) return false;
            if (query.Length == 0 || Contains(row.Work.Name)) return true;
            if (previous == null || previous.EmployeeName != row.EmployeeName ||
                previous.DepartmentName != row.DepartmentName || previous.WorkTypeName != row.WorkTypeName)
            {
                previous = row;
                labelsMatch = Contains(row.EmployeeName) || Contains(row.DepartmentName) || Contains(row.WorkTypeName);
            }
            return labelsMatch;
        }

        Func<ReportRow, bool>? filter = period || query.Length > 0 ? Matches : null;
        foreach (var choice in Choices) choice.Filter(filter, narrow);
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

    public void SelectOnly(string number) => SetSelection(true, number);

    private void SetSelection(bool value, string? onlyNumber = null)
    {
        selectingAll = true;
        try
        {
            foreach (var choice in Choices)
                choice.IsIncluded = value && (onlyNumber == null || choice.Order.Number == onlyNumber);
        }
        finally { selectingAll = false; }
        // Drill-down clears the filters and publishes only the final selection.
        if (onlyNumber != null && HasFilters) ResetFilters();
        else RefreshTotals();
    }

    // A calculation belongs to exactly one unfiltered report snapshot.
    private OrderChoice? comparisonOrder;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ComparisonText))]
    private string estimate = "";
    public bool CanCompare => comparisonOrder != null;

    public string ComparisonText
    {
        get
        {
            if (FiltersApplied) return "Сбросьте фильтры для сравнения всего заказа.";
            if (comparisonOrder == null) return "Выберите один заказ для сравнения.";
            var order = comparisonOrder.Order;
            var caption = order.IsCompleted ? "Итог" : "Промежуточный итог";
            var prefix = $"{caption} по №{order.Number} · {TotalHours:0.##} ч";
            if (string.IsNullOrWhiteSpace(Estimate)) return prefix;
            var raw = Estimate.Trim().Replace(',', '.');
            if (raw.EndsWith('.') || raw.Contains('\0') || raw.Length > 16 ||
                (raw.Contains('.') && raw.Length - raw.IndexOf('.') > 3) ||
                !decimal.TryParse(raw, System.Globalization.NumberStyles.AllowDecimalPoint,
                    System.Globalization.CultureInfo.InvariantCulture, out var hours) || hours <= 0)
                return "Введите оценку больше нуля с точностью до сотых часа.";
            var delta = TotalHours - hours;
            var percent = decimal.Round(delta / hours * 100m, 2, MidpointRounding.AwayFromZero);
            return $"{prefix} · отклонение {delta:+0.##;-0.##;0} ч ({percent:+0.##;-0.##;0} %)";
        }
    }

    private void RefreshTotals()
    {
        OrderChoice? included = null;
        int selected = 0, count = 0;
        decimal total = 0;
        foreach (var choice in Choices)
        {
            if (!choice.IsIncluded) continue;
            included = choice;
            selected++;
            count += choice.Completed.Count;
            total += choice.Hours;
        }
        (SelectedCount, RowCount, TotalHours) = (selected, count, total);
        var next = selected == 1 && !FiltersApplied ? included : null;
        if (comparisonOrder != next)
        {
            comparisonOrder = next;
            Estimate = "";
            OnPropertyChanged(nameof(CanCompare));
        }
        OnPropertyChanged(nameof(ComparisonText));
        OnPropertyChanged(nameof(CanExport));
        OnPropertyChanged(nameof(RowCount));
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(TotalHours));
        OnPropertyChanged(nameof(CompletedWorks));
        SelectionChanged?.Invoke();
    }
}
