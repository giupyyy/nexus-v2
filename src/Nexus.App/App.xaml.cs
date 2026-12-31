using System.Threading;
using System.Windows;
using Nexus.App.Services;
using Nexus.App.Services.Tracking;

namespace Nexus.App;

public partial class App : Application
{
    private const string MutexName = @"Local\NEXUS.SingleInstance";
    private const string ShowEventName = @"Local\NEXUS.ShowWindow";
    private AppHost? _host;
    private Mutex? _instanceMutex;
    private EventWaitHandle? _showEvent;

    protected override void OnStartup(StartupEventArgs e)
    {
        // Worker mode: NEXUS.exe --replay-worker <replay-copy> <normal|events>
        // Runs the Fortnite replay parser in a separate process, prints one JSON line and exits.
        if (e.Args.Length > 0 && string.Equals(e.Args[0], ReplayWorker.Flag, StringComparison.OrdinalIgnoreCase))
        {
            var code = ReplayWorker.Run(e.Args);
            Environment.Exit(code);
            return;
        }

        // One NEXUS per user. Starting NEXUS again (for example from a desktop shortcut) asks the
        // running tray instance to recreate its window instead of starting a second copy.
        // Temporary test data folders get their own lock so tests can run while NEXUS is open.
        var testDataDir = Environment.GetEnvironmentVariable("NEXUS_DATA_DIR");
        var instanceSuffix = string.IsNullOrWhiteSpace(testDataDir)
            ? string.Empty
            : "." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(testDataDir)))[..12];
        var mutexName = MutexName + instanceSuffix;
        var showEventName = ShowEventName + instanceSuffix;
        _instanceMutex = new Mutex(true, mutexName, out var createdNew);
        if (!createdNew)
        {
            try { _instanceMutex.Dispose(); } catch { }
            _instanceMutex = null;
            try
            {
                using var signal = EventWaitHandle.OpenExisting(showEventName);
                signal.Set();
            }
            catch { }
            Shutdown(0);
            return;
        }

        base.OnStartup(e);

        // Crash log: every unexpected error is written to the local crash log (Data & Repair).
        DispatcherUnhandledException += (_, args) =>
        {
            CrashLogger.Log("UI exception", args.Exception);
            args.Handled = true;
            try
            {
                MessageBox.Show(
                    "NEXUS hit an unexpected error. It was written to the crash log (Data & Repair → Crash log).\n\n" + args.Exception.Message,
                    "NEXUS", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch { }
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex) CrashLogger.Log("Unhandled exception", ex);
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            CrashLogger.Log("Background task exception", args.Exception);
            args.SetObserved();
        };

        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, showEventName);
        _ = Task.Run(() =>
        {
            try
            {
                while (_showEvent.WaitOne())
                {
                    Dispatcher.BeginInvoke(() => _host?.ShowMainWindow());
                }
            }
            catch { }
        });

        // The tray host owns tracking and stays alive without a window (ShutdownMode=OnExplicitShutdown).
        try
        {
            _host = new AppHost();
            _host.Start();
        }
        catch (Exception ex)
        {
            CrashLogger.Log("Startup", ex);
            try
            {
                MessageBox.Show(
                    "NEXUS could not start:\n\n" + ex.Message + "\n\nDetails were written to the crash log: " + CrashLogger.LogFilePath,
                    "NEXUS", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch { }
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _host?.Dispose(); } catch { }
        try { _showEvent?.Dispose(); } catch { }
        try { _instanceMutex?.ReleaseMutex(); _instanceMutex?.Dispose(); } catch { }
        base.OnExit(e);
    }
}
