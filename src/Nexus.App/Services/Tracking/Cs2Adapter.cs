using System.IO;
using System.Net;
using System.Net.Sockets;
using Nexus.App.Models;
using Nexus.App.Services.Tracking.Parsers;

namespace Nexus.App.Services.Tracking;

/// <summary>
/// CS2: official Game State Integration. CS2 posts JSON to a local listener (127.0.0.1).
/// One tracked match = one played map (competitive, casual, wingman…). No damage values exist in GSI.
/// </summary>
public sealed class Cs2Adapter : GameAdapterBase
{
    public override string GameId => GameCatalog.Cs2;
    private readonly object _gate = new();
    private LocalHttpReceiver? _receiver;
    private Cs2State? _state;

    public override bool IsListening => _receiver?.IsRunning == true;
    public override string? Detail => _receiver == null
        ? "Not listening"
        : _receiver.IsRunning ? $"Listening on 127.0.0.1:{GameCatalog.Cs2GsiPort}" : $"Listener error: {_receiver.LastError}";

    private Cs2TrackingConfig Cfg => Runtime.Configs.GetTyped<Cs2TrackingConfig>(GameId);

    public override void OnConfigChanged()
    {
        var rec = Runtime.Configs.GetRecord(GameId);
        var cfg = Cfg;
        bool shouldListen = rec.Enabled && !string.IsNullOrWhiteSpace(cfg.ConfigPath) && !string.IsNullOrWhiteSpace(cfg.AuthToken);
        if (shouldListen && _receiver == null)
        {
            _receiver = new LocalHttpReceiver(GameCatalog.Cs2GsiPort);
            _receiver.PayloadReceived += OnPayload;
            _receiver.Start();
        }
        else if (!shouldListen && _receiver != null)
        {
            _receiver.PayloadReceived -= OnPayload;
            _receiver.Dispose();
            _receiver = null;
            lock (_gate) _state = null;
        }
    }

    private sealed class Cs2State
    {
        public string Map = string.Empty;
        public string Mode = string.Empty;
        public string Team = string.Empty;
        public string PlayerName = string.Empty;
        public string FirstKey = string.Empty;
        public DateTime FirstUtc;
        public DateTime LastUtc;
        public bool PlayerSeen;
        public int Kills, Deaths, Assists, Score;
        public int? Mvps;
        public int? Ct, T;
    }

    private static void ApplyPlayer(Cs2State s, Cs2Payload p)
    {
        s.PlayerSeen = true;
        if (!string.IsNullOrWhiteSpace(p.PlayerTeam)) s.Team = p.PlayerTeam;
        if (!string.IsNullOrWhiteSpace(p.PlayerName)) s.PlayerName = p.PlayerName;
        if (p.Kills.HasValue) s.Kills = p.Kills.Value;
        if (p.Deaths.HasValue) s.Deaths = p.Deaths.Value;
        if (p.Assists.HasValue) s.Assists = p.Assists.Value;
        if (p.Score.HasValue) s.Score = p.Score.Value;
        if (p.Mvps.HasValue) s.Mvps = p.Mvps.Value;
    }

    private static Dictionary<string, double> BuildExtra(Cs2State s)
    {
        var extra = new Dictionary<string, double>();
        if (s.PlayerSeen && s.Mvps.HasValue) extra["mvps"] = s.Mvps.Value;
        if (s.Ct.HasValue && s.T.HasValue && s.Ct.Value + s.T.Value > 0)
            extra["rounds"] = s.Ct.Value + s.T.Value;
        return extra;
    }

    private void OnPayload(string json)
    {
        try
        {
            var cfg = Cfg;
            if (string.IsNullOrWhiteSpace(cfg.AuthToken)) return;
            var p = Cs2GsiParser.Parse(json);
            if (p == null) return;
            if (!string.Equals(p.AuthToken, cfg.AuthToken, StringComparison.Ordinal)) return;
            if (!p.HasMap) return;

            lock (_gate)
            {
                var phase = (p.Phase ?? string.Empty).Trim().ToLowerInvariant();
                var mapName = p.MapName ?? string.Empty;

                if (phase == "warmup")
                {
                    if (_state != null) { FinalizeState(_state, "stopped"); _state = null; }
                    return;
                }

                if (phase == "gameover")
                {
                    if (_state != null)
                    {
                        if (p.HasPlayer) ApplyPlayer(_state, p);
                        if (p.CtScore.HasValue) _state.Ct = p.CtScore;
                        if (p.TScore.HasValue) _state.T = p.TScore;
                        _state.LastUtc = DateTime.UtcNow;
                        FinalizeState(_state, "gameover");
                        _state = null;
                    }
                    return;
                }

                if (phase is "live" or "freezetime" or "intermission" or "timeout_ct" or "timeout_t" or "paused")
                {
                    if (_state != null && !string.IsNullOrEmpty(mapName) && !string.Equals(_state.Map, mapName, StringComparison.OrdinalIgnoreCase))
                    {
                        FinalizeState(_state, "stopped");
                        _state = null;
                    }
                    if (_state == null)
                    {
                        var now = DateTime.UtcNow;
                        _state = new Cs2State
                        {
                            Map = mapName,
                            Mode = p.MapMode ?? string.Empty,
                            FirstKey = $"cs2-{now:yyyyMMddHHmmss}-{Sanitize(mapName)}",
                            FirstUtc = now,
                            LastUtc = now
                        };
                    }
                    if (string.IsNullOrEmpty(_state.Mode) && !string.IsNullOrEmpty(p.MapMode)) _state.Mode = p.MapMode;
                    if (p.HasPlayer) ApplyPlayer(_state, p);
                    if (p.CtScore.HasValue) _state.Ct = p.CtScore;
                    if (p.TScore.HasValue) _state.T = p.TScore;
                    _state.LastUtc = DateTime.UtcNow;
                    Runtime.ReportActivity(GameId, true, $"Match in progress on {_state.Map} · {_state.Ct ?? 0}–{_state.T ?? 0}");
                }
            }
        }
        catch { }
    }

    private void FinalizeState(Cs2State s, string reason)
    {
        var duration = (int)Math.Round((s.LastUtc - s.FirstUtc).TotalSeconds);
        if (duration < 60) return; // warmup-only or instant exit

        bool? win = null;
        if (reason == "gameover" && s.Ct.HasValue && s.T.HasValue && s.Ct.Value != s.T.Value)
        {
            if (string.Equals(s.Team, "CT", StringComparison.OrdinalIgnoreCase)) win = s.Ct.Value > s.T.Value;
            else if (string.Equals(s.Team, "T", StringComparison.OrdinalIgnoreCase)) win = s.T.Value > s.Ct.Value;
        }

        Runtime.SaveMatch(new TrackedMatch
        {
            Game = GameCatalog.Cs2,
            ExternalId = s.FirstKey,
            Mode = s.Mode,
            Map = s.Map,
            Agent = string.Empty,
            Kills = s.PlayerSeen ? s.Kills : null,
            Deaths = s.PlayerSeen ? s.Deaths : null,
            Assists = s.PlayerSeen ? s.Assists : null,
            Damage = null, // CS2 GSI does not provide damage
            Win = win,
            Score = s.PlayerSeen ? s.Score : null,
            Extra = BuildExtra(s),
            DurationSeconds = duration,
            StartedAtUtc = s.FirstUtc.ToUniversalTime().ToString("O"),
            EndedAtUtc = s.LastUtc.ToUniversalTime().ToString("O"),
            Source = "auto",
            Label = s.Map
        });
        Runtime.ReportActivity(GameId, false, $"{s.Map} saved");
    }

    public override void OnGameStopped()
    {
        lock (_gate)
        {
            if (_state != null)
            {
                FinalizeState(_state, "stopped");
                _state = null;
            }
        }
    }

    private static string Sanitize(string name)
    {
        var chars = name.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray();
        var s = new string(chars).Trim('_');
        return string.IsNullOrEmpty(s) ? "map" : s;
    }

    public override Task<TestResult> TestAsync(TrackingConfigRecord cfg, string secret)
    {
        Cs2TrackingConfig typed;
        try { typed = System.Text.Json.JsonSerializer.Deserialize<Cs2TrackingConfig>(string.IsNullOrWhiteSpace(cfg.ConfigJson) ? "{}" : cfg.ConfigJson, GameConfigService.JsonOpts) ?? new(); }
        catch { typed = new(); }

        var raw = typed.ConfigPath;
        var cfgFile = string.IsNullOrWhiteSpace(raw) ? GameConfigService.DetectCs2CfgFile() : GameConfigService.ResolveCs2CfgFile(raw);
        if (string.IsNullOrWhiteSpace(cfgFile) || !File.Exists(cfgFile))
            return Task.FromResult(new TestResult { Ok = false, Message = "The CS2 config file is not written yet. Use \"Write config file\" below.", Detail = cfgFile });

        try
        {
            var content = File.ReadAllText(cfgFile);
            if (string.IsNullOrWhiteSpace(typed.AuthToken) || !content.Contains(typed.AuthToken, StringComparison.Ordinal))
                return Task.FromResult(new TestResult { Ok = false, Message = "The config file was written with an old token. Write the config file again.", Detail = cfgFile });
        }
        catch (Exception ex)
        {
            return Task.FromResult(new TestResult { Ok = false, Message = $"Cannot read the config file: {ex.Message}", Detail = cfgFile });
        }

        bool listening = _receiver?.IsRunning == true || IsPortFree(GameCatalog.Cs2GsiPort);
        if (!listening)
            return Task.FromResult(new TestResult { Ok = false, Message = $"Port {GameCatalog.Cs2GsiPort} is used by another program. Close it and try again.", Detail = cfgFile });

        return Task.FromResult(new TestResult
        {
            Ok = true,
            Message = $"Config file installed. NEXUS is listening on 127.0.0.1:{GameCatalog.Cs2GsiPort}.",
            Detail = $"{cfgFile} — start CS2 and play a match. The match is saved when the map ends."
        });
    }

    private static bool IsPortFree(int port)
    {
        try
        {
            var l = new TcpListener(IPAddress.Loopback, port);
            l.Start();
            l.Stop();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public override void Dispose()
    {
        if (_receiver != null)
        {
            _receiver.PayloadReceived -= OnPayload;
            _receiver.Dispose();
            _receiver = null;
        }
    }
}

/// <summary>
/// Dota 2: official Game State Integration. Dota posts JSON to a local listener (127.0.0.1).
/// One tracked match = one game (from GAME_IN_PROGRESS to POST_GAME or game exit).
/// </summary>
public sealed class Dota2Adapter : GameAdapterBase
{
    public override string GameId => GameCatalog.Dota2;
    private readonly object _gate = new();
    private LocalHttpReceiver? _receiver;
    private DotaState? _state;

    public override bool IsListening => _receiver?.IsRunning == true;
    public override string? Detail => _receiver == null
        ? "Not listening"
        : _receiver.IsRunning ? $"Listening on 127.0.0.1:{GameCatalog.Dota2GsiPort}" : $"Listener error: {_receiver.LastError}";

    private Dota2TrackingConfig Cfg => Runtime.Configs.GetTyped<Dota2TrackingConfig>(GameId);

    public override void OnConfigChanged()
    {
        var rec = Runtime.Configs.GetRecord(GameId);
        var cfg = Cfg;
        bool shouldListen = rec.Enabled && !string.IsNullOrWhiteSpace(cfg.ConfigPath) && !string.IsNullOrWhiteSpace(cfg.AuthToken);
        if (shouldListen && _receiver == null)
        {
            _receiver = new LocalHttpReceiver(GameCatalog.Dota2GsiPort);
            _receiver.PayloadReceived += OnPayload;
            _receiver.Start();
        }
        else if (!shouldListen && _receiver != null)
        {
            _receiver.PayloadReceived -= OnPayload;
            _receiver.Dispose();
            _receiver = null;
            lock (_gate) _state = null;
        }
    }

    private sealed class DotaState
    {
        public string FirstKey = string.Empty;
        public string MatchId = string.Empty;
        public string TeamName = string.Empty;
        public string HeroName = string.Empty;
        public string WinTeam = string.Empty;
        public DateTime FirstUtc;
        public DateTime LastUtc;
        public bool PlayerSeen;
        public int? Kills, Deaths, Assists, LastHits, Denies, Gpm, Xpm, HeroDamage, NetWorth, HeroLevel;
        public int MaxSeconds;
    }

    private void OnPayload(string json)
    {
        try
        {
            var cfg = Cfg;
            if (string.IsNullOrWhiteSpace(cfg.AuthToken)) return;
            var p = Dota2GsiParser.Parse(json);
            if (p == null) return;
            if (!string.Equals(p.AuthToken, cfg.AuthToken, StringComparison.Ordinal)) return;
            if (p.AppId.HasValue && p.AppId.Value != 570) return;

            lock (_gate)
            {
                var state = (p.GameState ?? string.Empty).Trim().ToUpperInvariant();
                var validMatchId = !string.IsNullOrWhiteSpace(p.MatchId) && p.MatchId != "0";

                if (state == "DOTA_GAMERULES_STATE_GAME_IN_PROGRESS")
                {
                    if (_state != null && validMatchId && !string.IsNullOrEmpty(_state.MatchId) && _state.MatchId != p.MatchId)
                    {
                        FinalizeState(_state);
                        _state = null;
                    }
                    if (_state == null)
                    {
                        var now = DateTime.UtcNow;
                        _state = new DotaState
                        {
                            FirstKey = validMatchId ? $"dota2-{p.MatchId}" : $"dota2-{now:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..6]}",
                            MatchId = validMatchId ? p.MatchId : string.Empty,
                            FirstUtc = now,
                            LastUtc = now
                        };
                    }
                    Apply(_state, p);
                    Runtime.ReportActivity(GameId, true, $"Match in progress as {(_state.HeroName.Length > 0 ? _state.HeroName : "hero")} · {_state.Kills ?? 0}/{_state.Deaths ?? 0}/{_state.Assists ?? 0}");
                    return;
                }

                if (state == "DOTA_GAMERULES_STATE_POST_GAME")
                {
                    if (_state != null)
                    {
                        Apply(_state, p);
                        FinalizeState(_state);
                        _state = null;
                    }
                }
            }
        }
        catch { }
    }

    private static void Apply(DotaState s, DotaPayload p)
    {
        s.LastUtc = DateTime.UtcNow;
        if (p.HasPlayer)
        {
            s.PlayerSeen = true;
            if (!string.IsNullOrWhiteSpace(p.TeamName)) s.TeamName = p.TeamName;
            if (p.Kills.HasValue) s.Kills = p.Kills;
            if (p.Deaths.HasValue) s.Deaths = p.Deaths;
            if (p.Assists.HasValue) s.Assists = p.Assists;
            if (p.LastHits.HasValue) s.LastHits = p.LastHits;
            if (p.Denies.HasValue) s.Denies = p.Denies;
            if (p.Gpm.HasValue) s.Gpm = p.Gpm;
            if (p.Xpm.HasValue) s.Xpm = p.Xpm;
            if (p.HeroDamage.HasValue) s.HeroDamage = p.HeroDamage;
            if (p.NetWorth.HasValue) s.NetWorth = p.NetWorth;
        }
        if (p.HeroLevel.HasValue) s.HeroLevel = p.HeroLevel;
        if (!string.IsNullOrWhiteSpace(p.HeroName)) s.HeroName = Dota2GsiParser.HeroDisplayName(p.HeroName);
        if (!string.IsNullOrWhiteSpace(p.WinTeam)) s.WinTeam = p.WinTeam;
        var seconds = p.ClockTime.HasValue && p.ClockTime.Value > 0 ? p.ClockTime.Value : (p.GameTime ?? 0);
        if (seconds > s.MaxSeconds) s.MaxSeconds = seconds;
    }

    private void FinalizeState(DotaState s)
    {
        if (s.MaxSeconds < 90) return; // not a real game (abandoned in picking / instant exit)

        bool? win = null;
        var wt = (s.WinTeam ?? string.Empty).Trim().ToLowerInvariant();
        var team = (s.TeamName ?? string.Empty).Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(team) && (wt == "radiant" || wt == "dire"))
            win = wt == team;

        var extra = new Dictionary<string, double>();
        void AddExtra(string key, int? value)
        {
            if (value.HasValue) extra[key] = value.Value;
        }
        AddExtra("lastHits", s.LastHits);
        AddExtra("denies", s.Denies);
        AddExtra("gpm", s.Gpm);
        AddExtra("xpm", s.Xpm);
        AddExtra("netWorth", s.NetWorth);
        AddExtra("heroLevel", s.HeroLevel);

        Runtime.SaveMatch(new TrackedMatch
        {
            Game = GameCatalog.Dota2,
            ExternalId = s.FirstKey,
            Mode = string.Empty,
            Map = string.Empty,
            Agent = s.HeroName,
            Kills = s.PlayerSeen ? s.Kills : null,
            Deaths = s.PlayerSeen ? s.Deaths : null,
            Assists = s.PlayerSeen ? s.Assists : null,
            Damage = s.PlayerSeen ? s.HeroDamage : null,
            Win = win,
            Score = null,
            Extra = extra,
            DurationSeconds = s.MaxSeconds,
            StartedAtUtc = s.FirstUtc.ToUniversalTime().ToString("O"),
            EndedAtUtc = s.LastUtc.ToUniversalTime().ToString("O"),
            Source = "auto",
            Label = s.HeroName
        });
        Runtime.ReportActivity(GameId, false, $"{s.HeroName} game saved");
    }

    public override void OnGameStopped()
    {
        lock (_gate)
        {
            if (_state != null)
            {
                FinalizeState(_state);
                _state = null;
            }
        }
    }

    public override Task<TestResult> TestAsync(TrackingConfigRecord cfg, string secret)
    {
        Dota2TrackingConfig typed;
        try { typed = System.Text.Json.JsonSerializer.Deserialize<Dota2TrackingConfig>(string.IsNullOrWhiteSpace(cfg.ConfigJson) ? "{}" : cfg.ConfigJson, GameConfigService.JsonOpts) ?? new(); }
        catch { typed = new(); }

        var raw = typed.ConfigPath;
        var cfgFile = string.IsNullOrWhiteSpace(raw) ? GameConfigService.DetectDota2CfgFile() : GameConfigService.ResolveDota2CfgFile(raw);
        if (string.IsNullOrWhiteSpace(cfgFile) || !File.Exists(cfgFile))
            return Task.FromResult(new TestResult { Ok = false, Message = "The Dota 2 config file is not written yet. Use \"Write config file\" below.", Detail = cfgFile });

        try
        {
            var content = File.ReadAllText(cfgFile);
            if (string.IsNullOrWhiteSpace(typed.AuthToken) || !content.Contains(typed.AuthToken, StringComparison.Ordinal))
                return Task.FromResult(new TestResult { Ok = false, Message = "The config file was written with an old token. Write the config file again.", Detail = cfgFile });
        }
        catch (Exception ex)
        {
            return Task.FromResult(new TestResult { Ok = false, Message = $"Cannot read the config file: {ex.Message}", Detail = cfgFile });
        }

        if (_receiver?.IsRunning != true && !IsPortFree(GameCatalog.Dota2GsiPort))
            return Task.FromResult(new TestResult { Ok = false, Message = $"Port {GameCatalog.Dota2GsiPort} is used by another program. Close it and try again.", Detail = cfgFile });

        return Task.FromResult(new TestResult
        {
            Ok = true,
            Message = $"Config file installed. NEXUS is listening on 127.0.0.1:{GameCatalog.Dota2GsiPort}.",
            Detail = $"{cfgFile} — start Dota 2 and play a game. The game is saved when it ends."
        });
    }

    private static bool IsPortFree(int port)
    {
        try
        {
            var l = new TcpListener(IPAddress.Loopback, port);
            l.Start();
            l.Stop();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public override void Dispose()
    {
        if (_receiver != null)
        {
            _receiver.PayloadReceived -= OnPayload;
            _receiver.Dispose();
            _receiver = null;
        }
    }
}
