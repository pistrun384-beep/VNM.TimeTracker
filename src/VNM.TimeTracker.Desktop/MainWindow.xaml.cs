namespace VNM.TimeTracker.Desktop;

public partial class MainWindow : System.Windows.Window
{
    public MainWindow()
    {
        InitializeComponent();
        var demo = new DemoServices();
        var model = new MainViewModel(demo, demo);
        DataContext = model;
        Loaded += async (_, _) => await model.RefreshCommand.ExecuteAsync(null);
    }
}
