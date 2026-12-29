using Avalonia;
using TalkBuddy.Services;

namespace TalkBuddy;

class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (UpdateFileInstaller.TryFinishCommand(args)) args = [];
        else if (UpdateFileInstaller.TryRunCommand(args)) return;
        BuildAvaloniaApp().AfterSetup(_ => InstallSafetyNet()).StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    /// <summary>
    /// The last safety net: an error nothing else caught (in a button's work, or a background step) is written to
    /// %AppData%\TalkBuddy\errors.log and TalkBuddy keeps running, instead of closing and taking the person's place with
    /// it. Only the real app installs it; the checks don't, so they still see every error.
    /// </summary>
    private static void InstallSafetyNet()
    {
        Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            WriteError("Unexpected error", e.Exception);
            e.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            WriteError("Unobserved background error", e.Exception);
            e.SetObserved();
        };
    }

    private static readonly object ErrorGate = new();

    private static void WriteError(string what, Exception ex)
    {
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TalkBuddy", "errors.log");
            lock (ErrorGate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (File.Exists(path) && new FileInfo(path).Length > 1_000_000) File.Delete(path);   // keep it small
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {what}: {ex}{Environment.NewLine}{Environment.NewLine}");
            }
        }
        catch { }
    }
}
