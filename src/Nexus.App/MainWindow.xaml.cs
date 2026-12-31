using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Nexus.App.Bridge;
using Nexus.App.Models;
using Nexus.App.Services;
using Nexus.App.Services.Tracking;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace Nexus.App;

public partial class MainWindow : Window
{
    private readonly DatabaseService _db;
    private readonly SettingsService _settings;
    private readonly TournamentService _tournaments;
    private readonly ReplayWatcherService _watcher;
    private readonly ClipLibraryService _clips;
    private readonly SystemMonitorService _monitor;
    private readonly CustomizationService _customization;
    private readonly AutoTrackingService _tracking;
    private NexusBridge? _bridge;
    private WinForms.NotifyIcon? _tray;
    private bool _exiting;
    private bool _trayHintShown;

    // Power saving: suspend the WebView and system monitor while hidden in the tray or while a tracked game runs.
    private bool _powerSuspended;
    private bool _uiOverrideDuringGame;
    private string? _activeGame;
    private bool _webReady;

    // Frameless window: WebView2 child windows pass edge hit-tests to the WPF window so resizing works.
    private static MainWindow? _instance;
    private readonly SubclassProc _subclassProc;
    private readonly HashSet<IntPtr> _hookedChildren = new();

    public MainWindow()
    {
        InitializeComponent();
        _instance = this;
        _subclassProc = WebViewSubclassProc;

        _db = new DatabaseService();
        _settings = new SettingsService(_db);
        _tournaments = new TournamentService(_db);
        _watcher = new ReplayWatcherService(_db, _settings, _tournaments);
        _clips = new ClipLibraryService(_db, _settings);
        _monitor = new SystemMonitorService();
        _customization = new CustomizationService(_db);
        _tracking = new AutoTrackingService(_db, _settings, _watcher);
        _tracking.MatchSaved += match => Dispatcher.BeginInvoke(() => NotifyMatchSaved(match));
        _tracking.StatusChanged += OnTrackingStatus;

        SourceInitialized += OnSourceInitialized;
        StateChanged += OnWindowStateChanged;
        Loaded += OnLoaded;
        Closing += OnClosing;
        Closed += OnClosed;
    }

    // ---------- Tray, close-to-tray and match notifications ----------

    private void SetupTray()
    {
        try
        {
            var icon = Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
            _tray = new WinForms.NotifyIcon
            {
                Icon = icon ?? Drawing.SystemIcons.Application,
                Text = "NEXUS — automatic game tracking",
                Visible = true
            };
            var menu = new WinForms.ContextMenuStrip();
            menu.Items.Add("Open NEXUS", null, (_, _) => Dispatcher.Invoke(RestoreFromTray));
            menu.Items.Add("Exit NEXUS", null, (_, _) => Dispatcher.Invoke(ExitFromTray));
            _tray.ContextMenuStrip = menu;
            _tray.DoubleClick += (_, _) => Dispatcher.Invoke(RestoreFromTray);
            _tray.BalloonTipClicked += (_, _) => Dispatcher.Invoke(RestoreFromTray);
        }
        catch { }
    }

    private void HideToTray()
    {
        Hide();
        UpdatePowerState();
        if (!_trayHintShown && _tray != null)
        {
            _trayHintShown = true;
            try
            {
                _tray.ShowBalloonTip(3500, "NEXUS is still running in the tray",
                    "Automatic game tracking continues in the background. Double-click the tray icon to open NEXUS.",
                    WinForms.ToolTipIcon.Info);
            }
            catch { }
        }
    }

    private void RestoreFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        UpdatePowerState();
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    // ---------- Power saving: tray / game-running suspension ----------

    private void OnTrackingStatus(TrackingOverview overview)
    {
        if (!Dispatcher.HasShutdownStarted && !_exiting)
        {
            var active = overview.ActiveGame;
            Dispatcher.BeginInvoke(() =>
            {
                if (string.Equals(active, _activeGame, StringComparison.OrdinalIgnoreCase)) return;
                _activeGame = active;
                _uiOverrideDuringGame = false;
                UpdatePowerState();
            });
        }
    }

    private void ResumeUi_Click(object sender, RoutedEventArgs e)
    {
        _uiOverrideDuringGame = true;
        UpdatePowerState();
    }

    private void UpdatePowerState()
    {
        if (_exiting) return;
        bool gameRunning = !string.IsNullOrEmpty(_activeGame);
        bool hidden = !IsVisible || WindowState == WindowState.Minimized;
        bool overlay = gameRunning && !hidden && !_uiOverrideDuringGame;

        if (overlay)
        {
            var name = GameCatalog.Get(_activeGame!)?.Name ?? _activeGame;
            PowerOverlayTitle.Text = $"Low-power mode — {name} is running";
        }
        PowerOverlay.Visibility = overlay ? Visibility.Visible : Visibility.Collapsed;

        bool suspend = hidden || overlay;
        SetSuspended(suspend);
    }

    private void SetSuspended(bool suspend)
    {
        if (suspend == _powerSuspended) return;
        _powerSuspended = suspend;
        var core = WebView.CoreWebView2;

        if (suspend)
        {
            try { _monitor.Pause(); } catch { }
            if (_webReady && core != null)
            {
                try { _ = core.ExecuteScriptAsync("document.body.classList.add('fx-paused')"); } catch { }
                try { _ = core.TrySuspendAsync(); } catch { }
            }
            try { WebView.Visibility = Visibility.Hidden; } catch { }
        }
        else
        {
            try { WebView.Visibility = Visibility.Visible; } catch { }
            if (_webReady && core != null)
            {
                try { core.Resume(); } catch { }
                try { _ = core.ExecuteScriptAsync("document.body.classList.remove('fx-paused'); window.dispatchEvent(new Event('nexus:resumed'))"); } catch { }
            }
            try { _monitor.Resume(); } catch { }
        }
    }

    // ---------- Frameless window: native move loop + resize pass-through ----------

    public void BeginWindowDrag()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        ReleaseCapture();
        if (GetCursorPos(out var pt))
        {
            var lParam = (IntPtr)((pt.Y << 16) | (pt.X & 0xFFFF));
            SendMessage(hwnd, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, lParam);
        }
    }

    /// <summary>Starts the native window resize loop for a screen edge (n, s, e, w, ne, nw, se, sw).</summary>
    public void BeginWindowResize(string? edge)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || WindowState == WindowState.Maximized) return;
        int hit = (edge ?? string.Empty).ToLowerInvariant() switch
        {
            "n" => HTTOP,
            "s" => HTBOTTOM,
            "e" => HTRIGHT,
            "w" => HTLEFT,
            "ne" => HTTOPRIGHT,
            "nw" => HTTOPLEFT,
            "se" => HTBOTTOMRIGHT,
            "sw" => HTBOTTOMLEFT,
            _ => 0
        };
        if (hit == 0) return;
        ReleaseCapture();
        if (GetCursorPos(out var pt))
        {
            var lParam = (IntPtr)((pt.Y << 16) | (pt.X & 0xFFFF));
            SendMessage(hwnd, WM_NCLBUTTONDOWN, (IntPtr)hit, lParam);
        }
    }

    private const int HTLEFT = 10;
    private const int HTRIGHT = 11;
    private const int HTTOP = 12;
    private const int HTTOPLEFT = 13;
    private const int HTTOPRIGHT = 14;
    private const int HTBOTTOM = 15;
    private const int HTBOTTOMLEFT = 16;
    private const int HTBOTTOMRIGHT = 17;

    private delegate IntPtr SubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, UIntPtr uIdSubclass, IntPtr dwRefData);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc pfnSubclass, UIntPtr uIdSubclass, IntPtr dwRefData);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

    private static IntPtr WebViewSubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, UIntPtr uIdSubclass, IntPtr dwRefData)
    {
        const uint WM_NCHITTEST = 0x0084;
        const int HTTRANSPARENT = -1;
        if (uMsg == WM_NCHITTEST && _instance is { } win && win._webReady && win.WindowState != WindowState.Maximized)
        {
            long lp = lParam.ToInt64();
            int sx = unchecked((short)(lp & 0xFFFF));
            int sy = unchecked((short)((lp >> 16) & 0xFFFF));
            if (win.IsInResizeEdge(sx, sy)) return (IntPtr)HTTRANSPARENT;
        }
        return DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }

    private bool IsInResizeEdge(int screenX, int screenY)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return false;
        var pt = new POINT { X = screenX, Y = screenY };
        if (!ScreenToClient(hwnd, ref pt)) return false;
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (scale <= 0) scale = 1;
        double x = pt.X / scale, y = pt.Y / scale;
        const double edge = 6;
        return x < edge || y < edge || x > ActualWidth - edge || y > ActualHeight - edge;
    }

    public void HookWebViewChildren()
    {
        try
        {
            var root = new WindowInteropHelper(this).Handle;
            if (root == IntPtr.Zero) return;
            var sb = new StringBuilder(128);
            EnumChildWindows(root, (h, _) =>
            {
                sb.Clear();
                GetClassName(h, sb, sb.Capacity);
                var cls = sb.ToString();
                if (cls.StartsWith("Chrome_", StringComparison.Ordinal) && _hookedChildren.Add(h))
                {
                    SetWindowSubclass(h, _subclassProc, (UIntPtr)7, IntPtr.Zero);
                }
                return true;
            }, IntPtr.Zero);
        }
        catch { }
    }

    private void ExitFromTray()
    {
        _exiting = true;
        Close();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_exiting) return;
        if (_settings.Current.CloseToTray)
        {
            e.Cancel = true;
            HideToTray();
        }
    }

    private void NotifyMatchSaved(TrackedMatch match)
    {
        try
        {
            if (!_settings.Current.NotifyOnMatchSaved || _tray == null) return;
            var game = GameCatalog.Get(match.Game)?.Name ?? match.Game;
            _tray.ShowBalloonTip(4500, $"Match saved · {game}", GameStatsCalculator.Describe(match), WinForms.ToolTipIcon.Info);
        }
        catch { }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        // Enable Windows 11 native dark mode & rounded corners
        int dark = 1;
        DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
        int cornerPreference = 2; // DWMWCP_ROUND
        DwmSetWindowAttribute(hwnd, 33, ref cornerPreference, sizeof(int)); // DWMWA_WINDOW_CORNER_PREFERENCE
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized && _settings.Current.MinimizeToTray && !_exiting)
        {
            HideToTray();
            return;
        }
        bool max = WindowState == WindowState.Maximized;
        RootBorder.BorderThickness = max ? new Thickness(0) : new Thickness(1);
        RootBorder.Margin = max ? new Thickness(7) : new Thickness(0);
        UpdatePowerState();
        _bridge?.Emit("window:state", new { isMaximized = max });
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        SetupTray();
        StartupService.Apply(_settings.Current.StartWithWindows);
        _tracking.Start();

        // Clips are opt-in: only scan when the user has explicitly enabled them with a folder.
        if (_settings.Current.ClipsEnabled && _settings.HasValidClipFolders())
        {
            _ = Task.Run(() => _clips.ScanAndRefresh());
        }

        try
        {
            var userDataDir = Path.Combine(_db.DataDirectory, "WebView2");
            Directory.CreateDirectory(userDataDir);

            var env = await CoreWebView2Environment.CreateAsync(null, userDataDir);
            await WebView.EnsureCoreWebView2Async(env);

            var core = WebView.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsSwipeNavigationEnabled = false;
            core.Settings.AreDevToolsEnabled = true;
            core.NavigationCompleted += (_, _) => HookWebViewChildren();

            var wwwroot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
            if (!Directory.Exists(wwwroot))
            {
                ShowFallback($"UI assets folder not found at:\n{wwwroot}");
                return;
            }

            core.SetVirtualHostNameToFolderMapping(
                "nexus.local",
                wwwroot,
                CoreWebView2HostResourceAccessKind.Allow);

            // Serve opted-in local clips (HTTP Range) and chosen background image read-only
            core.AddWebResourceRequestedFilter("https://nexus-media.local/*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += OnMediaResourceRequested;

            // Profile links open in the default browser; no in-app app/game launcher exists.
            core.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
                if (Uri.TryCreate(args.Uri, UriKind.Absolute, out var uri) &&
                    (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
                {
                    try
                    {
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.ToString())
                        {
                            UseShellExecute = true
                        });
                    }
                    catch { }
                }
            };

            _bridge = new NexusBridge(
                this,
                _db,
                _settings,
                _customization,
                _tournaments,
                _watcher,
                _tracking,
                _clips,
                _monitor,
                json => Dispatcher.BeginInvoke(() =>
                {
                    try { WebView.CoreWebView2?.PostWebMessageAsJson(json); }
                    catch { }
                }));

            core.WebMessageReceived += async (_, args) =>
            {
                var raw = args.WebMessageAsJson;
                var response = await _bridge.HandleMessageAsync(raw);
                _ = Dispatcher.BeginInvoke(() =>
                {
                    try { WebView.CoreWebView2?.PostWebMessageAsJson(response); }
                    catch { }
                });
            };

            core.Navigate("https://nexus.local/index.html");
            _webReady = true;
            UpdatePowerState();
            // Child windows of the WebView are created shortly after navigation starts; hook them a few times.
            _ = Task.Run(async () =>
            {
                for (int i = 0; i < 6 && !_exiting; i++)
                {
                    await Task.Delay(400);
                    await Dispatcher.BeginInvoke(HookWebViewChildren);
                }
            });
        }
        catch (Exception ex)
        {
            ShowFallback($"Failed to initialize NEXUS UI:\n{ex.Message}\n\nMake sure Microsoft Edge WebView2 Runtime is installed.");
        }
    }

    private void OnMediaResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        try
        {
            var uri = new Uri(e.Request.Uri);

            if (string.Equals(uri.AbsolutePath, "/bg", StringComparison.OrdinalIgnoreCase))
            {
                var imagePath = _customization.GetBackgroundImagePath();
                if (imagePath == null || !File.Exists(imagePath))
                {
                    e.Response = WebView.CoreWebView2.Environment.CreateWebResourceResponse(null, 404, "Not Found", "");
                    return;
                }
                var imageMime = GetImageMime(Path.GetExtension(imagePath));
                var imgStream = new FileStream(imagePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                e.Response = WebView.CoreWebView2.Environment.CreateWebResourceResponse(
                    imgStream, 200, "OK",
                    $"Content-Type: {imageMime}\r\nCache-Control: no-cache\r\nAccess-Control-Allow-Origin: https://nexus.local");
                return;
            }

            if (!_settings.Current.ClipsEnabled || !_settings.HasValidClipFolders())
            {
                e.Response = WebView.CoreWebView2.Environment.CreateWebResourceResponse(null, 404, "Not Found", "");
                return;
            }

            var id = ExtractQueryParam(uri.Query, "id");
            if (string.IsNullOrWhiteSpace(id))
            {
                e.Response = WebView.CoreWebView2.Environment.CreateWebResourceResponse(null, 404, "Not Found", "");
                return;
            }

            var clip = _clips.GetClipById(id);
            if (clip == null || !File.Exists(clip.FilePath))
            {
                e.Response = WebView.CoreWebView2.Environment.CreateWebResourceResponse(null, 404, "Not Found", "");
                return;
            }

            var mime = GetVideoMime(Path.GetExtension(clip.FilePath));
            var fs = new FileStream(clip.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long totalLen = fs.Length;

            if (e.Request.Headers.Contains("Range"))
            {
                var rangeHeader = e.Request.Headers.GetHeader("Range");
                if (TryParseRange(rangeHeader, totalLen, out long start, out long end))
                {
                    long len = end - start + 1;
                    var slice = new SubStream(fs, start, len);
                    var headers = $"Content-Type: {mime}\r\nAccept-Ranges: bytes\r\nContent-Range: bytes {start}-{end}/{totalLen}\r\nContent-Length: {len}";
                    e.Response = WebView.CoreWebView2.Environment.CreateWebResourceResponse(slice, 206, "Partial Content", headers);
                    return;
                }
            }

            var fullHeaders = $"Content-Type: {mime}\r\nAccept-Ranges: bytes\r\nContent-Length: {totalLen}";
            e.Response = WebView.CoreWebView2.Environment.CreateWebResourceResponse(fs, 200, "OK", fullHeaders);
        }
        catch
        {
            e.Response = WebView.CoreWebView2.Environment.CreateWebResourceResponse(null, 500, "Error", "");
        }
    }

    private static string? ExtractQueryParam(string query, string key)
    {
        if (string.IsNullOrWhiteSpace(query)) return null;
        var trimmed = query.TrimStart('?');
        foreach (var part in trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = part.IndexOf('=');
            if (idx <= 0) continue;
            var k = Uri.UnescapeDataString(part[..idx]);
            if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase))
                return Uri.UnescapeDataString(part[(idx + 1)..]);
        }
        return null;
    }

    private static bool TryParseRange(string rangeHeader, long totalLen, out long start, out long end)
    {
        start = 0;
        end = totalLen - 1;
        if (string.IsNullOrWhiteSpace(rangeHeader) || !rangeHeader.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
            return false;

        var range = rangeHeader[6..].Split(',')[0].Trim();
        var parts = range.Split('-');
        if (parts.Length != 2) return false;

        if (!string.IsNullOrEmpty(parts[0]) && long.TryParse(parts[0], out var s)) start = s;
        if (!string.IsNullOrEmpty(parts[1]) && long.TryParse(parts[1], out var en)) end = en;
        else end = Math.Min(start + (4 * 1024 * 1024) - 1, totalLen - 1); // 4MB smooth streaming chunk

        if (start < 0 || start >= totalLen) return false;
        end = Math.Clamp(end, start, totalLen - 1);
        return true;
    }

    private static string GetImageMime(string ext) => ext.ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".webp" => "image/webp",
        ".bmp" => "image/bmp",
        ".gif" => "image/gif",
        _ => "application/octet-stream"
    };

    private static string GetVideoMime(string ext) => ext.ToLowerInvariant() switch
    {
        ".mp4" or ".m4v" => "video/mp4",
        ".webm" => "video/webm",
        ".mov" => "video/quicktime",
        ".mkv" => "video/x-matroska",
        _ => "application/octet-stream"
    };

    private void ShowFallback(string message)
    {
        WebView.Visibility = Visibility.Collapsed;
        FallbackBanner.Visibility = Visibility.Visible;
        FallbackMessage.Text = message;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        try
        {
            _tracking.Dispose();
            _monitor.Dispose();
            _watcher.Dispose();
            if (_tray != null)
            {
                _tray.Visible = false;
                _tray.Dispose();
                _tray = null;
            }
        }
        catch { }
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private const uint WM_NCLBUTTONDOWN = 0x00A1;
    private const int HTCAPTION = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    /// <summary>
    /// Bounded read-only stream wrapper for HTTP 206 byte-range video streaming inside WebView2.
    /// </summary>
    private sealed class SubStream : Stream
    {
        private readonly Stream _inner;
        private readonly long _start;
        private readonly long _length;
        private long _position;

        public SubStream(Stream inner, long start, long length)
        {
            _inner = inner;
            _start = start;
            _length = length;
            _inner.Seek(start, SeekOrigin.Begin);
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => _length;
        public override long Position
        {
            get => _position;
            set => Seek(value, SeekOrigin.Begin);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            long remaining = _length - _position;
            if (remaining <= 0) return 0;
            int toRead = (int)Math.Min(count, remaining);
            int read = _inner.Read(buffer, offset, toRead);
            _position += read;
            return read;
        }

        public override void Flush() { }

        public override long Seek(long offset, SeekOrigin origin)
        {
            long target = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                SeekOrigin.End => _length + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin))
            };
            target = Math.Clamp(target, 0, _length);
            _position = target;
            _inner.Seek(_start + target, SeekOrigin.Begin);
            return _position;
        }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) _inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
