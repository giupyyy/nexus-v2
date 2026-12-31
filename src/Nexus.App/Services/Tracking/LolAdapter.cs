using System.Net.Http;
using System.Net.Security;
using Nexus.App.Models;
using Nexus.App.Services.Tracking.Parsers;

namespace Nexus.App.Services.Tracking;

/// <summary>
/// League of Legends: official Live Client Data API (https://127.0.0.1:2999, self-signed certificate,
/// available only during a match). Polls every 8 seconds while League of Legends runs.
/// Damage dealt is not provided by the API (shown as N/A).
/// </summary>
public sealed class LolAdapter : GameAdapterBase
{
    public override string GameId => GameCatalog.Lol;
    private const string LiveUrl = "https://127.0.0.1:2999/liveclientdata/allgamedata";

    private HttpClient? _http;
    private Timer? _timer;
    private int _busy;
    private volatile bool _running;
    private volatile string? _detail;
    private volatile string? _lastError;
    private LolState? _state;
    private readonly object _gate = new();

    public override string Detail => _detail ?? "Uses the official Live Client Data API (127.0.0.1:2999)";
    public override string? LastError => _lastError;

    protected override void Initialize()
    {
        var handler = new SocketsHttpHandler
        {
            // The Live Client Data API uses a self-signed certificate on the local loopback only.
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (sender, cert, chain, errors) =>
                {
                    if (sender is SslStream ssl && ssl.TargetHostName is "127.0.0.1" or "localhost") return true;
                    return errors == SslPolicyErrors.None;
                }
            }
        };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(4) };
        _timer = new Timer(_ => _ = TickAsync(), null, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(8));
    }

    public override void OnGameStarted()
    {
        _running = true;
        _ = Task.Run(TickAsync);
    }

    public override void OnGameStopped()
    {
        _running = false;
        lock (_gate)
        {
            if (_state != null)
            {
                FinalizeState(_state);
                _state = null;
            }
        }
        Runtime.ReportActivity(GameId, false, "League of Legends closed");
    }

    private sealed class LolState
    {
        public string FirstKey = string.Empty;
        public DateTime FirstUtc;
        public DateTime LastOkUtc;
        public LolPayload Last = new();
    }

    private async Task TickAsync()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            var rec = Runtime.Configs.GetRecord(GameId);
            if (!rec.Enabled)
            {
                lock (_gate) { _state = null; }
                return;
            }
            if (!_running)
            {
                // Game process is gone but a match state may still be open (rare): finalize it.
                lock (_gate)
                {
                    if (_state != null)
                    {
                        FinalizeState(_state);
                        _state = null;
                    }
                }
                return;
            }
            if (_http == null) return;

            string body;
            try
            {
                body = await _http.GetStringAsync(LiveUrl).ConfigureAwait(false);
            }
            catch
            {
                // Endpoint is down while the client loads or after the match ends.
                lock (_gate)
                {
                    if (_state != null && (DateTime.UtcNow - _state.LastOkUtc).TotalSeconds > 30)
                    {
                        FinalizeState(_state);
                        _state = null;
                    }
                }
                _detail = "Waiting for a match to load (API opens in-game)";
                return;
            }

            var payload = LolLiveParser.Parse(body);
            if (payload == null) return;

            lock (_gate)
            {
                if (_state == null)
                {
                    var now = DateTime.UtcNow;
                    var started = now.AddSeconds(-Math.Max(0, payload.GameTime));
                    _state = new LolState
                    {
                        FirstKey = $"lol-{started:yyyyMMddHHmmss}-{Sanitize(payload.Champion)}",
                        FirstUtc = started,
                        Last = payload
                    };
                }
                _state.Last = payload;
                _state.LastOkUtc = DateTime.UtcNow;
                _lastError = null;
                _detail = $"In game as {payload.Champion} · {payload.Kills ?? 0}/{payload.Deaths ?? 0}/{payload.Assists ?? 0}";
                Runtime.ReportActivity(GameId, true, _detail);
            }
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    private void FinalizeState(LolState s)
    {
        var p = s.Last;
        var duration = (int)Math.Round(p.GameTime);
        if (duration < 120 && !p.GameEnded) return; // dodge / remake / menu only: not a match

        var started = s.FirstUtc;
        if (started == default) started = DateTime.UtcNow.AddSeconds(-Math.Max(0, duration));

        Runtime.SaveMatch(new TrackedMatch
        {
            Game = GameCatalog.Lol,
            ExternalId = s.FirstKey,
            Mode = p.GameMode,
            Map = p.MapName,
            Agent = p.Champion,
            Kills = p.Kills,
            Deaths = p.Deaths,
            Assists = p.Assists,
            Damage = null, // not provided by the Live Client Data API
            Win = p.Win,
            Score = null,
            Extra = BuildExtra(p),
            DurationSeconds = duration > 0 ? duration : null,
            StartedAtUtc = started.ToUniversalTime().ToString("O"),
            EndedAtUtc = DateTime.UtcNow.ToString("O"),
            Source = "auto",
            Label = p.Champion
        });
        Runtime.ReportActivity(GameId, false, $"{p.Champion} game saved");
    }

    private static Dictionary<string, double> BuildExtra(LolPayload p)
    {
        var extra = new Dictionary<string, double>();
        if (p.CreepScore.HasValue) extra["cs"] = p.CreepScore.Value;
        if (p.WardScore.HasValue) extra["wards"] = p.WardScore.Value;
        if (p.Level.HasValue) extra["level"] = p.Level.Value;
        return extra;
    }

    private static string Sanitize(string name)
    {
        var chars = (name ?? string.Empty).Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray();
        var s = new string(chars).Trim('_');
        return string.IsNullOrEmpty(s) ? "champion" : s;
    }

    public override async Task<TestResult> TestAsync(TrackingConfigRecord cfg, string secret)
    {
        if (_http == null) return new TestResult { Ok = false, Message = "The local API client is not initialized." };
        try
        {
            var body = await _http.GetStringAsync(LiveUrl).ConfigureAwait(false);
            var payload = LolLiveParser.Parse(body);
            if (payload == null)
                return new TestResult { Ok = true, Message = "The Live Client Data API answered, but no player data was found yet.", Detail = "Try again a few seconds after the match loads." };
            return new TestResult
            {
                Ok = true,
                Message = $"Connected: in game as {payload.Champion} ({payload.Kills ?? 0}/{payload.Deaths ?? 0}/{payload.Assists ?? 0}).",
                Detail = $"Mode {payload.GameMode}, {Math.Round(payload.GameTime)}s elapsed."
            };
        }
        catch
        {
            return new TestResult
            {
                Ok = true,
                Message = "Ready. No setup is needed for League of Legends.",
                Detail = "The API opens only during a match. Start a match and press Test again to see live data."
            };
        }
    }

    public override void Dispose()
    {
        _timer?.Dispose();
        _timer = null;
        _http?.Dispose();
        _http = null;
    }
}
