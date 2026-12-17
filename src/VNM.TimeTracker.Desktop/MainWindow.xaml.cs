using VNM.TimeTracker.Infrastructure;

namespace VNM.TimeTracker.Desktop;

public partial class MainWindow : System.Windows.Window
{
    public MainWindow()
    {
        InitializeComponent();
        MainViewModel model;
        if (Environment.GetEnvironmentVariable("VNM_CONNECTION") is null)
        {
            var demo = new DemoServices();
            model = new MainViewModel(demo, demo, demo, demo, demo);
        }
        else
        {
            var postgres = new PostgresServices();
            model = new MainViewModel(postgres, postgres, postgres, postgres, postgres);
            StorageMode.Text = "Режим PostgreSQL";
        }
        DataContext = model;
        Loaded += async (_, _) => await model.RefreshCommand.ExecuteAsync(null);
    }
}
