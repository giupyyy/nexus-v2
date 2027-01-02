using System.Globalization;

namespace Nexus.App.Services;

/// <summary>One background clip export job. Serializable to the UI as-is.</summary>
public sealed class ClipExportJob
{
    public string Id { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Status { get; set; } = "queued"; // queued | running | done | failed | cancelled
    public int Progress { get; set; }
    public string Message { get; set; } = string.Empty;
    public string OutputPath { get; set; } = string.Empty;
    public string Error { get; set; } = string.Empty;
    public string CreatedAtUtc { get; set; } = string.Empty;
    public string? StartedAtUtc { get; set; }
    public string? FinishedAtUtc { get; set; }
    public bool CanCancel => Status == "queued" || Status == "running";
    public bool CanRetry => Status == "failed" || Status == "cancelled";
}

/// <summary>
/// In-memory single-worker export queue. Exports run off the UI thread, report progress,
/// can be cancelled, and failed or cancelled jobs can be retried with the same request.
/// </summary>
public sealed class ClipExportQueueService
{
    private const int MaxJobs = 30;

    private sealed class JobEntry
    {
        public ClipExportJob Job { get; set; } = new();
        public Func<CancellationToken, Action<int, string>, Task<StudioExportResult>> Runner { get; set; } = null!;
        public CancellationTokenSource? Cts { get; set; }
        public bool Removed { get; set; }
        public long Sequence { get; set; }
    }

    private readonly object _gate = new();
    private readonly List<JobEntry> _jobs = new();
    private readonly Queue<JobEntry> _pending = new();
    private bool _workerRunning;
    private long _sequence;

    /// <summary>Called when a job is added, changes state/progress, or is removed. May run on a worker thread.</summary>
    public Action<ClipExportJob>? Changed { get; set; }

    public ClipExportJob Enqueue(
        string type,
        string title,
        string outputPath,
        Func<CancellationToken, Action<int, string>, Task<StudioExportResult>> runner)
    {
        if (runner == null) throw new ArgumentNullException(nameof(runner));
        var now = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        var entry = new JobEntry
        {
            Job = new ClipExportJob
            {
                Id = Guid.NewGuid().ToString("N"),
                Type = string.IsNullOrWhiteSpace(type) ? "montage" : type.Trim(),
                Title = string.IsNullOrWhiteSpace(title) ? "Clip export" : title.Trim(),
                Status = "queued",
                Progress = 0,
                Message = "Queued",
                OutputPath = outputPath ?? string.Empty,
                CreatedAtUtc = now
            },
            Runner = runner,
            Sequence = ++_sequence
        };
        ClipExportJob snapshot;
        lock (_gate)
        {
            _jobs.Add(entry);
            _pending.Enqueue(entry);
            TrimHistoryLocked();
            snapshot = Clone(entry.Job);
            if (!_workerRunning)
            {
                _workerRunning = true;
                _ = Task.Run(WorkerLoopAsync);
            }
        }
        Notify(snapshot);
        return snapshot;
    }

    public IReadOnlyList<ClipExportJob> List()
    {
        lock (_gate)
        {
            return _jobs
                .OrderByDescending(j => j.Sequence)
                .Select(j => Clone(j.Job))
                .ToList();
        }
    }

    public ClipExportJob? Find(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        lock (_gate)
        {
            var entry = _jobs.FirstOrDefault(j => string.Equals(j.Job.Id, id, StringComparison.OrdinalIgnoreCase));
            return entry == null ? null : Clone(entry.Job);
        }
    }

    public int ActiveCount
    {
        get
        {
            lock (_gate) return _jobs.Count(j => j.Job.Status == "queued" || j.Job.Status == "running");
        }
    }

    public bool Cancel(string? id, out string message)
    {
        if (string.IsNullOrWhiteSpace(id)) { message = "Missing export job id."; return false; }
        ClipExportJob? snapshot = null;
        lock (_gate)
        {
            var entry = _jobs.FirstOrDefault(j => string.Equals(j.Job.Id, id, StringComparison.OrdinalIgnoreCase));
            if (entry == null) { message = "Export job was not found."; return false; }
            if (entry.Job.Status != "queued" && entry.Job.Status != "running")
            {
                message = "This export has already finished.";
                return false;
            }
            entry.Job.Status = "cancelled";
            entry.Job.Message = "Cancelled";
            entry.Job.FinishedAtUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            try { entry.Cts?.Cancel(); } catch { }
            snapshot = Clone(entry.Job);
        }
        Notify(snapshot);
        message = "Export cancelled.";
        return true;
    }

    public ClipExportJob? Retry(string? id, out string message)
    {
        if (string.IsNullOrWhiteSpace(id)) { message = "Missing export job id."; return null; }
        ClipExportJob? snapshot = null;
        lock (_gate)
        {
            var entry = _jobs.FirstOrDefault(j => string.Equals(j.Job.Id, id, StringComparison.OrdinalIgnoreCase));
            if (entry == null) { message = "Export job was not found."; return null; }
            if (entry.Removed) { message = "Export job was removed."; return null; }
            if (entry.Job.Status != "failed" && entry.Job.Status != "cancelled")
            {
                message = "Only failed or cancelled exports can be retried.";
                return null;
            }
            entry.Job.Status = "queued";
            entry.Job.Progress = 0;
            entry.Job.Message = "Queued for retry";
            entry.Job.Error = string.Empty;
            entry.Job.StartedAtUtc = null;
            entry.Job.FinishedAtUtc = null;
            _pending.Enqueue(entry);
            snapshot = Clone(entry.Job);
            if (!_workerRunning)
            {
                _workerRunning = true;
                _ = Task.Run(WorkerLoopAsync);
            }
        }
        Notify(snapshot);
        message = "Export queued again.";
        return snapshot;
    }

    public bool Remove(string? id, out string message)
    {
        if (string.IsNullOrWhiteSpace(id)) { message = "Missing export job id."; return false; }
        ClipExportJob? snapshot = null;
        lock (_gate)
        {
            var entry = _jobs.FirstOrDefault(j => string.Equals(j.Job.Id, id, StringComparison.OrdinalIgnoreCase));
            if (entry == null) { message = "Export job was not found."; return false; }
            if (entry.Job.Status == "running")
            {
                message = "Stop the export before removing it.";
                return false;
            }
            entry.Removed = true;
            try { entry.Cts?.Cancel(); } catch { }
            snapshot = Clone(entry.Job);
            _jobs.Remove(entry);
        }
        Notify(snapshot);
        message = "Export removed from the queue.";
        return true;
    }

    private async Task WorkerLoopAsync()
    {
        while (true)
        {
            JobEntry? entry = null;
            ClipExportJob? startSnapshot = null;
            lock (_gate)
            {
                while (_pending.Count > 0)
                {
                    var candidate = _pending.Dequeue();
                    if (candidate.Removed || candidate.Job.Status != "queued") continue;
                    candidate.Cts = new CancellationTokenSource();
                    candidate.Job.Status = "running";
                    candidate.Job.Progress = 2;
                    candidate.Job.Message = "Starting export…";
                    candidate.Job.StartedAtUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
                    entry = candidate;
                    startSnapshot = Clone(candidate.Job);
                    break;
                }
                if (entry == null)
                {
                    _workerRunning = false;
                    return;
                }
            }

            Notify(startSnapshot);
            var ct = entry.Cts!.Token;
            Action<int, string> report = (progress, message) =>
            {
                ClipExportJob? snapshot = null;
                lock (_gate)
                {
                    if (entry.Removed || entry.Job.Status != "running") return;
                    var clamped = Math.Clamp(progress, 0, 99);
                    if (clamped < entry.Job.Progress) return;
                    entry.Job.Progress = clamped;
                    if (!string.IsNullOrWhiteSpace(message)) entry.Job.Message = message!;
                    snapshot = Clone(entry.Job);
                }
                if (snapshot != null) Notify(snapshot);
            };

            StudioExportResult result;
            try
            {
                result = await entry.Runner(ct, report).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                result = new StudioExportResult { Ok = false, Message = "The export was cancelled." };
            }
            catch (Exception ex)
            {
                result = new StudioExportResult { Ok = false, Message = ex.Message };
            }

            ClipExportJob? doneSnapshot = null;
            lock (_gate)
            {
                try { entry.Cts?.Dispose(); } catch { }
                entry.Cts = null;
                if (entry.Removed) continue;

                if (entry.Job.Status == "cancelled" || ct.IsCancellationRequested)
                {
                    entry.Job.Status = "cancelled";
                    entry.Job.Message = "Cancelled";
                    entry.Job.Error = string.Empty;
                    entry.Job.Progress = Math.Min(entry.Job.Progress, 99);
                }
                else if (result.Ok)
                {
                    entry.Job.Status = "done";
                    entry.Job.Progress = 100;
                    entry.Job.Message = string.IsNullOrWhiteSpace(result.Message) ? "Export finished" : result.Message;
                    entry.Job.Error = string.Empty;
                    if (!string.IsNullOrWhiteSpace(result.Path)) entry.Job.OutputPath = result.Path;
                }
                else
                {
                    entry.Job.Status = "failed";
                    var error = string.IsNullOrWhiteSpace(result.Message) ? "The export failed." : result.Message;
                    entry.Job.Message = error;
                    entry.Job.Error = error;
                }
                entry.Job.FinishedAtUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
                TrimHistoryLocked();
                doneSnapshot = Clone(entry.Job);
            }
            Notify(doneSnapshot);
        }
    }

    private void TrimHistoryLocked()
    {
        if (_jobs.Count <= MaxJobs) return;
        var removable = _jobs
            .Where(j => j.Job.Status != "queued" && j.Job.Status != "running")
            .OrderBy(j => j.Sequence)
            .ToList();
        while (_jobs.Count > MaxJobs && removable.Count > 0)
        {
            var oldest = removable[0];
            removable.RemoveAt(0);
            oldest.Removed = true;
            _jobs.Remove(oldest);
        }
    }

    private void Notify(ClipExportJob? job)
    {
        if (job == null) return;
        try { Changed?.Invoke(job); } catch { }
    }

    private static ClipExportJob Clone(ClipExportJob job) => new()
    {
        Id = job.Id,
        Type = job.Type,
        Title = job.Title,
        Status = job.Status,
        Progress = job.Progress,
        Message = job.Message,
        OutputPath = job.OutputPath,
        Error = job.Error,
        CreatedAtUtc = job.CreatedAtUtc,
        StartedAtUtc = job.StartedAtUtc,
        FinishedAtUtc = job.FinishedAtUtc
    };
}
