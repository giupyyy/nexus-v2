using System.Windows;
using Nexus.App.Models;
using Nexus.App.Services;
using Nexus.App.Services.Tracking;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace Nexus.App;

/// <summary>
/// Owns everything that stays alive while NEXUS has no window: the tray icon,
/// database/services, automatic tracking and lightweight game detection.
/// The main window (with its WebView2 processes) exists only while the interface
/// is open and is disposed completely when NEXUS sits in the tray or while a
/// tracked game is running.
/// </summary>
public sealed class AppHost : IDisposable
{
    private readonly DatabaseService _db;
    private readonly SettingsService _settings;
    private readonly TournamentService _tournaments;
    private readonly ReplayWatcherService _watcher;
    private readonly ClipLibraryService _clips;
    private readonly CustomizationService _customization;
    private readonly AutoTrackingService _tracking;
    private readonly DataSafetyService _dataSafety;
    private readonly ReplayMirrorService _mirror;
    private readonly ArchiveGuardService _archiveGuard;

    private System.Threading.CancellationTokenSource? _autoImportCts;
    private WinForms.NotifyIcon? _tray;
    private WinForms.ContextMenuStrip? _trayMenu;
    private MainWindow? _window;
    private bool _disposed;
    private bool _quitting;
    private bool _trayHintShown;

    // Game low-power mode: the window is closed while a tracked game runs so the
    // WebView processes exit. It NEVER reopens by itself; the user opens it from the tray.
    private string? _activeGame;
    private bool _closedForGame;
    private bool _gameOverride;

    public DatabaseService Db => _db;
    public SettingsService Settings => _settings;
    public TournamentService Tournaments => _tournaments;
    public ReplayWatcherService Watcher => _watcher;
    public ClipLibraryService Clips => _clips;
    public CustomizationService Customization => _customization;
    public AutoTrackingService Tracking => _tracking;
    public DataSafetyService DataSafety => _dataSafety;
    public bool IsQuitting => _quitting;

    public AppHost()
    {
        DatabaseService db;
        try
        {
            db = new DatabaseService();
        }
        catch (Exception ex)
        {
            CrashLogger.Log("Database startup", ex);
            if (!DatabaseService.TryRecoverCorruptDatabase(DatabaseService.DefaultDataDirectory, out var recoveryMessage))
                throw;
            CrashLogger.LogMessage("Database recovery", recoveryMessage);
            db = new DatabaseService();
        }
        _db = db;
        _dataSafety = new DataSafetyService(_db);
        _settings = new SettingsService(_db);
        _tournaments = new TournamentService(_db);
        _watcher = new ReplayWatcherService(_db, _settings, _tournaments);
        _clips = new ClipLibraryService(_db, _settings);
        _customization = new CustomizationService(_db);
        _tracking = new AutoTrackingService(_db, _settings, _watcher);
        _mirror = new ReplayMirrorService(_db, _settings, _clips);
        _archiveGuard = new ArchiveGuardService(_db, _settings);
        _tracking.MatchSaved += OnMatchSaved;
        _tracking.StatusChanged += OnTrackingChanged;
    }

    public void Start()
    {
        SetupTray();
        StartupService.Apply(_settings.Current.StartWithWindows);
        _tracking.Start();
        _activeGame = _tracking.CurrentOverview.ActiveGame;

        // Automatic data safety: one backup per day (first start of the day), newest 10 backups kept in total.
        _dataSafety.SetBackupDirectory(_settings.Current.BackupFolder);
        _ = Task.Run(() => _dataSafety.EnsureAutoBackup());

        // Replay mirror: watch the archive and copies for changes, and refresh on startup when auto sync is on.
        try { _mirror.StartWatching(); } catch (Exception ex) { CrashLogger.Log("Replay mirror watcher", ex); }
        if (_settings.Current.ReplayMirrorAutoSync)
        {
            _ = Task.Run(() =>
            {
                try { _mirror.SyncAll(); }
                catch (Exception ex) { CrashLogger.Log("Replay mirror startup sync", ex); }
            });
        }

        // Background replay import: checks the replay folder every 20 seconds when enabled in Settings.
        // The same loop also runs the archive guard every 5 minutes and shows a tray warning.
        _autoImportCts = new System.Threading.CancellationTokenSource();
        var autoImportToken = _autoImportCts.Token;
        _ = Task.Run(async () =>
        {
            var nextGuard = DateTime.UtcNow.AddSeconds(30);
            while (!autoImportToken.IsCancellationRequested)
            {
                try { await Task.Delay(20000, autoImportToken); } catch (OperationCanceledException) { break; }
                try
                {
                    var s = _settings.Current;
                    if (s.AutoImportReplays && !string.IsNullOrWhiteSpace(s.ReplaySourceFolder) && System.IO.Directory.Exists(s.ReplaySourceFolder))
                        _watcher.AutoImportNewReplays();
                }
                catch (Exception ex) { CrashLogger.Log("Auto replay import", ex); }
                if (DateTime.UtcNow >= nextGuard)
                {
                    nextGuard = DateTime.UtcNow.AddMinutes(5);
                    try
                    {
                        var guard = _archiveGuard.Check();
                        if (guard.ShouldAlert)
                            RunOnUi(() => ShowBalloon("Archive needs attention", guard.Summary, WinForms.ToolTipIcon.Warning, 8000));
                    }
                    catch (Exception ex) { CrashLogger.Log("Archive guard", ex); }
                }
            }
        });

        // Clips are always on; scan only when at least one clip folder exists.
        if (_settings.HasValidClipFolders())
        {
            _ = Task.Run(() =>
            {
                try { _clips.ScanAndRefresh(_settings.Current.ClipAutoLink); } catch { }
            });
        }

        ShowMainWindow();
    }

    // ---------- Tray ----------

    private void SetupTray()
    {
        try
        {
            var icon = Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
            _trayMenu = new WinForms.ContextMenuStrip();
            _trayMenu.Opening += (_, _) => BuildTrayMenu();
            BuildTrayMenu();

            _tray = new WinForms.NotifyIcon
            {
                Icon = icon ?? Drawing.SystemIcons.Application,
                Text = "NEXUS — automatic game tracking",
                Visible = true,
                ContextMenuStrip = _trayMenu
            };
            _tray.DoubleClick += (_, _) => OnTrayOpen();
            _tray.MouseClick += (_, e) =>
            {
                if (e.Button == WinForms.MouseButtons.Left) OnTrayOpen();
            };
            _tray.BalloonTipClicked += (_, _) => OnTrayOpen();
            UpdateTrayText();
        }
        catch { }
    }

    private void BuildTrayMenu()
    {
        if (_trayMenu == null) return;
        _trayMenu.Items.Clear();

        var open = new WinForms.ToolStripMenuItem("Open NEXUS");
        open.Font = new Drawing.Font(open.Font, Drawing.FontStyle.Bold);
        open.Click += (_, _) => OnTrayOpen();
        _trayMenu.Items.Add(open);
        _trayMenu.Items.Add(new WinForms.ToolStripSeparator());

        // Quick menu: turn automatic tracking on or off per game without opening the window.
        var trackingItem = new WinForms.ToolStripMenuItem("Auto tracking");
        foreach (var def in GameCatalog.All)
        {
            var game = def.Id;
            TrackingConfigRecord rec;
            try { rec = _tracking.Configs.GetRecord(game); }
            catch { continue; }
            var item = new WinForms.ToolStripMenuItem(def.Name) { Checked = rec.Enabled };
            item.Click += (_, _) => ToggleGameTracking(game);
            trackingItem.DropDownItems.Add(item);
        }
        _trayMenu.Items.Add(trackingItem);

        if (!string.IsNullOrEmpty(_activeGame))
        {
            var name = GameCatalog.Get(_activeGame)?.Name ?? _activeGame;
            var show = new WinForms.ToolStripMenuItem($"Show interface while {name} runs")
            {
                Checked = _gameOverride,
                Enabled = _window == null || _gameOverride
            };
            show.Click += (_, _) =>
            {
                _gameOverride = true;
                _closedForGame = false;
                ShowMainWindow();
                UpdateTrayText();
            };
            _trayMenu.Items.Add(show);
        }

        _trayMenu.Items.Add(new WinForms.ToolStripSeparator());
        var quit = new WinForms.ToolStripMenuItem("Quit NEXUS");
        quit.Click += (_, _) => Quit();
        _trayMenu.Items.Add(quit);

        var statusText = _activeGame != null
            ? $"Tracking {GameCatalog.Get(_activeGame)?.Name ?? _activeGame}"
            : "Automatic tracking on";
        var status = new WinForms.ToolStripMenuItem(statusText) { Enabled = false };
        _trayMenu.Items.Insert(1, status);
    }

    private void ToggleGameTracking(string game)
    {
        try
        {
            var rec = _tracking.Configs.GetRecord(game);
            rec.Enabled = !rec.Enabled;
            _tracking.Configs.Save(rec);
            if (!rec.Enabled) _tracking.Store.DeletePendingForGame(game);
            _tracking.OnConfigSaved(game);
        }
        catch { }
        UpdateTrayText();
    }

    private void OnTrayOpen()
    {
        if (_quitting) return;
        if (!string.IsNullOrEmpty(_activeGame))
        {
            _gameOverride = true;
        }
        _closedForGame = false;
        ShowMainWindow();
        UpdateTrayText();
    }

    private void UpdateTrayText()
    {
        if (_tray == null) return;
        try
        {
            var state = _activeGame != null
                ? $"{GameCatalog.Get(_activeGame)?.Name ?? _activeGame} · tracking"
                : "tray mode · tracking on";
            var text = $"NEXUS — {state}";
            _tray.Text = text.Length > 63 ? text[..63] : text;
        }
        catch { }
    }

    private void ShowBalloon(string title, string text, WinForms.ToolTipIcon icon = WinForms.ToolTipIcon.Info, int timeoutMs = 4500)
    {
        try { _tray?.ShowBalloonTip(timeoutMs, title, text, icon); } catch { }
    }

    /// <summary>Shows a Windows tray notice for background jobs such as clip exports.</summary>
    public void ShowNotice(string title, string text)
    {
        ShowBalloon(title, text, WinForms.ToolTipIcon.Info, 5000);
    }

    // ---------- Window lifecycle ----------

    public void ShowMainWindow()
    {
        if (_quitting || _disposed) return;
        if (_window != null)
        {
            if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
            _window.Activate();
            _window.Topmost = true;
            _window.Topmost = false;
            _window.Focus();
            return;
        }

        if (!string.IsNullOrEmpty(_activeGame)) _gameOverride = true;
        _closedForGame = false;
        var win = new MainWindow(this);
        _window = win;
        win.Closed += (_, _) =>
        {
            if (ReferenceEquals(_window, win)) _window = null;
            UpdateTrayText();
        };
        win.Show();
        win.Activate();
    }

    /// <summary>Closes the window and disposes its WebView. NEXUS keeps running in the tray.</summary>
    public void CloseWindowToTray(MainWindow? window = null)
    {
        var w = window ?? _window;
        if (w == null) return;
        if (ReferenceEquals(_window, w)) _window = null;
        try { w.CloseForHost(); } catch { }
        // Release the window and WebView objects, then return unused pages to Windows
        // so the tray process uses as little memory as possible.
        _ = Task.Run(async () =>
        {
            await Task.Delay(600);
            TrimWorkingSet();
        });
        if (!_trayHintShown)
        {
            _trayHintShown = true;
            ShowBalloon("NEXUS is still running in the tray",
                "Automatic game tracking continues in the background. Double-click the tray icon to open NEXUS.");
        }
        UpdateTrayText();
    }

    /// <summary>Called by the window when the user closes it (X button, Alt+F4, close command).
    /// Closing the window always quits NEXUS completely. NEXUS never reopens by itself.</summary>
    public void RequestClose(MainWindow window)
    {
        if (_quitting || _disposed) return;
        Quit();
    }

    /// <summary>Legacy entry point kept for the hidden close overlay. X now always quits.</summary>
    public void ApplyCloseChoice(MainWindow window, bool toTray, bool dontAsk)
    {
        if (_quitting || _disposed) return;
        if (toTray)
        {
            _closedForGame = false;
            CloseWindowToTray(window);
        }
        else
        {
            Quit();
        }
    }

    public void Quit()
    {
        if (_quitting) return;
        _quitting = true;
        Dispose();
        try { Application.Current?.Shutdown(); } catch { }
    }

    // ---------- Tracking events ----------

    private void OnMatchSaved(TrackedMatch match)
    {
        RunOnUi(() =>
        {
            if (!_settings.Current.NotifyOnMatchSaved) return;
            var game = GameCatalog.Get(match.Game)?.Name ?? match.Game;
            ShowBalloon($"Match saved · {game}", GameStatsCalculator.Describe(match));
            UpdateTrayText();
        });
    }

    private void OnTrackingChanged(TrackingOverview overview)
    {
        RunOnUi(() => ApplyTrackingState(overview));
    }

    private void ApplyTrackingState(TrackingOverview overview)
    {
        if (_quitting || _disposed) return;
        var active = overview.ActiveGame;
        if (string.Equals(active, _activeGame, StringComparison.OrdinalIgnoreCase)) return;

        _activeGame = active;
        _gameOverride = false;
        var gameName = overview.ActiveGameName ?? active ?? string.Empty;

        if (!string.IsNullOrEmpty(active))
        {
            // A tracked game started. Free the WebView memory and keep only lightweight tracking.
            if (_window != null)
            {
                _closedForGame = true;
                CloseWindowToTray(_window);
                ShowBalloon("Low-power mode",
                    $"{gameName} is running. NEXUS closed the interface to free memory. Tracking continues in the tray.");
            }
        }
        else
        {
            // The game closed. Never reopen the window by itself; the user opens it from the tray.
            if (_closedForGame)
            {
                _closedForGame = false;
                ShowBalloon("Game closed", "NEXUS is still in the tray. Open it from the tray icon when you need it.");
            }
        }
        UpdateTrayText();
    }

    [System.Runtime.InteropServices.DllImport("psapi.dll")]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    private static void TrimWorkingSet()
    {
        try
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            using var proc = System.Diagnostics.Process.GetCurrentProcess();
            EmptyWorkingSet(proc.Handle);
        }
        catch { }
    }

    private static void RunOnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return;
        if (dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _autoImportCts?.Cancel(); _autoImportCts?.Dispose(); } catch { }
        try { _mirror.Dispose(); } catch { }
        _tracking.MatchSaved -= OnMatchSaved;
        _tracking.StatusChanged -= OnTrackingChanged;
        try { _tracking.Dispose(); } catch { }
        try { _watcher.Dispose(); } catch { }
        try
        {
            if (_tray != null)
            {
                _tray.Visible = false;
                _tray.Dispose();
                _tray = null;
            }
            _trayMenu?.Dispose();
            _trayMenu = null;
        }
        catch { }
    }
}
