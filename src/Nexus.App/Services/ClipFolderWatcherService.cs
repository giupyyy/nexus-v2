using System.IO;

namespace Nexus.App.Services;

public sealed class ClipFolderWatcherStatus
{
    public bool Enabled { get; set; }
    public bool Watching { get; set; }
    public List<string> Folders { get; set; } = new();
    public string? LastChangeUtc { get; set; }
    public string? LastError { get; set; }
}

/// <summary>
/// Watches the configured clip folders and calls a debounced callback when a finished
/// clip file appears. Temporary and unfinished recorder files are ignored.
/// </summary>
public sealed class ClipFolderWatcherService : IDisposable
{
    private static readonly HashSet<string> ClipExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".mov", ".webm", ".m4v", ".avi"
    };

    private static readonly HashSet<string> IgnoredExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".tmp", ".temp", ".part", ".crdownload", ".filepart", ".ts", ".partial"
    };

    private const int DebounceMs = 1500;
    private const int StabilityDelayMs = 500;

    private readonly object _sync = new();
    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly List<string> _folders = new();
    private readonly Dictionary<string, long> _pending = new(StringComparer.OrdinalIgnoreCase);
    private Timer? _debounce;
    private Action? _onChanged;
    private bool _disposed;

    public bool Enabled { get; private set; }
    public string? LastChangeUtc { get; private set; }
    public string? LastError { get; private set; }

    public ClipFolderWatcherStatus Status
    {
        get
        {
            lock (_sync)
            {
                return new ClipFolderWatcherStatus
                {
                    Enabled = Enabled,
                    Watching = _watchers.Count > 0,
                    Folders = _folders.ToList(),
                    LastChangeUtc = LastChangeUtc,
                    LastError = LastError
                };
            }
        }
    }

    /// <summary>Returns true when the path has a supported clip extension and is not a temporary file.</summary>
    public static bool IsCandidateClipFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (ShouldIgnorePath(path)) return false;
        var ext = Path.GetExtension(path);
        return !string.IsNullOrWhiteSpace(ext) && ClipExtensions.Contains(ext);
    }

    /// <summary>Returns true for temporary or incomplete files that recorders create before a clip is finished.</summary>
    public static bool ShouldIgnorePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return true;
        string name;
        try { name = Path.GetFileName(path); }
        catch { return true; }
        if (string.IsNullOrWhiteSpace(name)) return true;
        if (name.StartsWith("~", StringComparison.Ordinal) || name.StartsWith(".", StringComparison.Ordinal)) return true;
        var ext = Path.GetExtension(name);
        if (!string.IsNullOrWhiteSpace(ext) && IgnoredExtensions.Contains(ext)) return true;
        return name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".part", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".crdownload", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Replaces the active watchers. Safe to call at any time and from any thread.</summary>
    public void Configure(IEnumerable<string>? folders, bool enabled, Action? onChanged)
    {
        lock (_sync)
        {
            if (_disposed) return;

            foreach (var watcher in _watchers)
            {
                try
                {
                    watcher.EnableRaisingEvents = false;
                    watcher.Dispose();
                }
                catch { }
            }
            _watchers.Clear();
            _folders.Clear();
            _pending.Clear();
            try { _debounce?.Dispose(); } catch { }
            _debounce = null;

            Enabled = enabled;
            _onChanged = onChanged;
            LastError = null;

            if (!enabled) return;

            var roots = (folders ?? Enumerable.Empty<string>())
                .Where(f => !string.IsNullOrWhiteSpace(f))
                .Select(f => { try { return Path.GetFullPath(f.Trim()); } catch { return string.Empty; } })
                .Where(f => f.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var root in roots)
            {
                try
                {
                    if (!Directory.Exists(root)) continue;
                    var watcher = new FileSystemWatcher(root)
                    {
                        IncludeSubdirectories = true,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite | NotifyFilters.CreationTime,
                        InternalBufferSize = 64 * 1024
                    };
                    watcher.Created += (_, e) => Enqueue(e.FullPath);
                    watcher.Changed += (_, e) => Enqueue(e.FullPath);
                    watcher.Renamed += (_, e) => Enqueue(e.FullPath);
                    watcher.Error += (_, e) =>
                    {
                        try { LastError = e.GetException().Message; } catch { }
                    };
                    watcher.EnableRaisingEvents = true;
                    _watchers.Add(watcher);
                    _folders.Add(root);
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                }
            }
        }
    }

    private void Enqueue(string? path)
    {
        if (!IsCandidateClipFile(path)) return;
        lock (_sync)
        {
            if (_disposed || !Enabled) return;
            long length = 0;
            try
            {
                var info = new FileInfo(path!);
                if (info.Exists) length = info.Length;
            }
            catch { }
            _pending[path!] = length;
            try { _debounce?.Dispose(); } catch { }
            _debounce = new Timer(OnDebounce, null, DebounceMs, Timeout.Infinite);
        }
    }

    private void OnDebounce(object? state)
    {
        List<KeyValuePair<string, long>> batch;
        lock (_sync)
        {
            if (_disposed) return;
            batch = _pending.ToList();
            _pending.Clear();
            try { _debounce?.Dispose(); } catch { }
            _debounce = null;
        }
        if (batch.Count == 0) return;
        _ = Task.Run(() => ProcessBatchAsync(batch));
    }

    private async Task ProcessBatchAsync(List<KeyValuePair<string, long>> batch)
    {
        try
        {
            await Task.Delay(StabilityDelayMs).ConfigureAwait(false);
            var ready = false;
            var retry = new List<KeyValuePair<string, long>>();
            foreach (var entry in batch)
            {
                var path = entry.Key;
                if (!IsCandidateClipFile(path)) continue;
                FileInfo info;
                try { info = new FileInfo(path); }
                catch { continue; }
                if (!info.Exists) continue;
                if (info.Length <= 0 || info.Length != entry.Value || !CanOpenForRead(path))
                {
                    retry.Add(new KeyValuePair<string, long>(path, info.Length));
                    continue;
                }
                ready = true;
            }

            if (retry.Count > 0)
            {
                lock (_sync)
                {
                    if (_disposed) return;
                    foreach (var item in retry)
                    {
                        if (!_pending.ContainsKey(item.Key)) _pending[item.Key] = item.Value;
                    }
                    if (_pending.Count > 0)
                    {
                        try { _debounce?.Dispose(); } catch { }
                        _debounce = new Timer(OnDebounce, null, 1000, Timeout.Infinite);
                    }
                }
            }

            if (!ready) return;
            Action? callback;
            lock (_sync)
            {
                if (_disposed) return;
                LastChangeUtc = DateTime.UtcNow.ToString("O");
                callback = _onChanged;
            }
            try { callback?.Invoke(); }
            catch (Exception ex) { LastError = ex.Message; }
        }
        catch { }
    }

    private static bool CanOpenForRead(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return stream.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var watcher in _watchers)
            {
                try
                {
                    watcher.EnableRaisingEvents = false;
                    watcher.Dispose();
                }
                catch { }
            }
            _watchers.Clear();
            _pending.Clear();
            try { _debounce?.Dispose(); } catch { }
            _debounce = null;
            _onChanged = null;
        }
    }
}
