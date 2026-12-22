using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace FastClip.UI;

public static class Program
{
    public static string[] Args = [];
    [STAThread] // Main обязан быть синхронным: иначе поток интерфейса станет MTA
    static void Main(string[] args)
    {
        Args = args;
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(_ =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            new App();
        });
    }
}

public partial class App : Application
{
    MainWindow? _window;
    public App()
    {
        UnhandledException += (_, e) => { Log.Write("окно: " + e.Message + " " + e.Exception); e.Handled = true; };
        InitializeComponent();
    }
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        string dir = Paths.Data(Program.Args);
        Log.File = Path.Combine(dir, "fastclip-ui.log");
        try { _window = new MainWindow(dir); }
        catch (Exception e) { Log.Write("окно не создано: " + e); Environment.Exit(2); }
    }
}
