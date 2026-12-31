using System.IO;
using System.Text.Json;
using Nexus.App.Models;

namespace Nexus.App.Services.Tracking;

/// <summary>
/// Core of automatic tracking: detects an enabled game, starts a session, lets its adapter record
/// every match, and ends the session when the game closes. Polls processes every 4 seconds (low CPU).
/// </summary>
public sealed class AutoTrackingService : IDisposable
{
    private readonly DatabaseService _db;
    private readonly SettingsService _settings;
    private readonly ReplayWatcherService _watcher;
    private readonly TrackingRepository _store;
    private readonly GameConfigService _configs;
    private readonly Dictionary<string, GameAdapterBase> _adapters = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _recording = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string?> _activity = new(StringComparer.OrdinalIgnoreCase);

    private Timer? _detectTimer;
    private bool _disposed;
    private string? _activeGame;
    private DateTime _activeSinceUtc;
    private string? _activeSessionId;
    private volatile TrackingOverview _overview = new();
    private int _detecting;

    public TrackingRepository Store => _store;
    public GameConfigService Configs => _configs;
    public TrackingOverview CurrentOverview => _overview;

    /// <summary>Raised when a new match is saved (tray notification, UI toast).</summary>
    public event Action<TrackedMatch>? MatchSaved;
    public event Action<TrackingOverview>? StatusChanged;

    public AutoTrackingService(DatabaseService db, SettingsService settings, ReplayWatcherService watcher)
    {
        _db = db;
        _settings = settings;
        _watcher = watcher;
        _store = new TrackingRepository(db);
        _configs = new GameConfigService(_store);

        var runtime = new TrackingRuntime(_store, _configs, db, CurrentSessionId, OnActivity);
        runtime.MatchSaved += m =>
        {
            MatchSaved?.Invoke(m);
            RefreshOverview();
        };

        _adapters[GameCatalog.Fortnite] = new FortniteAdapter(watcher);
        _adapters[GameCatalog.Valorant] = new ValorantAdapter();
        _adapters[GameCatalog.Cs2] = new Cs2Adapter();
        _adapters[GameCatalog.Lol] = new LolAdapter();
        _adapters[GameCatalog.Dota2] = new Dota2Adapter();
        _adapters[GameCatalog.Pubg] = new PubgAdapter();
        _adapters[GameCatalog.RocketLeague] = new RocketLeagueAdapter();

        foreach (var kv in _adapters) kv.Value.Attach(runtime);
    }

    public void Start()
    {
        foreach (var a in _adapters.Values)
        {
            try { a.OnConfigChanged(); } catch { }
        }
        RefreshOverview();
        _detectTimer = new Timer(_ => Detect(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4));
    }

    public GameAdapterBase? GetAdapter(string game) =>
        _adapters.TryGetValue(game, out var a) ? a : null;

    public void OnConfigSaved(string game)
    {
        if (_adapters.TryGetValue(game, out var a))
        {
            try { a.OnConfigChanged(); } catch { }
        }
        RefreshOverview();
        // Pick up a game that is already running right now.
        _ = Task.Run(Detect);
    }

    private string? CurrentSessionId(string game)
    {
        if (_activeGame != null && string.Equals(_activeGame, game, StringComparison.OrdinalIgnoreCase))
            return _activeSessionId;
        return null;
    }

    private void OnActivity(string game, bool recording, string? detail)
    {
        bool changed = false;
        lock (_activity)
        {
            if (!_recording.TryGetValue(game, out var oldRec) || oldRec != recording) changed = true;
            _recording[game] = recording;
            if (detail != null && (!_activity.TryGetValue(game, out var oldDet) || oldDet != detail)) changed = true;
            if (detail != null) _activity[game] = detail;
        }
        if (changed) RefreshOverview();
    }

    private static bool IsConfigured(GameDefinition def, TrackingConfigRecord rec)
    {
        var cfg = ParseJson(rec);
        var hasSecret = !string.IsNullOrWhiteSpace(rec.SecretProtected) && SecretProtector.CanUnprotect(rec.SecretProtected);
        return def.Id switch
        {
            GameCatalog.Fortnite => true,
            GameCatalog.Valorant => hasSecret &&
                                    !string.IsNullOrWhiteSpace(GetStr(cfg, "riotName")) &&
                                    !string.IsNullOrWhiteSpace(GetStr(cfg, "riotTag")),
            GameCatalog.Cs2 => !string.IsNullOrWhiteSpace(GetStr(cfg, "configPath")) &&
                               !string.IsNullOrWhiteSpace(GetStr(cfg, "authToken")) &&
                               GameConfigService.CfgFileExists(GameConfigService.ResolveCs2CfgFile(GetStr(cfg, "configPath"))),
            GameCatalog.Lol => true,
            GameCatalog.Dota2 => !string.IsNullOrWhiteSpace(GetStr(cfg, "configPath")) &&
                                 !string.IsNullOrWhiteSpace(GetStr(cfg, "authToken")) &&
                                 GameConfigService.CfgFileExists(GameConfigService.ResolveDota2CfgFile(GetStr(cfg, "configPath"))),
            GameCatalog.Pubg => hasSecret && !string.IsNullOrWhiteSpace(GetStr(cfg, "playerName")),
            GameCatalog.RocketLeague => !string.IsNullOrWhiteSpace(GetStr(cfg, "playerName")) &&
                                        GameConfigService.RlIniConfigured(string.IsNullOrWhiteSpace(GetStr(cfg, "configPath"))
                                            ? GameConfigService.DetectRlIniFile() ?? string.Empty
                                            : GameConfigService.ResolveRlIniFile(GetStr(cfg, "configPath"))),
            _ => false
        };
    }

    private static JsonElement ParseJson(TrackingConfigRecord rec)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(rec.ConfigJson) ? "{}" : rec.ConfigJson);
            return doc.RootElement.Clone();
        }
        catch
        {
            using var doc = JsonDocument.Parse("{}");
            return doc.RootElement.Clone();
        }
    }

    private static string GetStr(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString() ?? string.Empty
            : string.Empty;

    private void Detect()
    {
        if (_disposed) return;
        if (Interlocked.Exchange(ref _detecting, 1) == 1) return;
        try
        {
            var activeDef = _activeGame != null ? GameCatalog.Get(_activeGame) : null;
            if (activeDef != null)
            {
                var rec = _store.GetConfig(activeDef.Id);
                bool stillRunning = rec.Enabled && IsConfigured(activeDef, rec) && GameProcessDetector.IsRunning(activeDef);
                if (!stillRunning) StopGame(activeDef);
            }

            if (_activeGame == null)
            {
                foreach (var def in GameCatalog.All)
                {
                    var rec = _store.GetConfig(def.Id);
                    if (!rec.Enabled || !IsConfigured(def, rec)) continue;
                    if (GameProcessDetector.IsRunning(def))
                    {
                        StartGame(def);
                        break;
                    }
                }
            }
        }
        catch { }
        finally
        {
            Interlocked.Exchange(ref _detecting, 0);
        }
    }

    private void StartGame(GameDefinition def)
    {
        _activeGame = def.Id;
        _activeSinceUtc = DateTime.UtcNow;
        SessionRecord? session = null;
        try
        {
            session = _watcher.EnsureAutoSession(def.Id, def.Name, def.Name, watchReplays: def.Id == GameCatalog.Fortnite);
            _activeSessionId = session.Id;
        }
        catch
        {
            _activeSessionId = null;
        }

        lock (_activity)
        {
            _recording[def.Id] = false;
            _activity[def.Id] = "Game detected — waiting for match data";
        }

        try { _adapters[def.Id].OnGameStarted(); } catch { }
        RefreshOverview();
    }

    private void StopGame(GameDefinition def)
    {
        try { _adapters[def.Id].OnGameStopped(); } catch { }

        SessionRecord? stopped = null;
        try { stopped = _watcher.StopAutoSession(def.Id); } catch { }

        if (stopped != null && stopped.Source == "auto")
        {
            // An auto session with no matches at all (game opened and closed) is removed.
            try
            {
                bool hasReplays = _db.GetMatches(stopped.Id).Count > 0;
                bool hasTracked = _store.CountTrackedForSession(stopped.Id) > 0;
                if (!hasReplays && !hasTracked)
                {
                    try
                    {
                        if (!string.IsNullOrWhiteSpace(stopped.ArchivePath) && Directory.Exists(stopped.ArchivePath) &&
                            !Directory.EnumerateFileSystemEntries(stopped.ArchivePath).Any())
                            Directory.Delete(stopped.ArchivePath);
                    }
                    catch { }
                    _db.DeleteSession(stopped.Id, recordUndo: false);
                }
            }
            catch { }
        }

        if (string.Equals(_activeGame, def.Id, StringComparison.OrdinalIgnoreCase))
        {
            _activeGame = null;
            _activeSessionId = null;
            lock (_activity)
            {
                _recording[def.Id] = false;
                _activity[def.Id] = "Game closed";
            }
        }
        RefreshOverview();
    }

    public void RefreshOverview()
    {
        if (_disposed) return;
        try
        {
            var overview = BuildOverview();
            _overview = overview;
            StatusChanged?.Invoke(overview);
        }
        catch { }
    }

    private TrackingOverview BuildOverview()
    {
        var games = new List<TrackingGameStatus>();
        foreach (var def in GameCatalog.All)
        {
            var rec = _store.GetConfig(def.Id);
            var adapter = _adapters[def.Id];
            bool configured = IsConfigured(def, rec);
            bool isActive = string.Equals(_activeGame, def.Id, StringComparison.OrdinalIgnoreCase);
            bool recording;
            string? activity;
            lock (_activity)
            {
                _recording.TryGetValue(def.Id, out recording);
                _activity.TryGetValue(def.Id, out activity);
            }

            var status = new TrackingGameStatus
            {
                Game = def.Id,
                Name = def.Name,
                Source = def.Source,
                Enabled = rec.Enabled,
                Configured = configured,
                Running = isActive,
                Recording = isActive && recording,
                LastError = adapter.LastError,
                LastMatchAtUtc = _store.GetLastMatchAtUtc(def.Id),
                SupportsHistorySync = adapter.SupportsHistorySync
            };

            if (!rec.Enabled)
            {
                status.State = "off";
                status.StatusText = "Off";
                status.Detail = adapter.Detail;
            }
            else if (!configured)
            {
                status.State = "needs_setup";
                status.StatusText = "Needs setup";
                status.Detail = "Open Setup to finish the one-time setup.";
            }
            else if (isActive)
            {
                status.State = "running";
                status.StatusText = recording ? "Recording" : "Game detected";
                status.Detail = activity ?? adapter.Detail;
            }
            else if (!string.IsNullOrWhiteSpace(adapter.LastError))
            {
                status.State = "error";
                status.StatusText = "Error";
                status.Detail = adapter.LastError;
            }
            else
            {
                status.State = "ready";
                status.StatusText = "Ready — waiting for game";
                status.Detail = adapter.Detail;
            }
            games.Add(status);
        }

        SessionRecord? activeSession = null;
        if (_activeSessionId != null)
        {
            try { activeSession = _db.GetSessionById(_activeSessionId); } catch { }
        }

        var activeDef = _activeGame != null ? GameCatalog.Get(_activeGame) : null;
        return new TrackingOverview
        {
            Games = games,
            ActiveGame = _activeGame,
            ActiveGameName = activeDef?.Name,
            ActiveSinceUtc = _activeGame != null ? _activeSinceUtc.ToString("O") : null,
            ActiveSessionId = _activeSessionId,
            ActiveSessionName = activeSession?.Name,
            PendingCount = _store.CountPending(),
            Watching = _detectTimer != null,
            CloseToTray = _settings.Current.CloseToTray,
            StartWithWindows = _settings.Current.StartWithWindows || StartupService.IsEnabled(),
            NotifyOnMatchSaved = _settings.Current.NotifyOnMatchSaved
        };
    }

    public async Task<TestResult> TestAsync(string game, TrackingConfigRecord cfg, string secret)
    {
        var adapter = GetAdapter(game);
        if (adapter == null) return new TestResult { Ok = false, Message = "Unknown game." };
        try
        {
            return await adapter.TestAsync(cfg, secret).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return new TestResult { Ok = false, Message = $"Test failed: {ex.Message}" };
        }
    }

    /// <summary>Manual history sync for games whose API exposes match history (Valorant, PUBG).</summary>
    public async Task<HistorySyncResult> SyncHistoryAsync(string game)
    {
        var adapter = GetAdapter(game);
        if (adapter == null) return new HistorySyncResult { Ok = false, Message = "Unknown game." };
        if (!adapter.SupportsHistorySync)
            return new HistorySyncResult { Ok = false, Message = "This game source has no history API." };
        try
        {
            var result = await adapter.SyncHistoryAsync().ConfigureAwait(false);
            RefreshOverview();
            return result;
        }
        catch (Exception ex)
        {
            return new HistorySyncResult { Ok = false, Message = $"History sync failed: {ex.Message}" };
        }
    }

    public TrackingStatsBundle GetStats(string? game = null, int limit = 400)
    {
        var all = _store.GetTrackedMatches(null, 5000);
        var bundle = new TrackingStatsBundle
        {
            All = GameStatsCalculator.Compute(string.Empty, all),
            Recent = all.Take(Math.Clamp(limit, 1, 1000)).ToList(),
            Pending = _store.GetPending()
        };
        if (string.IsNullOrWhiteSpace(game))
        {
            foreach (var def in GameCatalog.All)
                bundle.ByGame[def.Id] = GameStatsCalculator.Compute(def.Id, all, 16);
        }
        else
        {
            var def = GameCatalog.Get(game);
            if (def != null) bundle.ByGame[def.Id] = GameStatsCalculator.Compute(def.Id, all, 16);
        }
        return bundle;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _detectTimer?.Dispose();
        _detectTimer = null;
        foreach (var a in _adapters.Values)
        {
            try { a.Dispose(); } catch { }
        }
    }
}
