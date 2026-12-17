using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VNM.TimeTracker.Application;
using VNM.TimeTracker.Domain;

namespace VNM.TimeTracker.Desktop;

public sealed class OrderChoice(Order order, Work[] completed, bool included) : ObservableObject
{
    private bool isIncluded = included;
    public Order Order { get; } = order;
    public Work[] Completed { get; } = completed;
    public decimal Hours { get; } = Report.Total(completed, order.Number);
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
    public IEnumerable<Work> CompletedWorks => Choices.Where(c => c.IsIncluded).SelectMany(c => c.Completed);

    public void Load(IEnumerable<Order> orders, IEnumerable<Work> works)
    {
        var previous = Choices.ToDictionary(c => c.Order.Number, c => c.IsIncluded);
        bool includeNew = Choices.All(c => c.IsIncluded);
        var completed = works.Where(w => w.State == WorkState.Completed).ToLookup(w => w.OrderNumber);

        foreach (var choice in Choices)
            choice.PropertyChanged -= ChoiceChanged;
        Choices = orders.DistinctBy(o => o.Number)
            .Select(o => new OrderChoice(o, completed[o.Number].ToArray(),
                previous.GetValueOrDefault(o.Number, includeNew))).ToArray();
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

    private void SetSelection(bool value)
    {
        selectingAll = true;
        try
        {
            foreach (var choice in Choices)
                choice.IsIncluded = value;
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
