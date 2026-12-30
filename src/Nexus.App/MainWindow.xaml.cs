using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using Nexus.App.Bridge;
using Nexus.App.Services;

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
    private NexusBridge? _bridge;

    public MainWindow()
    {
        InitializeComponent();

        _db = new DatabaseService();
        _settings = new SettingsService(_db);
        _tournaments = new TournamentService(_db);
        _watcher = new ReplayWatcherService(_db, _settings, _tournaments);
        _clips = new ClipLibraryService(_db, _settings);
        _monitor = new SystemMonitorService();
        _customization = new CustomizationService(_db);

        SourceInitialized += OnSourceInitialized;
        StateChanged += OnWindowStateChanged;
        Loaded += OnLoaded;
        Closed += OnClosed;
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
        bool max = WindowState == WindowState.Maximized;
        RootBorder.BorderThickness = max ? new Thickness(0) : new Thickness(1);
        RootBorder.Margin = max ? new Thickness(7) : new Thickness(0);
        _bridge?.Emit("window:state", new { isMaximized = max });
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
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
        _monitor.Dispose();
        _watcher.Dispose();
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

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
