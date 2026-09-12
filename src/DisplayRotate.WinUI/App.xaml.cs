using Microsoft.UI.Xaml;

namespace DisplayRotate.Modern;

public partial class App : Application
{
    Mutex? mutex;
    MainWindow? window;
    public App()
    {
        UnhandledException += (_, e) => Log(e.Exception.ToString());
        try { InitializeComponent(); }
        catch (Exception ex) { Log(ex.ToString()); throw; }
    }
    internal static void Log(string message)
    {
        try
        {
            string directory = Environment.GetCommandLineArgs().Contains("--preview")
                ? System.IO.Path.Combine(Environment.CurrentDirectory, "artifacts", "winui-smoke")
                : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DisplayRotate");
            System.IO.Directory.CreateDirectory(directory);
            System.IO.File.AppendAllText(System.IO.Path.Combine(directory, "startup.log"), $"{DateTime.UtcNow:O} {message}\n");
        }
        catch { /* Error reporting must not replace the original exception. */ }
    }
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        bool preview = Environment.GetCommandLineArgs().Contains("--preview");
        mutex = new Mutex(true, "DisplayRotate.SingleInstance", out bool first);
        if (!first && !preview) { mutex.Dispose(); mutex = null; Exit(); return; }
        try { window = new MainWindow(preview); }
        catch (Exception ex) { Log(ex.ToString()); Environment.ExitCode = 1; mutex?.Dispose(); mutex = null; Exit(); return; }
        window.Closed += (_, _) => { mutex?.Dispose(); mutex = null; };
        window.Activate();
    }
}
