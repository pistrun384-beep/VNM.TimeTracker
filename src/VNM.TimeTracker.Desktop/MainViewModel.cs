using CommunityToolkit.Mvvm.ComponentModel;
using VNM.TimeTracker.Application;
using VNM.TimeTracker.Domain;
namespace VNM.TimeTracker.Desktop;

public partial class MainViewModel : ObservableObject
{
    public string[] Roles { get; } = ["Руководитель", "Инженер", "Экономист"];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Hint))]
    private int roleIndex;
    public string Hint => RoleIndex switch
    {
        1 => "Демо · Мои работы",
        2 => "Демо · Отчёт по завершённым работам",
        _ => "Демо · Обзор заказа"
    };
    public Work[] Rows { get; } = Report.Example();
    public string Summary => $"Итого   {Report.Total(Rows, "1")} ч";
}
