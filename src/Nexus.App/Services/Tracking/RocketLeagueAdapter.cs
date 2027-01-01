using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Nexus.App.Models;
using Nexus.App.Services.Tracking.Parsers;

namespace Nexus.App.Services.Tracking;

/// <summary>
/// Rocket League: official Stats API (released April 2026). The game opens a local raw TCP socket
/// (127.0.0.1:49123 by default) that streams JSON events while a match runs. NEXUS only connects
/// while the Rocket League process is detected and the config file is installed. No memory reading,
/// no injection, no screen capture. The API provides no match-history endpoint.
/// </summary>
public sealed class RocketLeagueAdapter : GameAdapterBase
{
    public override string GameId => GameCatalog.RocketLeague;
    private const int Port = GameCatalog.RlStatsPort;

    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private bool _active;
    private volatile bool _connected;
    private volatile string? _detail = "Waiting for Rocket League to start";
    private volatile string? _lastError;
    private volatile string _playerName = string.Empty;
    private RlState? _state;

    public override bool IsListening => _connected;
    public override string? Detail => _detail;
    public override string? LastError => _lastError;

    public override void OnConfigChanged()
    {
        var rec = Runtime.Configs.GetRecord(GameId);
        var cfg = Runtime.Configs.GetTyped<RocketLeagueTrackingConfig>(GameId);
        _playerName = (cfg.PlayerName ?? string.Empty).Trim();
        bool configured = !string.IsNullOrWhiteSpace(_playerName) && GameConfigService.RlIniConfigured(cfg.ConfigPath);
        bool shouldRun = rec.Enabled && configured && _active;
        if (shouldRun && _loop == null) StartLoop();
        else if (!shouldRun && _loop != null) StopLoop();
        if (_loop == null && !_connected)
            _detail = rec.Enabled && configured ? "Waiting for Rocket League to start" : _detail;
    }

    public override void OnGameStarted()
    {
        _active = true;
        var rec = Runtime.Configs.GetRecord(GameId);
        var cfg = Runtime.Configs.GetTyped<RocketLeagueTrackingConfig>(GameId);
        _playerName = (cfg.PlayerName ?? string.Empty).Trim();
        if (rec.Enabled && !string.IsNullOrWhiteSpace(_playerName) && GameConfigService.RlIniConfigured(cfg.ConfigPath))
            StartLoop();
    }

    public override void OnGameStopped()
    {
        _active = false;
        StopLoop();
        lock (_gate) _state = null;
        _detail = "Waiting for Rocket League to start";
        Runtime.ReportActivity(GameId, false, _detail);
    }

    private void StartLoop()
    {
        if (_loop != null) return;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _loop = Task.Run(() => LoopAsync(ct), ct);
    }

    private void StopLoop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _cts?.Dispose(); } catch { }
        _cts = null;
        _loop = null;
        _connected = false;
        lock (_gate) _state = null;
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using (var client = new TcpClient())
                {
                    using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        connectCts.CancelAfter(TimeSpan.FromSeconds(2));
                        await client.ConnectAsync(IPAddress.Loopback, Port, connectCts.Token).ConfigureAwait(false);
                    }

                    _connected = true;
                    _lastError = null;
                    _detail = $"Connected to Rocket League (127.0.0.1:{Port})";
                    Runtime.ReportActivity(GameId, false, "Connected — waiting for a match");

                    var buffer = new StringBuilder();
                    var chunk = new byte[16384];
                    using var stream = client.GetStream();
                    while (!ct.IsCancellationRequested)
                    {
                        int read = await stream.ReadAsync(chunk.AsMemory(0, chunk.Length), ct).ConfigureAwait(false);
                        if (read <= 0) break;
                        buffer.Append(Encoding.UTF8.GetString(chunk, 0, read));
                        foreach (var raw in RlStatsParser.DrainObjects(buffer))
                        {
                            var ev = RlStatsParser.ParseEvent(raw);
                            if (ev != null) HandleEvent(ev);
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                // Game not started yet or closed: retry quietly.
            }
            finally
            {
                bool wasConnected = _connected;
                _connected = false;
                if (!ct.IsCancellationRequested)
                {
                    lock (_gate) _state = null;
                    if (wasConnected)
                    {
                        _detail = $"Waiting for Rocket League (127.0.0.1:{Port})";
                        Runtime.ReportActivity(GameId, false, _detail);
                    }
                    else
                    {
                        _detail = $"Waiting for Rocket League (127.0.0.1:{Port})";
                    }
                }
            }
            if (ct.IsCancellationRequested) break;
            try { await Task.Delay(2500, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private sealed class RlState
    {
        public string ExternalId = string.Empty;
        public string Arena = string.Empty;
        public int PlaylistId;
        public DateTime FirstUtc;
        public DateTime LastUtc;
        public int? TeamNum;
        public int? Goals, Assists, Shots, Saves, Score, Demos, Mvps;
        public bool SawPlayer;
        public bool Ended;
    }

    private void HandleEvent(RlEvent ev)
    {
        try
        {
            lock (_gate)
            {
                switch (ev.EventName)
                {
                    case "UpdateState":
                        OnUpdateState(ev.Data);
                        break;
                    case "MatchCreated":
                    case "MatchInitialized":
                        OnMatchStart(Str(ev.Data, "MatchGuid"));
                        break;
                    case "MatchEnded":
                        OnMatchEnded(Int(ev.Data, "WinnerTeamNum"));
                        break;
                    case "MatchDestroyed":
                        _state = null;
                        Runtime.ReportActivity(GameId, false, $"Connected to Rocket League (127.0.0.1:{Port})");
                        break;
                }
            }
        }
        catch { }
    }

    private void OnMatchStart(string guid)
    {
        if (!string.IsNullOrWhiteSpace(guid) && _state != null &&
            !string.Equals(_state.ExternalId, guid, StringComparison.OrdinalIgnoreCase))
        {
            _state = null;
        }
        if (_state == null)
        {
            var now = DateTime.UtcNow;
            _state = new RlState
            {
                ExternalId = string.IsNullOrWhiteSpace(guid) ? $"rl-{now:yyyyMMddHHmmss}" : guid,
                FirstUtc = now,
                LastUtc = now
            };
        }
    }

    private void OnUpdateState(JsonElement data)
    {
        var guid = Str(data, "MatchGuid");
        var now = DateTime.UtcNow;
        if (_state == null)
        {
            _state = new RlState
            {
                ExternalId = string.IsNullOrWhiteSpace(guid) ? $"rl-{now:yyyyMMddHHmmss}" : guid,
                FirstUtc = now,
                LastUtc = now
            };
        }
        else if (!string.IsNullOrWhiteSpace(guid) &&
                 !string.Equals(_state.ExternalId, guid, StringComparison.OrdinalIgnoreCase))
        {
            // A new match started without a MatchCreated event: drop the old incomplete one.
            _state = new RlState
            {
                ExternalId = guid,
                FirstUtc = now,
                LastUtc = now
            };
        }

        var s = _state;
        s.LastUtc = now;

        if (data.TryGetProperty("Game", out var game) && game.ValueKind == JsonValueKind.Object)
        {
            if (game.TryGetProperty("bReplay", out var replay) && replay.ValueKind == JsonValueKind.True) return;
            var arena = Str(game, "Arena");
            if (!string.IsNullOrWhiteSpace(arena)) s.Arena = arena;
            if (game.TryGetProperty("PlaylistId", out var pl) && pl.TryGetInt32(out var playlist)) s.PlaylistId = playlist;
        }

        if (!string.IsNullOrWhiteSpace(_playerName) && data.TryGetProperty("Players", out var players) && players.ValueKind == JsonValueKind.Array)
        {
            foreach (var p in players.EnumerateArray())
            {
                if (p.ValueKind != JsonValueKind.Object) continue;
                var name = Str(p, "Name");
                if (!string.Equals(name.Trim(), _playerName, StringComparison.OrdinalIgnoreCase)) continue;

                s.SawPlayer = true;
                if (p.TryGetProperty("TeamNum", out var team) && team.TryGetInt32(out var teamNum)) s.TeamNum = teamNum;
                if (p.TryGetProperty("Goals", out var goals) && goals.TryGetInt32(out var g)) s.Goals = g;
                if (p.TryGetProperty("Assists", out var assists) && assists.TryGetInt32(out var a)) s.Assists = a;
                if (p.TryGetProperty("Shots", out var shots) && shots.TryGetInt32(out var sh)) s.Shots = sh;
                if (p.TryGetProperty("Saves", out var saves) && saves.TryGetInt32(out var sv)) s.Saves = sv;
                if (p.TryGetProperty("Score", out var score) && score.TryGetInt32(out var sc)) s.Score = sc;
                if (p.TryGetProperty("Demos", out var demos) && demos.TryGetInt32(out var dm)) s.Demos = dm;
                if (p.TryGetProperty("MVPs", out var mvps) && mvps.TryGetInt32(out var mvp)) s.Mvps = mvp;
                break;
            }
        }

        if (s.SawPlayer)
        {
            var map = RlStatsParser.ArenaName(s.Arena);
            Runtime.ReportActivity(GameId, true, $"Match in progress · {(map.Length > 0 ? map : "Rocket League")} · {s.Goals ?? 0} goals");
        }
        else
        {
            Runtime.ReportActivity(GameId, false, "In a match — waiting for your player name (check Setup)");
        }
    }

    private void OnMatchEnded(int? winnerTeamNum)
    {
        var s = _state;
        if (s == null || s.Ended) return;
        s.LastUtc = DateTime.UtcNow;
        s.Ended = true;
        FinalizeState(s, winnerTeamNum);
        _state = null;
    }

    private static Dictionary<string, double> BuildExtra(RlState s)
    {
        var extra = new Dictionary<string, double>();
        if (!s.SawPlayer) return extra;
        if (s.Saves.HasValue) extra["saves"] = s.Saves.Value;
        if (s.Shots.HasValue) extra["shots"] = s.Shots.Value;
        if (s.Demos.HasValue) extra["demos"] = s.Demos.Value;
        if (s.Mvps.HasValue) extra["mvps"] = s.Mvps.Value;
        return extra;
    }

    private void FinalizeState(RlState s, int? winnerTeamNum)
    {
        var duration = (int)Math.Round((s.LastUtc - s.FirstUtc).TotalSeconds);
        if (duration < 60) return; // warmup-only or instant exit

        bool? win = null;
        if (s.TeamNum.HasValue && winnerTeamNum.HasValue) win = s.TeamNum.Value == winnerTeamNum.Value;

        var map = RlStatsParser.ArenaName(s.Arena);
        var notes = new List<string>();
        if (s.Saves.HasValue) notes.Add($"{s.Saves} saves");
        if (s.Shots.HasValue) notes.Add($"{s.Shots} shots");
        if (s.Demos.HasValue) notes.Add($"{s.Demos} demos");

        Runtime.SaveMatch(new TrackedMatch
        {
            Game = GameCatalog.RocketLeague,
            ExternalId = s.ExternalId,
            Mode = RlStatsParser.PlaylistName(s.PlaylistId),
            Map = map,
            Agent = string.Empty,
            Kills = s.SawPlayer ? s.Goals : null,       // Goals
            Deaths = null,                              // Rocket League has no deaths
            Assists = s.SawPlayer ? s.Assists : null,
            Damage = null,                              // Not provided by the Stats API
            Placement = null,
            Score = s.SawPlayer ? s.Score : null,
            Extra = BuildExtra(s),
            Win = win,
            DurationSeconds = duration,
            StartedAtUtc = s.FirstUtc.ToUniversalTime().ToString("O"),
            EndedAtUtc = s.LastUtc.ToUniversalTime().ToString("O"),
            Source = "auto",
            Label = map,
            Notes = string.Join(" · ", notes)
        });
        Runtime.ReportActivity(GameId, false, $"{(map.Length > 0 ? map : "Match")} saved");
    }

    public override Task<TestResult> TestAsync(TrackingConfigRecord cfg, string secret)
    {
        RocketLeagueTrackingConfig typed;
        try { typed = System.Text.Json.JsonSerializer.Deserialize<RocketLeagueTrackingConfig>(string.IsNullOrWhiteSpace(cfg.ConfigJson) ? "{}" : cfg.ConfigJson, GameConfigService.JsonOpts) ?? new(); }
        catch { typed = new(); }

        if (string.IsNullOrWhiteSpace(typed.PlayerName))
            return Task.FromResult(new TestResult { Ok = false, Message = "Enter your in-game Rocket League name first." });

        var raw = typed.ConfigPath;
        var iniFile = string.IsNullOrWhiteSpace(raw) ? GameConfigService.DetectRlIniFile() : GameConfigService.ResolveRlIniFile(raw);
        if (string.IsNullOrWhiteSpace(iniFile) || !File.Exists(iniFile))
            return Task.FromResult(new TestResult { Ok = false, Message = "The Rocket League config file is not written yet. Use \"Set up automatically\" or \"Write config file\".", Detail = iniFile });

        if (!GameConfigService.RlIniConfigured(iniFile))
            return Task.FromResult(new TestResult { Ok = false, Message = "The config file does not enable the Stats API on port 49123. Write the config file again (close Rocket League first).", Detail = iniFile });

        return Task.FromResult(new TestResult
        {
            Ok = true,
            Message = $"Config installed. NEXUS connects to 127.0.0.1:{Port} while Rocket League runs.",
            Detail = $"{iniFile} — restart Rocket League if it was open. A match is saved when it ends."
        });
    }

    private static string Str(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString() ?? string.Empty
            : string.Empty;

    private static int? Int(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var el)) return null;
        return el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var v) ? v : null;
    }

    public override void Dispose()
    {
        _active = false;
        StopLoop();
    }
}
