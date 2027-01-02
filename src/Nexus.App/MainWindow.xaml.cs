using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Nexus.App.Bridge;
using Nexus.App.Models;
using Nexus.App.Services;
using Nexus.App.Services.Tracking;

namespace Nexus.App;

/// <summary>
/// The visible NEXUS window (frameless WPF + WebView2). It is created by AppHost when
/// the interface opens and fully disposed when the window closes to the tray or while
/// a tracked game runs. Services and automatic tracking live in AppHost.
/// </summary>
public partial class MainWindow : Window
{
    private readonly AppHost _host;

    /// <summary>Shows a Windows tray notice for a finished background job.</summary>
    public void ShowTrayNotice(string title, string text)
    {
        try { _host.ShowNotice(title, text); } catch { }
    }

    private readonly DatabaseService _db;
    private readonly SettingsService _settings;
    private readonly TournamentService _tournaments;
    private readonly ReplayWatcherService _watcher;
    private readonly ClipLibraryService _clips;
    private readonly SystemMonitorService _monitor;
    private readonly CustomizationService _customization;
    private readonly AutoTrackingService _tracking;
    private NexusBridge? _bridge;

    // Window close control: the host decides between tray, prompt dialog and quit.
    private bool _allowClose;
    private bool _closeRequestQueued;
    private bool _webReady;

    // Frameless window: WebView2 child windows pass edge hit-tests to the WPF window so resizing works.
    private static MainWindow? _instance;
    private readonly SubclassProc _subclassProc;
    private readonly HashSet<IntPtr> _hookedChildren = new();

    public MainWindow(AppHost host)
    {
        InitializeComponent();
        _instance = this;
        _subclassProc = WebViewSubclassProc;

        _host = host;
        _db = host.Db;
        _settings = host.Settings;
        _tournaments = host.Tournaments;
        _watcher = host.Watcher;
        _clips = host.Clips;
        _customization = host.Customization;
        _tracking = host.Tracking;
        _monitor = new SystemMonitorService();

        RestoreWindowPlacement();

        SourceInitialized += OnSourceInitialized;
        PreviewKeyDown += OnPreviewKeyDown;
        StateChanged += OnWindowStateChanged;
        Loaded += OnLoaded;
        Closing += OnClosing;
        Closed += OnClosed;
    }

    // ---------- Close prompt (themed dialog) ----------

    /// <summary>Called by AppHost when the close prompt setting is on.</summary>
    public void ShowClosePrompt()
    {
        if (CloseOverlay.Visibility == Visibility.Visible) return;
        CloseDontAsk.IsChecked = false;
        // WPF content cannot draw over the WebView2 HWND, so hide the WebView while the dialog shows.
        try { WebView.Visibility = Visibility.Hidden; } catch { }
        CloseOverlay.Visibility = Visibility.Visible;
        try { CloseTrayButton.Focus(); } catch { }
    }

    private void CloseTray_Click(object sender, RoutedEventArgs e)
    {
        CloseOverlay.Visibility = Visibility.Collapsed;
        _host.ApplyCloseChoice(this, toTray: true, dontAsk: CloseDontAsk.IsChecked == true);
    }

    private void CloseQuit_Click(object sender, RoutedEventArgs e)
    {
        CloseOverlay.Visibility = Visibility.Collapsed;
        _host.ApplyCloseChoice(this, toTray: false, dontAsk: CloseDontAsk.IsChecked == true);
    }

    private void CloseCancel_Click(object sender, RoutedEventArgs e) => CancelClosePrompt();

    private void CancelClosePrompt()
    {
        CloseOverlay.Visibility = Visibility.Collapsed;
        try { WebView.Visibility = Visibility.Visible; } catch { }
        try { Activate(); Focus(); } catch { }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && CloseOverlay.Visibility == Visibility.Visible)
        {
            e.Handled = true;
            CancelClosePrompt();
        }
    }

    /// <summary>Lets AppHost really close the window (to tray or on quit).</summary>
    public void CloseForHost()
    {
        _allowClose = true;
        Close();
    }

    public void MinimizeWindow()
    {
        if (_settings.Current.MinimizeToTray)
        {
            _host.CloseWindowToTray(this);
            return;
        }
        WindowState = WindowState.Minimized;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        SaveWindowPlacement();
        if (_allowClose || _host.IsQuitting) return;
        e.Cancel = true;
        if (CloseOverlay.Visibility == Visibility.Visible || _closeRequestQueued) return;
        _closeRequestQueued = true;
        // Let WPF finish this cancelled close first. Calling Close() again inside Closing
        // is ignored, which made the X button need a second click.
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _closeRequestQueued = false;
            _host.RequestClose(this);
        }));
    }

    private void RestoreWindowPlacement()
    {
        try
        {
            var s = _settings.Current;
            if (s.WindowWidth < MinWidth || s.WindowHeight < MinHeight ||
                double.IsNaN(s.WindowWidth) || double.IsNaN(s.WindowHeight) ||
                double.IsNaN(s.WindowLeft) || double.IsNaN(s.WindowTop))
                return;

            var vLeft = SystemParameters.VirtualScreenLeft;
            var vTop = SystemParameters.VirtualScreenTop;
            var vWidth = SystemParameters.VirtualScreenWidth;
            var vHeight = SystemParameters.VirtualScreenHeight;
            if (vWidth <= 0 || vHeight <= 0) return;

            WindowStartupLocation = WindowStartupLocation.Manual;
            Width = Math.Min(Math.Max(s.WindowWidth, MinWidth), vWidth);
            Height = Math.Min(Math.Max(s.WindowHeight, MinHeight), vHeight);
            // Keep at least 160 px of the window reachable horizontally and the title bar visible.
            Left = Math.Clamp(s.WindowLeft, vLeft - Width + 160, vLeft + vWidth - 160);
            Top = Math.Clamp(s.WindowTop, vTop, Math.Max(vTop, vTop + vHeight - 80));
            if (s.WindowMaximized) WindowState = WindowState.Maximized;
        }
        catch { }
    }

    private void SaveWindowPlacement()
    {
        try
        {
            var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            if (bounds.IsEmpty || bounds.Width < MinWidth || bounds.Height < MinHeight) return;
            if (double.IsNaN(bounds.Left) || double.IsNaN(bounds.Top) || double.IsNaN(bounds.Width) || double.IsNaN(bounds.Height)) return;
            var maximized = WindowState == WindowState.Maximized;
            var s = _settings.Current;
            var left = Math.Round(bounds.Left, 1);
            var top = Math.Round(bounds.Top, 1);
            var width = Math.Round(bounds.Width, 1);
            var height = Math.Round(bounds.Height, 1);
            if (s.WindowLeft == left && s.WindowTop == top && s.WindowWidth == width && s.WindowHeight == height && s.WindowMaximized == maximized)
                return;
            s.WindowLeft = left;
            s.WindowTop = top;
            s.WindowWidth = width;
            s.WindowHeight = height;
            s.WindowMaximized = maximized;
            _settings.Save(s);
        }
        catch { }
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

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        // Enable Windows 11 native dark mode & rounded corners
        int dark = 1;
        DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
        int cornerPreference = 2; // DWMWCP_ROUND
        DwmSetWindowAttribute(hwnd, 33, ref cornerPreference, sizeof(int)); // DWMWA_WINDOW_CORNER_PREFERENCE

        // A frameless window maximizes over the taskbar by default. Clamp the maximized
        // rectangle to the monitor work area so the taskbar never covers the bottom edge.
        var source = PresentationSource.FromVisual(this) as HwndSource;
        source?.AddHook(WindowProc);
    }

    private const uint WM_GETMINMAXINFO = 0x0024;
    private const uint MONITOR_DEFAULTTONEAREST = 2;

    private IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_GETMINMAXINFO)
        {
            var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            if (monitor != IntPtr.Zero)
            {
                var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfo(monitor, ref info))
                {
                    var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
                    mmi.ptMaxPosition.X = info.rcWork.Left - info.rcMonitor.Left;
                    mmi.ptMaxPosition.Y = info.rcWork.Top - info.rcMonitor.Top;
                    mmi.ptMaxSize.X = info.rcWork.Right - info.rcWork.Left;
                    mmi.ptMaxSize.Y = info.rcWork.Bottom - info.rcWork.Top;
                    Marshal.StructureToPtr(mmi, lParam, true);
                }
            }
        }
        return IntPtr.Zero;
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        bool max = WindowState == WindowState.Maximized;
        RootBorder.BorderThickness = max ? new Thickness(0) : new Thickness(1);
        RootBorder.Margin = new Thickness(0);
        _bridge?.Emit("window:state", new { isMaximized = max });
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => MinimizeWindow();

    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var userDataDir = Path.Combine(_db.DataDirectory, "WebView2");
            Directory.CreateDirectory(userDataDir);

            var env = await CoreWebView2Environment.CreateAsync(null, userDataDir);
            await WebView.EnsureCoreWebView2Async(env);

            var core = WebView.CoreWebView2;
            // App files are local and change with every update. Disable the WebView cache
            // so an update never shows the previous interface from cache.
            try { await core.CallDevToolsProtocolMethodAsync("Network.setCacheDisabled", "{\"cacheDisabled\":true}"); } catch { }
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
                _host.DataSafety,
                json => Dispatcher.BeginInvoke(() =>
                {
                    try { WebView.CoreWebView2?.PostWebMessageAsJson(json); }
                    catch { }
                }),
                () => _host.Quit());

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
            // Child windows of the WebView are created shortly after navigation starts; hook them a few times.
            _ = Task.Run(async () =>
            {
                for (int i = 0; i < 6 && !_allowClose && !_host.IsQuitting; i++)
                {
                    await Task.Delay(400);
                    try { await Dispatcher.BeginInvoke(HookWebViewChildren); } catch { }
                }
            });
        }
        catch (Exception ex)
        {
            CrashLogger.Log("WebView startup", ex);
            ShowFallback($"Failed to initialize NEXUS UI:\n{ex.Message}\n\nMake sure Microsoft Edge WebView2 Runtime is installed.");
        }
    }

    private void OnMediaResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        try
        {
            var uri = new Uri(e.Request.Uri);

            if (string.Equals(uri.AbsolutePath, "/wallpaper", StringComparison.OrdinalIgnoreCase))
            {
                // Serves bundled gallery wallpaper previews from wwwroot/assets/wallpapers.
                var wid = ExtractQueryParam(uri.Query, "id") ?? string.Empty;
                if (!System.Text.RegularExpressions.Regex.IsMatch(wid, "^[a-z0-9-]+\\.svg$"))
                {
                    e.Response = WebView.CoreWebView2.Environment.CreateWebResourceResponse(null, 404, "Not Found", "");
                    return;
                }
                var wpDir = Path.Combine(AppContext.BaseDirectory, "wwwroot", "assets", "wallpapers");
                var wpPath = Path.Combine(wpDir, wid);
                if (!File.Exists(wpPath))
                {
                    e.Response = WebView.CoreWebView2.Environment.CreateWebResourceResponse(null, 404, "Not Found", "");
                    return;
                }
                var wpStream = new FileStream(wpPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                e.Response = WebView.CoreWebView2.Environment.CreateWebResourceResponse(
                    wpStream, 200, "OK",
                    "Content-Type: image/svg+xml\r\nCache-Control: max-age=3600\r\nAccess-Control-Allow-Origin: *");
                return;
            }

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
                    $"Content-Type: {imageMime}\r\nCache-Control: no-store, max-age=0\r\nAccess-Control-Allow-Origin: https://nexus.local");
                return;
            }

            if (!_settings.HasValidClipFolders())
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
                    var headers = $"Content-Type: {mime}\r\nAccept-Ranges: bytes\r\nContent-Range: bytes {start}-{end}/{totalLen}\r\nContent-Length: {len}\r\nAccess-Control-Allow-Origin: https://nexus.local";
                    e.Response = WebView.CoreWebView2.Environment.CreateWebResourceResponse(slice, 206, "Partial Content", headers);
                    return;
                }
            }

            var fullHeaders = $"Content-Type: {mime}\r\nAccept-Ranges: bytes\r\nContent-Length: {totalLen}\r\nAccess-Control-Allow-Origin: https://nexus.local";
            e.Response = WebView.CoreWebView2.Environment.CreateWebResourceResponse(fs, 200, "OK", fullHeaders);
        }
        catch
        {
            e.Response = WebView.CoreWebView2?.Environment.CreateWebResourceResponse(null, 500, "Error", "");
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
        ".svg" => "image/svg+xml",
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
        if (ReferenceEquals(_instance, this)) _instance = null;
        try { _bridge?.Dispose(); } catch { }
        _bridge = null;
        try { _monitor.Dispose(); } catch { }
        // Dispose the WebView2 control so its browser processes exit while NEXUS runs in the tray.
        try { WebView.Dispose(); } catch { }
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private const uint WM_NCLBUTTONDOWN = 0x00A1;
    private const int HTCAPTION = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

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
