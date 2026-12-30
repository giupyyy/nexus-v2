using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using Microsoft.Win32;
using Nexus.App.Models;
using Nexus.App.Services;

namespace Nexus.App.Bridge;

public sealed class NexusBridge
{
    private readonly Window _window;
    private readonly DatabaseService _db;
    private readonly SettingsService _settings;
    private readonly CustomizationService _customization;
    private readonly TournamentService _tournaments;
    private readonly ReplayWatcherService _watcher;
    private readonly ClipLibraryService _clips;
    private readonly SystemMonitorService _monitor;
    private readonly Action<string> _sendEvent;

    public static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public NexusBridge(
        Window window,
        DatabaseService db,
        SettingsService settings,
        CustomizationService customization,
        TournamentService tournaments,
        ReplayWatcherService watcher,
        ClipLibraryService clips,
        SystemMonitorService monitor,
        Action<string> sendEvent)
    {
        _window = window;
        _db = db;
        _settings = settings;
        _customization = customization;
        _tournaments = tournaments;
        _watcher = watcher;
        _clips = clips;
        _monitor = monitor;
        _sendEvent = sendEvent;

        _monitor.SnapshotUpdated += snap => Emit("system:snapshot", snap);
        _watcher.ReplayArchived += match => Emit("replay:archived", match);
        _watcher.StatusChanged += status => Emit("watcher:status", status);
    }

    public void Emit(string eventName, object? payload)
    {
        var envelope = JsonSerializer.Serialize(new { type = "event", eventName, payload }, JsonOpts);
        _sendEvent(envelope);
    }

    public Task<string> HandleMessageAsync(string rawJson)
    {
        string? reqId = null;
        try
        {
            var root = JsonNode.Parse(rawJson)?.AsObject();
            if (root == null) return Task.FromResult(BuildError(null, "Invalid JSON request."));

            reqId = root["id"]?.GetValue<string>();
            var method = root["method"]?.GetValue<string>() ?? string.Empty;
            var p = root["params"]?.AsObject();

            object? result = method switch
            {
                // Window chrome
                "window:minimize" => InvokeUi(() => { _window.WindowState = WindowState.Minimized; return true; }),
                "window:maximize" => InvokeUi(() =>
                {
                    _window.WindowState = _window.WindowState == WindowState.Maximized
                        ? WindowState.Normal
                        : WindowState.Maximized;
                    return _window.WindowState == WindowState.Maximized;
                }),
                "window:close" => InvokeUi(() => { _window.Close(); return true; }),
                "window:isMaximized" => InvokeUi(() => _window.WindowState == WindowState.Maximized),
                "clipboard:copy" => CopyToClipboard(GetString(p, "text")),

                // Dashboard
                "dashboard:get" => GetDashboard(),

                // Sessions
                "sessions:list" => GetSessionsWithPoints(),
                "sessions:get" => GetSessionDetail(GetString(p, "id")),
                "sessions:start" => StartSession(p),
                "sessions:stop" => _watcher.StopSession(),
                "sessions:update" => UpdateSession(p),
                "sessions:delete" => DeleteSession(GetString(p, "id")),
                "sessions:scanCandidates" => _watcher.ScanExistingReplays(GetInt(p, "limit") ?? 60),
                "sessions:importReplays" => ImportReplays(p),

                // Matches
                "matches:list" => GetMatches(GetStringOrNull(p, "sessionId"), GetStringOrNull(p, "tournamentId")),
                "matches:update" => UpdateMatch(p),
                "matches:delete" => DeleteMatch(GetString(p, "id")),
                "matches:exportCsv" => ExportMatchesCsv(),

                // Tournaments
                "tournaments:list" => _tournaments.GetAllWithStats(),
                "tournaments:save" => SaveTournament(p),
                "tournaments:delete" => DeleteTournament(GetString(p, "id")),

                // Clips (strictly opt-in, read-only)
                "clips:list" => ClipsEnabled() ? _clips.GetAllWithSuggestions() : new List<ClipRecord>(),
                "clips:scan" => ClipsEnabled()
                    ? _clips.ScanAndRefresh()
                    : throw new InvalidOperationException("Clips are disabled. Enable them in Settings by choosing a clips folder."),
                "clips:update" => ClipsEnabled()
                    ? UpdateClip(p)
                    : throw new InvalidOperationException("Clips are disabled."),
                "clips:autoLink" => ClipsEnabled()
                    ? new { linkedCount = _clips.AutoLinkSuggestedClips() }
                    : throw new InvalidOperationException("Clips are disabled."),

                // System Monitor
                "system:history" => _monitor.GetHistory(),
                "system:latest" => _monitor.GetLatest(),

                // Customization
                "customization:get" => _customization.Load(),
                "customization:save" => SaveCustomization(p),
                "customization:reset" => _customization.Reset(),
                "customization:export" => ExportCustomization(),
                "customization:import" => ImportCustomization(),

                // Info / Profile
                "profile:get" => _customization.LoadProfile(),
                "profile:save" => SaveProfile(p),

                // Settings & Native Pickers
                "settings:get" => GetSettingsBundle(),
                "settings:save" => SaveSettings(p),
                "settings:backupDb" => BackupDatabase(),
                "dialog:pickFolder" => PickFolder(GetStringOrNull(p, "title")),
                "dialog:pickFile" => PickFile(GetStringOrNull(p, "title"), GetStringOrNull(p, "filter")),
                "dialog:pickImage" => PickImage(),
                "dialog:saveJson" => SaveJsonFile(GetStringOrNull(p, "title"), GetStringOrNull(p, "defaultName")),
                "dialog:openJson" => OpenJsonFile(GetStringOrNull(p, "title")),

                _ => throw new InvalidOperationException($"Unknown command: {method}")
            };

            return Task.FromResult(JsonSerializer.Serialize(new { type = "response", id = reqId, ok = true, result }, JsonOpts));
        }
        catch (Exception ex)
        {
            return Task.FromResult(BuildError(reqId, ex.Message));
        }
    }

    private bool ClipsEnabled() => _settings.Current.ClipsEnabled && _settings.HasValidClipFolders();

    private object GetSettingsBundle() => new
    {
        settings = _settings.Current,
        customization = _customization.Load(),
        profile = _customization.LoadProfile(),
        dataDirectory = _db.DataDirectory,
        databasePath = _db.DatabasePath,
        demosFolderExists = Directory.Exists(_settings.Current.ReplaySourceFolder),
        clipsEnabled = ClipsEnabled()
    };

    private object GetDashboard()
    {
        var sessions = GetSessionsWithPoints();
        var tournaments = _tournaments.GetAllWithStats();
        var matches = _db.GetMatches();
        _tournaments.ApplyPointsToMatches(matches, tournaments);
        var clipsOn = ClipsEnabled();
        var clips = clipsOn ? _clips.GetAllWithSuggestions() : new List<ClipRecord>();

        var activeSession = sessions.FirstOrDefault(s => s.Status == "active");
        var activeTournament = tournaments.FirstOrDefault(t => t.Status == "active")
                               ?? tournaments.FirstOrDefault();

        return new DashboardSummary
        {
            ActiveSession = activeSession,
            Watcher = _watcher.GetStatus(),
            TotalSessions = sessions.Count,
            TotalMatches = matches.Count,
            TotalClips = clips.Count,
            TotalTournaments = tournaments.Count,
            MatchesMissingStats = matches.Count(m => !m.StatsComplete),
            RecentSessions = sessions.Take(4).ToList(),
            RecentMatches = matches.Take(6).ToList(),
            RecentClips = clips.Take(4).ToList(),
            ActiveTournament = activeTournament,
            ClipsEnabled = clipsOn,
            DemosFolderFound = Directory.Exists(_settings.Current.ReplaySourceFolder),
            RewindFolderFound = clipsOn
        };
    }

    private List<SessionRecord> GetSessionsWithPoints()
    {
        var sessions = _db.GetSessions();
        var matches = _db.GetMatches();
        var tournaments = _db.GetTournaments();
        _tournaments.ApplyPointsToMatches(matches, tournaments);

        var ptsBySession = matches
            .Where(m => !string.IsNullOrEmpty(m.SessionId))
            .GroupBy(m => m.SessionId!)
            .ToDictionary(g => g.Key, g => Math.Round(g.Sum(m => m.ComputedPoints), 2));

        foreach (var s in sessions)
        {
            if (ptsBySession.TryGetValue(s.Id, out var pts))
                s.TotalPoints = pts;
        }
        return sessions;
    }

    private object? GetSessionDetail(string id)
    {
        var session = _db.GetSessionById(id);
        if (session == null) return null;
        var matches = GetMatches(id, null);
        session.TotalPoints = Math.Round(matches.Sum(m => m.ComputedPoints), 2);
        return new { session, matches };
    }

    private SessionRecord StartSession(JsonObject? p)
    {
        return _watcher.StartSession(
            GetString(p, "name"),
            GetString(p, "mode"),
            GetStringOrNull(p, "tournamentId"),
            GetString(p, "notes"));
    }

    private SessionRecord? UpdateSession(JsonObject? p)
    {
        var id = GetString(p, "id");
        var existing = _db.GetSessionById(id);
        if (existing == null) return null;
        if (p?.ContainsKey("name") == true) existing.Name = GetString(p, "name");
        if (p?.ContainsKey("mode") == true) existing.Mode = GetString(p, "mode");
        if (p?.ContainsKey("tournamentId") == true) existing.TournamentId = GetStringOrNull(p, "tournamentId");
        if (p?.ContainsKey("notes") == true) existing.Notes = GetString(p, "notes");
        _db.UpdateSession(existing);
        return _db.GetSessionById(id);
    }

    private bool DeleteSession(string id)
    {
        if (_db.GetActiveSession()?.Id == id) _watcher.StopSession();
        _db.DeleteSession(id);
        return true;
    }

    private object ImportReplays(JsonObject? p)
    {
        var paths = new List<string>();
        if (p?["filePaths"] is JsonArray arr)
        {
            foreach (var item in arr)
            {
                var s = item?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(s)) paths.Add(s);
            }
        }
        var imported = _watcher.ImportReplays(paths, GetStringOrNull(p, "sessionId"));
        return new { importedCount = imported.Count, matches = imported };
    }

    private List<MatchRecord> GetMatches(string? sessionId, string? tournamentId)
    {
        var matches = _db.GetMatches(sessionId, tournamentId);
        _tournaments.ApplyPointsToMatches(matches);
        return matches;
    }

    private MatchRecord? UpdateMatch(JsonObject? p)
    {
        var id = GetString(p, "id");
        var m = _db.GetMatchById(id);
        if (m == null) return null;

        if (p?.ContainsKey("label") == true && !string.IsNullOrWhiteSpace(GetString(p, "label")))
            m.Label = GetString(p, "label").Trim();
        if (p?.ContainsKey("tournamentId") == true) m.TournamentId = GetStringOrNull(p, "tournamentId");
        if (p?.ContainsKey("mode") == true) m.Mode = GetString(p, "mode");
        if (p?.ContainsKey("placement") == true) m.Placement = GetInt(p, "placement");
        if (p?.ContainsKey("eliminations") == true) m.Eliminations = GetInt(p, "eliminations");
        if (p?.ContainsKey("assists") == true) m.Assists = GetInt(p, "assists");
        if (p?.ContainsKey("damageDealt") == true) m.DamageDealt = GetInt(p, "damageDealt");
        if (p?.ContainsKey("damageTaken") == true) m.DamageTaken = GetInt(p, "damageTaken");
        if (p?.ContainsKey("durationSeconds") == true) m.DurationSeconds = GetInt(p, "durationSeconds");
        if (p?.ContainsKey("dropSpot") == true) m.DropSpot = GetString(p, "dropSpot");
        if (p?.ContainsKey("tags") == true) m.Tags = GetString(p, "tags");
        if (p?.ContainsKey("notes") == true) m.Notes = GetString(p, "notes");

        _db.UpdateMatchStats(m);
        var updated = _db.GetMatchById(id);
        if (updated != null)
        {
            _tournaments.ApplyPointsToMatches(new List<MatchRecord> { updated });
        }
        return updated;
    }

    private bool DeleteMatch(string id)
    {
        _db.DeleteMatch(id);
        return true;
    }

    private object ExportMatchesCsv()
    {
        return InvokeUi(() =>
        {
            var sfd = new SaveFileDialog
            {
                Title = "Export Match History to CSV",
                Filter = "CSV files (*.csv)|*.csv",
                FileName = $"NEXUS-matches-{DateTime.Now:yyyy-MM-dd}.csv"
            };
            if (sfd.ShowDialog(_window) != true) return (object)new { ok = false, cancelled = true };

            var matches = GetMatches(null, null);
            var sb = new StringBuilder();
            sb.AppendLine("Label,Session,Tournament,RecordedAtUTC,Mode,Placement,Eliminations,Assists,DamageDealt,DamageTaken,DurationSec,Points,DropSpot,Tags,Notes,OriginalFile");
            foreach (var m in matches)
            {
                sb.AppendLine(string.Join(",",
                    Csv(m.Label), Csv(m.SessionName), Csv(m.TournamentName), Csv(m.RecordedAtUtc),
                    Csv(m.Mode), m.Placement?.ToString() ?? "", m.Eliminations?.ToString() ?? "",
                    m.Assists?.ToString() ?? "", m.DamageDealt?.ToString() ?? "", m.DamageTaken?.ToString() ?? "",
                    m.DurationSeconds?.ToString() ?? "", m.ComputedPoints.ToString("0.##"),
                    Csv(m.DropSpot), Csv(m.Tags), Csv(m.Notes), Csv(m.OriginalFileName)));
            }
            File.WriteAllText(sfd.FileName, sb.ToString(), Encoding.UTF8);
            return new { ok = true, path = sfd.FileName, count = matches.Count };
        });
    }

    private TournamentRecord SaveTournament(JsonObject? p)
    {
        if (p == null) throw new ArgumentException("Missing tournament payload.");
        var model = p.Deserialize<TournamentRecord>(JsonOpts) ?? throw new ArgumentException("Invalid tournament data.");
        return _tournaments.Save(model);
    }

    private bool DeleteTournament(string id)
    {
        _tournaments.Delete(id);
        return true;
    }

    private object UpdateClip(JsonObject? p)
    {
        _clips.UpdateClip(
            GetString(p, "id"),
            GetStringOrNull(p, "matchId"),
            GetBool(p, "isFavorite") ?? false,
            GetString(p, "tags"),
            GetString(p, "notes"));
        return _clips.GetAllWithSuggestions().FirstOrDefault(c => c.Id == GetString(p, "id")) ?? new object();
    }

    private CustomizationSettings SaveCustomization(JsonObject? p)
    {
        if (p == null) throw new ArgumentException("Missing customization payload.");
        var model = p.Deserialize<CustomizationSettings>(JsonOpts)
                    ?? throw new ArgumentException("Invalid customization data.");
        return _customization.Save(model);
    }

    private object ExportCustomization()
    {
        return InvokeUi(() =>
        {
            var sfd = new SaveFileDialog
            {
                Title = "Export NEXUS Customization",
                Filter = "JSON files (*.json)|*.json",
                FileName = $"NEXUS-theme-{DateTime.Now:yyyy-MM-dd}.json"
            };
            if (sfd.ShowDialog(_window) != true) return (object)new { ok = false, cancelled = true };
            File.WriteAllText(sfd.FileName, _customization.Export(), Encoding.UTF8);
            return new { ok = true, path = sfd.FileName };
        });
    }

    private object ImportCustomization()
    {
        var json = InvokeUi(() =>
        {
            var ofd = new OpenFileDialog
            {
                Title = "Import NEXUS Customization",
                Filter = "JSON files (*.json)|*.json|All files (*.*)|*.*"
            };
            return ofd.ShowDialog(_window) == true ? File.ReadAllText(ofd.FileName, Encoding.UTF8) : null;
        });
        if (json == null) return new { ok = false, cancelled = true };
        var applied = _customization.Import(json);
        return new { ok = true, customization = applied };
    }

    private ProfileInfo SaveProfile(JsonObject? p)
    {
        if (p == null) throw new ArgumentException("Missing profile payload.");
        var model = p.Deserialize<ProfileInfo>(JsonOpts) ?? throw new ArgumentException("Invalid profile data.");
        return _customization.SaveProfile(model);
    }

    private object SaveSettings(JsonObject? p)
    {
        if (p == null) throw new ArgumentException("Missing settings.");
        var updated = p.Deserialize<AppSettings>(JsonOpts) ?? throw new ArgumentException("Invalid settings payload.");
        var saved = _settings.Save(updated);
        _watcher.Reconfigure();
        if (saved.ClipsEnabled)
        {
            _ = Task.Run(() => _clips.ScanAndRefresh());
        }
        return new { ok = true, settings = saved, clipsEnabled = ClipsEnabled() };
    }

    private object CopyToClipboard(string text)
    {
        return InvokeUi(() =>
        {
            try
            {
                Clipboard.SetText(text);
                return (object)new { ok = true };
            }
            catch (Exception ex)
            {
                return (object)new { ok = false, message = ex.Message };
            }
        });
    }

    private object BackupDatabase()
    {
        return InvokeUi(() =>
        {
            var sfd = new SaveFileDialog
            {
                Title = "Backup NEXUS Database",
                Filter = "SQLite database (*.db)|*.db",
                FileName = $"NEXUS-backup-{DateTime.Now:yyyy-MM-dd}.db"
            };
            if (sfd.ShowDialog(_window) != true) return (object)new { ok = false, cancelled = true };
            _db.BackupDatabase(sfd.FileName);
            return new { ok = true, path = sfd.FileName };
        });
    }

    private string? PickFolder(string? title)
    {
        return InvokeUi(() =>
        {
            var dialog = new OpenFolderDialog
            {
                Title = title ?? "Select folder",
                Multiselect = false
            };
            return dialog.ShowDialog(_window) == true ? dialog.FolderName : null;
        });
    }

    private string? PickFile(string? title, string? filter)
    {
        return InvokeUi(() =>
        {
            var dialog = new OpenFileDialog
            {
                Title = title ?? "Select file",
                Filter = string.IsNullOrWhiteSpace(filter) ? "All files (*.*)|*.*" : filter
            };
            return dialog.ShowDialog(_window) == true ? dialog.FileName : null;
        });
    }

    private string? PickImage()
    {
        return InvokeUi(() =>
        {
            var dialog = new OpenFileDialog
            {
                Title = "Choose background image",
                Filter = "Images (*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif)|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif"
            };
            return dialog.ShowDialog(_window) == true ? dialog.FileName : null;
        });
    }

    private string? SaveJsonFile(string? title, string? defaultName)
    {
        return InvokeUi(() =>
        {
            var dialog = new SaveFileDialog
            {
                Title = title ?? "Save file",
                Filter = "JSON files (*.json)|*.json",
                FileName = string.IsNullOrWhiteSpace(defaultName) ? "NEXUS-theme.json" : defaultName
            };
            return dialog.ShowDialog(_window) == true ? dialog.FileName : null;
        });
    }

    private string? OpenJsonFile(string? title)
    {
        return InvokeUi(() =>
        {
            var dialog = new OpenFileDialog
            {
                Title = title ?? "Open file",
                Filter = "JSON files (*.json)|*.json|All files (*.*)|*.*"
            };
            return dialog.ShowDialog(_window) == true ? dialog.FileName : null;
        });
    }

    private T InvokeUi<T>(Func<T> func) =>
        _window.Dispatcher.CheckAccess() ? func() : _window.Dispatcher.Invoke(func);

    public static string BuildError(string? id, string message) =>
        JsonSerializer.Serialize(new { type = "response", id, ok = false, error = message }, JsonOpts);

    private static string GetString(JsonObject? p, string key) =>
        p?[key]?.GetValue<string>() ?? string.Empty;

    private static string? GetStringOrNull(JsonObject? p, string key)
    {
        if (p == null || !p.ContainsKey(key) || p[key] == null) return null;
        var s = p[key]!.GetValue<string>();
        return string.IsNullOrWhiteSpace(s) ? null : s;
    }

    private static int? GetInt(JsonObject? p, string key)
    {
        if (p == null || !p.ContainsKey(key) || p[key] == null) return null;
        try { return p[key]!.GetValue<int>(); }
        catch
        {
            var s = p[key]!.ToString();
            return int.TryParse(s, out var v) ? v : null;
        }
    }

    private static bool? GetBool(JsonObject? p, string key)
    {
        if (p == null || !p.ContainsKey(key) || p[key] == null) return null;
        try { return p[key]!.GetValue<bool>(); }
        catch { return null; }
    }

    private static string Csv(string? value)
    {
        var v = value ?? string.Empty;
        if (v.Contains(',') || v.Contains('"') || v.Contains('\n'))
            return $"\"{v.Replace("\"", "\"\"")}\"";
        return v;
    }
}
