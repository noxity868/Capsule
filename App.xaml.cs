using System.Windows;
using System.Windows.Threading;
using DynamicIsland.Core;

namespace DynamicIsland;

public partial class App : Application
{
    #if SMOKE
    private const string MutexName = @"Local\Capsule.SmokeInstance";
    private const string ShowName = @"Local\Capsule.SmokeShow";
#else
    private const string MutexName = @"Local\Capsule.SingleInstance";
    private const string ShowName = @"Local\Capsule.Show";
#endif
    private Mutex? _mutex;
    private EventWaitHandle? _show;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, args) => { Storage.Log(args.Exception); args.Handled = true; };
        TaskScheduler.UnobservedTaskException += (_, args) => { Storage.Log(args.Exception); args.SetObserved(); };

        _mutex = new Mutex(true, MutexName, out bool first);
        _show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowName);
        if (!first)
        {
            _show.Set(); // ask the running copy to open
            Shutdown();
            return;
        }

        try
        {
            _ = Storage.Dir; // Complete data migration before any settings are loaded.
#if !SMOKE
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DI_DATA_DIR")))
                DynamicIsland.Services.Autostart.Migrate();
#endif
            var window = new MainWindow();
            MainWindow = window;
            window.Show();
            SessionEnding += (_, _) => window.SaveAll();
            ThreadPool.RegisterWaitForSingleObject(_show, (_, _) => Dispatcher.BeginInvoke(window.Summon), null, -1, false);
#if SMOKE
            window.RunSmoke(e.Args.FirstOrDefault() ?? ".");
#endif
        }
        catch (Exception ex)
        {
            Storage.Log(ex);
            MessageBox.Show(ex.Message, "Capsule", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    internal string? RestartPath { get; set; }

    protected override void OnExit(ExitEventArgs e)
    {
        if (RestartPath is { } exe)
        {
            try
            {
                _mutex?.ReleaseMutex();
                _mutex?.Dispose();
                _mutex = null;
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true });
            }
            catch (Exception ex) { Storage.Log(ex); }
        }
        base.OnExit(e);
    }
}
