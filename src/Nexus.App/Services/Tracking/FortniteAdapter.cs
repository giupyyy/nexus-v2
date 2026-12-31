using System.IO;
using System.Threading.Channels;
using Nexus.App.Models;
using Nexus.App.Services.Tracking.Parsers;

namespace Nexus.App.Services.Tracking;

/// <summary>
/// Fortnite: new .replay files are archived by ReplayWatcherService. Each archived copy is parsed
/// in a separate worker process (copy + timeout + EventsOnly fallback). Tournament option: replays of a
/// tournament session are parsed only after that session ends.
/// </summary>
public sealed class FortniteAdapter : GameAdapterBase
{
    public override string GameId => GameCatalog.Fortnite;
    private readonly ReplayWatcherService _watcher;
    private readonly Channel<MatchRecord> _queue = Channel.CreateUnbounded<MatchRecord>();
    private readonly List<MatchRecord> _deferred = new();
    private CancellationTokenSource _cts = new();
    private string? _lastError;
    private string? _detail;

    public override string? LastError => _lastError;
    public override string? Detail => _detail;

    public FortniteAdapter(ReplayWatcherService watcher)
    {
        _watcher = watcher;
    }

    protected override void Initialize()
    {
        _watcher.ReplayArchived += OnArchived;
        _ = Task.Run(() => ProcessQueueAsync(_cts.Token));
        _ = Task.Run(() => DeferredLoopAsync(_cts.Token));
        _detail = "Watches the Fortnite Demos folder for new replays";
    }

    private FortniteTrackingConfig Cfg => Runtime.Configs.GetTyped<FortniteTrackingConfig>(GameId);
    private bool Enabled => Runtime.Configs.GetRecord(GameId).Enabled;

    private void OnArchived(MatchRecord match)
    {
        if (!Enabled) return;
        try
        {
            var cfg = Cfg;
            if (cfg.TournamentParseOnly && !string.IsNullOrWhiteSpace(match.TournamentId))
            {
                lock (_deferred) _deferred.Add(match);
                _detail = $"{match.Label} queued — will parse after the tournament session ends";
                Runtime.ReportActivity(GameId, false, _detail);
                return;
            }
            _queue.Writer.TryWrite(match);
        }
        catch { }
    }

    public override void OnGameStopped()
    {
        // Parse deferred replays whose session is no longer active (session ends when the game closes / user stops it).
        FlushDeferred(onlyEndedSessions: false);
    }

    private async Task DeferredLoopAsync(CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                FlushDeferred(onlyEndedSessions: true);
            }
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    private void FlushDeferred(bool onlyEndedSessions)
    {
        List<MatchRecord> due = new();
        lock (_deferred)
        {
            if (_deferred.Count == 0) return;
            for (int i = _deferred.Count - 1; i >= 0; i--)
            {
                var m = _deferred[i];
                bool shouldParse = !onlyEndedSessions;
                if (!shouldParse && !string.IsNullOrWhiteSpace(m.SessionId))
                {
                    var s = Runtime.Db.GetSessionById(m.SessionId!);
                    shouldParse = s == null || s.Status != "active";
                }
                if (shouldParse)
                {
                    due.Add(m);
                    _deferred.RemoveAt(i);
                }
            }
        }
        foreach (var m in due) _queue.Writer.TryWrite(m);
        if (due.Count > 0)
        {
            _detail = $"Parsing {due.Count} queued replay(s)…";
            Runtime.ReportActivity(GameId, false, _detail);
        }
    }

    private async Task ProcessQueueAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var match in _queue.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                try
                {
                    await ParseAndSaveAsync(match, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    _lastError = ex.Message;
                    Runtime.ReportActivity(GameId, false, $"Parse failed: {ex.Message}");
                }
            }
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    private async Task ParseAndSaveAsync(MatchRecord match, CancellationToken ct)
    {
        _detail = $"Parsing {match.Label}…";
        Runtime.ReportActivity(GameId, false, _detail);

        var tmpDir = Path.Combine(Path.GetTempPath(), "NexusReplayParse");
        Directory.CreateDirectory(tmpDir);
        var copy = Path.Combine(tmpDir, Guid.NewGuid().ToString("N") + ".replay");

        FortniteParseResult? result = null;
        string? failure = null;

        try
        {
            if (!File.Exists(match.ArchivedFilePath))
            {
                failure = "Archived replay file not found.";
            }
            else
            {
                CopyForWorker(match.ArchivedFilePath, copy, ct);
                var (normal, timedOut) = await ReplayWorkerRunner.RunAsync(copy, "normal", ReplayWorker.DefaultNormalTimeoutMs, ct).ConfigureAwait(false);
                if (normal != null && normal.Ok)
                {
                    result = normal;
                }
                else
                {
                    failure = timedOut ? "Parser timed out (normal mode)." : normal?.Error ?? "Parser returned no result.";
                    // EventsOnly fallback on a fresh copy
                    try
                    {
                        if (File.Exists(copy)) File.Delete(copy);
                        CopyForWorker(match.ArchivedFilePath, copy, ct);
                        var (events, eventsTimedOut) = await ReplayWorkerRunner.RunAsync(copy, "events", ReplayWorker.DefaultEventsTimeoutMs, ct).ConfigureAwait(false);
                        if (events != null && events.Ok) result = events;
                        else failure += eventsTimedOut ? " EventsOnly fallback timed out." : $" EventsOnly fallback: {events?.Error ?? "no result"}";
                    }
                    catch (Exception ex)
                    {
                        failure += $" EventsOnly fallback failed: {ex.Message}";
                    }
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            failure = ex.Message;
        }
        finally
        {
            try { if (File.Exists(copy)) File.Delete(copy); } catch { }
        }

        DateTime started;
        if (!DateTime.TryParse(match.RecordedAtUtc, null, System.Globalization.DateTimeStyles.RoundtripKind, out started))
            started = DateTime.UtcNow;

        var taken = result?.DurationSeconds ?? match.DurationSeconds;
        var tracked = new TrackedMatch
        {
            Game = GameCatalog.Fortnite,
            ExternalId = match.FileHash,
            SessionId = match.SessionId,
            Mode = match.Mode,
            Label = match.Label,
            Kills = result?.Ok == true ? result.Kills : null,
            Deaths = result?.Ok == true ? result.Deaths : null,
            Assists = result?.Ok == true ? result.Assists : null,
            Damage = result?.Ok == true ? result.Damage : null,
            Placement = result?.Ok == true ? result.Placement : null,
            Extra = result?.Ok == true ? BuildExtra(result) : new Dictionary<string, double>(),
            Win = result?.Ok == true ? (result.Won ?? (result.Placement == 1 ? true : null)) : null,
            DurationSeconds = taken,
            StartedAtUtc = started.ToUniversalTime().ToString("O"),
            EndedAtUtc = taken.HasValue ? started.ToUniversalTime().AddSeconds(taken.Value).ToString("O") : null,
            Source = "auto",
            Notes = result?.Ok == true ? string.Empty : $"Replay parse failed: {failure ?? "unknown error"}"
        };

        _lastError = null;
        var saved = Runtime.SaveMatch(tracked);
        _detail = saved
            ? (result?.Ok == true ? $"{match.Label} saved" : $"{match.Label} saved without stats (parse failed)")
            : $"{match.Label} was already recorded";
        Runtime.ReportActivity(GameId, false, _detail);
    }

    private static Dictionary<string, double> BuildExtra(FortniteParseResult result)
    {
        var extra = new Dictionary<string, double>();
        if (result.Accuracy.HasValue) extra["accuracy"] = result.Accuracy.Value;
        if (result.TotalPlayers.HasValue) extra["players"] = result.TotalPlayers.Value;
        return extra;
    }

    private static void CopyForWorker(string source, string dest, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var src = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var dst = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None);
        src.CopyTo(dst);
    }

    public override async Task<TestResult> TestAsync(TrackingConfigRecord cfg, string secret)
    {
        var status = _watcher.GetStatus();
        if (!status.SourceFolderExists)
            return new TestResult { Ok = false, Message = "Fortnite Demos folder not found.", Detail = status.SourceFolder };

        var copy = Path.Combine(Path.GetTempPath(), "NexusReplayParse", Guid.NewGuid().ToString("N") + ".replay");
        try
        {
            // Worker self-test: the same process re-launched in worker mode must answer with a version.
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = Environment.ProcessPath!,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add(ReplayWorker.Flag);
            psi.ArgumentList.Add("--version");
            using var proc = System.Diagnostics.Process.Start(psi);
            if (proc == null) return new TestResult { Ok = false, Message = "Could not start the replay parser process." };
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            using var cts = new CancellationTokenSource(20_000);
            try
            {
                await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return new TestResult { Ok = false, Message = "Replay parser self-test timed out." };
            }
            var stdout = await stdoutTask.ConfigureAwait(false);
            var parsed = FortniteResultParser.Parse(stdout);
            if (parsed == null || !parsed.Ok)
                return new TestResult { Ok = false, Message = "Replay parser self-test failed." };
            return new TestResult
            {
                Ok = true,
                Message = "Demos folder found and replay parser is ready.",
                Detail = $"{status.SourceReplayCount} replay file(s) in {status.SourceFolder}"
            };
        }
        catch (Exception ex)
        {
            return new TestResult { Ok = false, Message = $"Replay parser self-test failed: {ex.Message}" };
        }
    }

    public override void Dispose()
    {
        _watcher.ReplayArchived -= OnArchived;
        try { _cts.Cancel(); } catch { }
        try { _cts.Dispose(); } catch { }
    }
}
