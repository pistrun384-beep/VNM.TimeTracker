using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VNM.TimeTracker.Application;
using VNM.TimeTracker.Domain;

namespace VNM.TimeTracker.Desktop;

public sealed class OrderChoice(OrderReport report, bool included) : ObservableObject
{
    private bool isIncluded = included;
    public Order Order { get; } = report.Order;
    public IReadOnlyList<ReportRow> Completed { get; } = report.Rows;
    public decimal Hours { get; } = report.TotalHours;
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
    public event Action? SelectionChanged;
    public OrderChoice[] Choices { get; private set; } = [];
    public int SelectedCount => Choices.Count(c => c.IsIncluded);
    public decimal TotalHours => Choices.Where(c => c.IsIncluded).Sum(c => c.Hours);
    public IEnumerable<ReportRow> CompletedWorks => Choices.Where(c => c.IsIncluded).SelectMany(c => c.Completed);

    public void Load(IEnumerable<OrderReport> reports)
    {
        var previous = Choices.ToDictionary(c => c.Order.Number, c => c.IsIncluded);
        bool includeNew = Choices.All(c => c.IsIncluded);

        foreach (var choice in Choices)
            choice.PropertyChanged -= ChoiceChanged;
        Choices = reports.DistinctBy(r => r.Order.Number)
            .Select(r => new OrderChoice(r,
                previous.GetValueOrDefault(r.Order.Number, includeNew))).ToArray();
        foreach (var choice in Choices)
            choice.PropertyChanged += ChoiceChanged;

        OnPropertyChanged(nameof(Choices));
        RefreshTotals();
    }

    private void ChoiceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (!selectingAll) RefreshTotals();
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
        RefreshTotals();
    }

    private void RefreshTotals()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(TotalHours));
        OnPropertyChanged(nameof(CompletedWorks));
        SelectionChanged?.Invoke();
    }
}
