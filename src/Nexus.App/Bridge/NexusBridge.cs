using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Nexus.App.Models;
using Nexus.App.Services;
using Nexus.App.Services.Tracking;

namespace Nexus.App.Bridge;

public sealed partial class NexusBridge : IDisposable
{
    private readonly Window _window;
    private readonly Action<SystemSnapshot> _onSnapshot;
    private readonly Action<MatchRecord> _onReplayArchived;
    private readonly Action<WatcherStatus> _onWatcherStatus;
    private readonly Action<TrackedMatch> _onTrackingMatch;
    private readonly Action<TrackingOverview> _onTrackingStatus;
    private bool _disposed;
    private readonly DatabaseService _db;
    private readonly SettingsService _settings;
    private readonly CustomizationService _customization;
    private readonly TournamentService _tournaments;
    private readonly ReplayWatcherService _watcher;
    private readonly AutoTrackingService _tracking;
    private readonly CareerService _career;
    private readonly ClipLibraryService _clips;
    private readonly SystemMonitorService _monitor;
    private readonly DataSafetyService _dataSafety;
    private readonly ArchiveHealthService _archiveHealth;
    private readonly ReplayTimingService _replayTimings;
    private readonly Action<string> _sendEvent;
    private readonly Action? _requestQuit;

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
        AutoTrackingService tracking,
        ClipLibraryService clips,
        SystemMonitorService monitor,
        DataSafetyService dataSafety,
        Action<string> sendEvent,
        Action? requestQuit = null)
    {
        _window = window;
        _db = db;
        _settings = settings;
        _customization = customization;
        _tournaments = tournaments;
        _watcher = watcher;
        _tracking = tracking;
        _career = new CareerService(db, tracking.Store);
        _clips = clips;
        _monitor = monitor;
        _dataSafety = dataSafety;
        _archiveHealth = new ArchiveHealthService(db, settings);
        _replayTimings = new ReplayTimingService(db);
        _sendEvent = sendEvent;
        _requestQuit = requestQuit;

        _onSnapshot = snap => Emit("system:snapshot", snap);
        _onReplayArchived = match => Emit("replay:archived", match);
        _onWatcherStatus = status => Emit("watcher:status", status);
        _onTrackingMatch = match => Emit("tracking:match", match);
        _onTrackingStatus = overview => Emit("tracking:status", overview);

        _monitor.SnapshotUpdated += _onSnapshot;
        _watcher.ReplayArchived += _onReplayArchived;
        _watcher.StatusChanged += _onWatcherStatus;
        _tracking.MatchSaved += _onTrackingMatch;
        _tracking.StatusChanged += _onTrackingStatus;

        // Recheck links made by versions before exact replay timing was stored.
        try { _clips.EnsureExactLinkRecheck(); } catch { }
        try { InitClipExportQueue(); } catch { }
        RestartClipFolderWatcher();
    }

    /// <summary>Unsubscribes from long-lived services when the window (and its WebView) closes.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _monitor.SnapshotUpdated -= _onSnapshot;
        _watcher.ReplayArchived -= _onReplayArchived;
        _watcher.StatusChanged -= _onWatcherStatus;
        _tracking.MatchSaved -= _onTrackingMatch;
        _tracking.StatusChanged -= _onTrackingStatus;
        DisposeClipFolderWatcher();
    }

    public void Emit(string eventName, object? payload)
    {
        var envelope = JsonSerializer.Serialize(new { type = "event", eventName, payload }, JsonOpts);
        _sendEvent(envelope);
    }

    public async Task<string> HandleMessageAsync(string rawJson)
    {
        string? reqId = null;
        try
        {
            var root = JsonNode.Parse(rawJson)?.AsObject();
            if (root == null) return BuildError(null, "Invalid JSON request.");

            reqId = root["id"]?.GetValue<string>();
            var method = root["method"]?.GetValue<string>() ?? string.Empty;
            var p = root["params"]?.AsObject();

            // Async commands that await network / process work.
            if (method == "tracking:test")
            {
                var testResult = await HandleTrackingTestAsync(p).ConfigureAwait(false);
                return JsonSerializer.Serialize(new { type = "response", id = reqId, ok = true, result = testResult }, JsonOpts);
            }
            if (method == "tracking:syncHistory")
            {
                var syncResult = await _tracking.SyncHistoryAsync(GetString(p, "game")).ConfigureAwait(false);
                return JsonSerializer.Serialize(new { type = "response", id = reqId, ok = true, result = syncResult }, JsonOpts);
            }
            if (method == "update:check" || method == "update:autoCheck")
            {
                // Updates are mandatory: always check, never skip.
                var updateResult = await UpdateService.CheckAsync().ConfigureAwait(false);
                updateResult.Skipped = false;
                return JsonSerializer.Serialize(new { type = "response", id = reqId, ok = true, result = updateResult }, JsonOpts);
            }
            if (method == "update:install")
            {
                var installCheck = await UpdateService.CheckAsync().ConfigureAwait(false);
                if (!installCheck.Ok) throw new InvalidOperationException(installCheck.Message);
                installCheck.InstallMode = UpdateInstaller.IsInstalledApp() ? "installer" : "portable";
                if (!installCheck.HasUpdate) throw new InvalidOperationException("NEXUS is already up to date.");
                var installResult = await UpdateInstaller.PrepareAndLaunchAsync(
                    installCheck,
                    progress => Emit("update:progress", progress),
                    () => _dataSafety.CreateBackup("pre-update"),
                    logDirectory: Path.Combine(_db.DataDirectory, "logs"),
                    webViewDataDirectory: Path.Combine(_db.DataDirectory, "WebView2"),
                    rollbackRoot: RollbackRoot).ConfigureAwait(false);
                if (installResult.Ok && installResult.Started && _requestQuit != null)
                {
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(1200).ConfigureAwait(false);
                        try { _ = _window.Dispatcher.BeginInvoke(new Action(() => _requestQuit())); } catch { }
                    });
                }
                return JsonSerializer.Serialize(new { type = "response", id = reqId, ok = true, result = installResult }, JsonOpts);
            }

            if (method == "update:rollback")
            {
                var rollbackResult = StartRollbackUpdate();
                return JsonSerializer.Serialize(new { type = "response", id = reqId, ok = true, result = rollbackResult }, JsonOpts);
            }
            if (method == "clips:exportMontage" || method == "clips:exportTrim" || method == "clips:exportRecap")
            {
                var studioResult = await HandleClipStudioExportAsync(method, p).ConfigureAwait(false);
                return JsonSerializer.Serialize(new { type = "response", id = reqId, ok = true, result = studioResult }, JsonOpts);
            }
            if (method == "obs:test")
            {
                // OBS network calls can take several seconds; keep them off the UI thread.
                var obsTestResult = await Task.Run(() => ObsClips.TestConnection()).ConfigureAwait(false);
                return JsonSerializer.Serialize(new { type = "response", id = reqId, ok = true, result = obsTestResult }, JsonOpts);
            }
            if (method == "obs:saveClip")
            {
                var obsSaveResult = await Task.Run(() => ObsSaveClipAction()).ConfigureAwait(false);
                return JsonSerializer.Serialize(new { type = "response", id = reqId, ok = true, result = obsSaveResult }, JsonOpts);
            }

            object? result = method switch
            {
                // Auto Tracking
                "tracking:overview" => RefreshTrackingOverview(),
                "tracking:getConfig" => GetTrackingConfig(GetString(p, "game")),
                "tracking:saveConfig" => SaveTrackingConfig(p),
                "tracking:stats" => _tracking.GetStats(GetStringOrNull(p, "game")),
                "tracking:updateMatch" => UpdateTrackedMatch(p),
                "tracking:deleteMatch" => DeleteTrackedMatch(GetString(p, "id")),
                "tracking:exportCsv" => ExportTrackedCsv(p),
                "tracking:cfg" => TrackingCfgAction(p),
                "stats:career" => _career.GetCareer(),
                // Window chrome
                "window:minimize" => InvokeUi(() => { (_window as MainWindow)?.MinimizeWindow(); return true; }),
                "window:maximize" => InvokeUi(() =>
                {
                    _window.WindowState = _window.WindowState == WindowState.Maximized
                        ? WindowState.Normal
                        : WindowState.Maximized;
                    return _window.WindowState == WindowState.Maximized;
                }),
                "window:close" => InvokeUi(() => { _window.Close(); return true; }),
                "window:isMaximized" => InvokeUi(() => _window.WindowState == WindowState.Maximized),
                "window:drag" => InvokeUi(() => { (_window as MainWindow)?.BeginWindowDrag(); return true; }),
                "window:resize" => InvokeUi(() => { (_window as MainWindow)?.BeginWindowResize(GetStringOrNull(p, "edge")); return true; }),

                // Compare tab
                "compare:overview" => GetCompareOverview(),
                "compare:run" => RunComparison(p),
                "clipboard:copy" => CopyToClipboard(GetString(p, "text")),

                // Dashboard
                "dashboard:get" => GetDashboard(),

                // Sessions
                "sessions:list" => GetSessionsWithPoints(),
                "sessions:get" => GetSessionDetail(GetString(p, "id")),
                "sessions:start" => StartSession(p),
                "sessions:stop" => StopSession(),
                "sessions:update" => UpdateSession(p),
                "sessions:organizeArchive" => OrganizeSessionArchive(),
                "sessions:recap" => GetSessionRecap(GetString(p, "id")),
                "sessions:openArchive" => OpenSessionArchiveFolder(GetString(p, "id")),
                "sessions:autoImport" => RunAutoImport(),
                "sessions:delete" => DeleteSession(GetString(p, "id")),
                "sessions:scanCandidates" => _watcher.ScanExistingReplays(GetInt(p, "limit") ?? 60),
                "sessions:importReplays" => ImportReplays(p),

                // Matches
                "matches:list" => GetMatches(GetStringOrNull(p, "sessionId"), GetStringOrNull(p, "tournamentId")),
                "matches:update" => UpdateMatch(p),
                "matches:delete" => DeleteMatch(GetString(p, "id")),
                "matches:exportCsv" => ExportMatchesCsv(p),

                // Tournaments
                "tournaments:list" => _tournaments.GetAllWithStats(),
                "tournaments:save" => SaveTournament(p),
                "tournaments:delete" => DeleteTournament(GetString(p, "id")),

                // Clips (read-only; needs at least one folder in Settings)
                "clips:list" => _clips.GetAllWithSuggestions(),
                "clips:scan" => ClipsEnabled()
                    ? _clips.ScanAndRefresh(_settings.Current.ClipAutoLink)
                    : throw new InvalidOperationException("Choose a clips folder in Settings first."),
                "clips:update" => UpdateClip(p),
                "clips:setTime" => SetClipTime(p),
                "clips:candidates" => _clips.GetClipLinkCandidates(GetString(p, "id")),
                "clips:recheckLinks" => _clips.RecheckAutomaticLinks(includeLegacy: true),
                "clips:scanStart" => StartClipScan(),
                "clips:scanProgress" => _clips.GetScanProgress(),
                "clips:autoLink" => new { linkedCount = _clips.AutoLinkSuggestedClips() },
                "clips:folderCovers" => ClipFolderCoversAction(),
                "clips:setFolderCover" => SetClipFolderCoverAction(p),
                "clips:duplicates" => ClipDuplicatesAction(),
                "clips:removeFromIndex" => ClipRemoveFromIndexAction(p),
                "clips:restoreHidden" => ClipRestoreHiddenAction(),
                "clips:studioStatus" => ClipStudioStatusAction(),
                "clips:exportQueue" => ClipExportQueueAction(),
                "clips:queueExport" => ClipQueueExportAction(p),
                "clips:cancelExport" => ClipCancelExportAction(p),
                "clips:retryExport" => ClipRetryExportAction(p),
                "clips:removeExportJob" => ClipRemoveExportJobAction(p),
                "clips:analyze" => ClipAnalyzeAction(p),
                "clips:analyzeAll" => ClipAnalyzeAllAction(p),
                "clips:searchText" => ClipSearchTextAction(p),
                "clips:setTranscript" => ClipSetTranscriptAction(p),
                "clips:getTranscript" => ClipGetTranscriptAction(p),
                "clips:rebuildTextIndex" => ClipRebuildTextIndexAction(p),
                "clips:refreshSmartTitles" => ClipRefreshSmartTitlesAction(),
                "clips:setTitle" => ClipSetTitleAction(p),
                "clips:watchStatus" => ClipWatchStatusAction(),
                "clips:watchRestart" => ClipWatchRestartAction(),
                "clips:recyclePreview" => ClipRecyclePreviewAction(p),
                "clips:recycleExtraCopies" => ClipRecycleExtrasAction(p),
                "studio:storageReport" => StudioStorageReportAction(),
                "studio:cleanTemp" => StudioCleanTempAction(),
                "studio:openFolder" => StudioOpenFolderAction(p),
                "replayTiming:check" => _replayTimings.Scan(),
                "replayTiming:apply" => ApplyReplayTiming(p),
                "replayTiming:dismiss" => DismissReplayTimingWarning(p),

                // Session notes, organizer, search, health, insights, storage, migration, top plays
                "notes:list" => NotesListAction(p),
                "notes:add" => NoteAddAction(p),
                "notes:delete" => NoteDeleteAction(p),
                "sessions:merge" => SessionsMergeAction(p),
                "sessions:moveItems" => SessionsMoveItemsAction(p),
                "sessions:split" => SessionsSplitAction(p),
                "sessions:undoOrganize" => SessionsUndoOrganizeAction(p),
                "search:query" => SearchQueryAction(p),
                "search:savedViews" => SearchSavedViewsAction(),
                "search:saveView" => SearchSaveViewAction(p),
                "search:deleteView" => SearchDeleteViewAction(p),
                "tracking:health" => TrackingHealthAction(),
                "insights:report" => InsightsReportAction(p),
                "insights:exportCsv" => InsightsExportCsvAction(p),
                "storage:overview" => StorageOverviewAction(),
                "storage:previewMove" => StoragePreviewMoveAction(p),
                "storage:moveSessions" => StorageMoveSessionsAction(p),
                "storage:undoMove" => StorageUndoMoveAction(p),
                "migration:export" => MigrationExportAction(p),
                "migration:preview" => MigrationPreviewAction(p),
                "migration:import" => MigrationImportAction(p),
                "topPlays:scopes" => TopPlaysScopesAction(),
                "topPlays:get" => TopPlaysGetAction(p),
                "mirror:status" => MirrorStatusAction(),
                "mirror:list" => MirrorListAction(),
                "mirror:sync" => MirrorSyncAction(),
                "mirror:verify" => MirrorVerifyAction(),
                "mirror:testRestore" => MirrorTestRestoreAction(),
                "mirror:configure" => MirrorConfigureAction(p),
                "mirror:openFolder" => MirrorOpenFolderAction(),
                "mirror:openReplay" => MirrorOpenReplayAction(p),
                "mirror:removeOrphans" => MirrorRemoveOrphansAction(p),
                "manual:games" => ManualGamesAction(),
                "manual:create" => ManualCreateAction(p),
                "obs:status" => ObsStatusAction(),
                "obs:configure" => ObsConfigureAction(p),
                "obs:test" => ObsTestAction(),
                "obs:saveClip" => ObsSaveClipAction(),
                "sessionBundle:export" => SessionBundleExportAction(p),
                "sessionBundle:preview" => SessionBundlePreviewAction(p),
                "sessionBundle:import" => SessionBundleImportAction(p),
                "health:check" => HealthCheckAction(),
                "health:fix" => HealthFixAction(p),
                "backup:exportOffPc" => BackupExportOffPcAction(p),
                "backup:testOffPc" => BackupTestOffPcAction(p),
                "replays:open" => ReplayOpenAction(p),
                "replays:reveal" => ReplayRevealAction(p),
                "archive:guardCheck" => ArchiveGuardCheckAction(),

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
                "dialog:savePng" => SavePngBase64(GetString(p, "data"), GetStringOrNull(p, "defaultName")),
                "clipboard:copyPng" => CopyPngBase64(GetString(p, "data")),
                "dialog:saveHtml" => SaveHtmlFile(GetString(p, "html"), GetStringOrNull(p, "defaultName")),
                "files:readImage" => ReadImageAsDataUrl(GetString(p, "path")),

                // Settings & Native Pickers
                "settings:get" => GetSettingsBundle(),
                "settings:save" => SaveSettings(p),
                "settings:completeTour" => CompleteTour(),
                "settings:backupDb" => BackupDatabase(),
                "wallpapers:list" => ListWallpapers(),

                // Data safety: backups, import/export, undo, repair, crash log
                "data:diagnostics" => GetDataDiagnostics(),
                "data:createBackup" => _dataSafety.CreateBackup("manual"),
                "data:exportBackup" => BackupDatabase(),
                "data:pickBackupFile" => PickBackupFile(),
                "data:inspectBackup" => _dataSafety.InspectBackupFile(GetString(p, "path")),
                "data:restoreBackup" => RestoreBackup(p),
                "archive:health" => _archiveHealth.Scan(),
                "archive:relink" => RelinkArchiveMatch(p),
                "archive:pickReplay" => PickReplayFile(),
                "archive:removeEntry" => RemoveArchiveEntry(p),
                "data:repair" => _db.Repair(),
                "data:listDeleted" => _db.ListDeleted(),
                "data:restoreDeleted" => RestoreDeleted(GetString(p, "id")),
                "data:openFolder" => OpenDataFolder(GetStringOrNull(p, "which")),
                "data:clearCrashLog" => ClearCrashLog(),
                "dialog:pickFolder" => PickFolder(GetStringOrNull(p, "title")),
                "dialog:pickFile" => PickFile(GetStringOrNull(p, "title"), GetStringOrNull(p, "filter")),
                "dialog:pickImage" => PickImage(GetStringOrNull(p, "title")),
                "dialog:saveJson" => SaveJsonFile(GetStringOrNull(p, "title"), GetStringOrNull(p, "defaultName")),
                "dialog:openJson" => OpenJsonFile(GetStringOrNull(p, "title")),

                _ => throw new InvalidOperationException($"Unknown command: {method}")
            };

            return JsonSerializer.Serialize(new { type = "response", id = reqId, ok = true, result }, JsonOpts);
        }
        catch (Exception ex)
        {
            return BuildError(reqId, ex.Message);
        }
    }

    // ---------- Auto Tracking ----------

    private TrackingOverview RefreshTrackingOverview()
    {
        _tracking.RefreshOverview();
        return _tracking.CurrentOverview;
    }

    private object GetTrackingConfig(string game)
    {
        if (!GameCatalog.IsKnown(game)) throw new InvalidOperationException("Unknown game.");
        return BuildTrackingConfigView(game, _tracking.Configs.GetRecord(game));
    }

    private TrackingGameConfigView BuildTrackingConfigView(string game, TrackingConfigRecord rec)
    {
        object? cfgObj = null;
        try
        {
            cfgObj = JsonSerializer.Deserialize<JsonElement>(string.IsNullOrWhiteSpace(rec.ConfigJson) ? "{}" : rec.ConfigJson, JsonOpts);
        }
        catch { }

        string? cfgFile = null;
        bool cfgExists = false;
        if (game == GameCatalog.Cs2 || game == GameCatalog.Dota2 || game == GameCatalog.RocketLeague)
        {
            var raw = ParseConfigObject(rec) is { } obj && obj["configPath"] is JsonNode node ? node.GetValue<string>() : string.Empty;
            cfgFile = ResolveTrackingCfgFile(game, raw, detectWhenEmpty: true);
            cfgExists = !string.IsNullOrWhiteSpace(cfgFile) && File.Exists(cfgFile);
        }

        return new TrackingGameConfigView
        {
            Game = game,
            Enabled = rec.Enabled,
            Config = cfgObj,
            HasSecret = !string.IsNullOrWhiteSpace(rec.SecretProtected),
            Status = _tracking.CurrentOverview.Games.FirstOrDefault(g => g.Game == game),
            ConfigFilePath = cfgFile,
            ConfigFileExists = cfgExists
        };
    }

    private static JsonObject? ParseConfigObject(TrackingConfigRecord rec)
    {
        try { return JsonNode.Parse(string.IsNullOrWhiteSpace(rec.ConfigJson) ? "{}" : rec.ConfigJson) as JsonObject; }
        catch { return null; }
    }

    private object SaveTrackingConfig(JsonObject? p)
    {
        var game = GetString(p, "game");
        if (!GameCatalog.IsKnown(game)) throw new InvalidOperationException("Unknown game.");

        var rec = _tracking.Configs.GetRecord(game);
        var cfg = ParseConfigObject(rec) ?? new JsonObject();
        var oldValorant = game == GameCatalog.Valorant ? Deserialize<ValorantTrackingConfig>(cfg) : null;

        // Merge the non-secret fields sent by the wizard (shallow, key by key).
        if (p?["config"] is JsonObject incoming)
        {
            foreach (var kv in incoming.ToList())
            {
                cfg[kv.Key] = kv.Value?.DeepClone();
            }
        }

        // Secret: encrypted with DPAPI, never logged and never echoed back.
        var clearSecret = GetBool(p, "clearSecret") ?? false;
        var secretPlain = GetStringOrNull(p, "secret");
        if (clearSecret) rec.SecretProtected = string.Empty;
        else if (!string.IsNullOrWhiteSpace(secretPlain)) rec.SecretProtected = SecretProtector.Protect(secretPlain.Trim());

        var wasEnabled = rec.Enabled;
        rec.Enabled = GetBool(p, "enabled") ?? rec.Enabled;
        var nowIso = DateTime.UtcNow.ToString("O");

        switch (game)
        {
            case GameCatalog.Fortnite:
            {
                var typed = Deserialize<FortniteTrackingConfig>(cfg);
                typed.TournamentParseOnly = GetBoolFrom(cfg, "tournamentParseOnly") ?? typed.TournamentParseOnly;
                cfg = JsonSerializer.SerializeToNode(typed, JsonOpts)!.AsObject();
                break;
            }
            case GameCatalog.Valorant:
            {
                var typed = Deserialize<ValorantTrackingConfig>(cfg);
                typed.RiotName = (GetStrFrom(cfg, "riotName") ?? typed.RiotName).Trim();
                typed.RiotTag = (GetStrFrom(cfg, "riotTag") ?? typed.RiotTag).Trim().TrimStart('#');
                typed.Affinity = NormalizeChoice(GetStrFrom(cfg, "affinity") ?? typed.Affinity, new[] { "na", "eu", "ap", "kr", "br", "latam" }, "eu");
                typed.Platform = NormalizeChoice(GetStrFrom(cfg, "platform") ?? typed.Platform, new[] { "pc", "console" }, "pc");
                var nameChanged = oldValorant != null &&
                    !(string.Equals(oldValorant.RiotName, typed.RiotName, StringComparison.OrdinalIgnoreCase) &&
                      string.Equals(oldValorant.RiotTag, typed.RiotTag, StringComparison.OrdinalIgnoreCase));
                if (nameChanged) typed.Puuid = string.Empty;
                if (string.IsNullOrWhiteSpace(typed.BaselineUtc)) typed.BaselineUtc = nowIso;
                cfg = JsonSerializer.SerializeToNode(typed, JsonOpts)!.AsObject();
                break;
            }
            case GameCatalog.Cs2:
            case GameCatalog.Dota2:
            {
                var token = GetStrFrom(cfg, "authToken") ?? string.Empty;
                if (string.IsNullOrWhiteSpace(token)) token = Guid.NewGuid().ToString("N");
                var rawPath = (GetStrFrom(cfg, "configPath") ?? string.Empty).Trim();
                var resolved = string.IsNullOrWhiteSpace(rawPath)
                    ? string.Empty
                    : (game == GameCatalog.Cs2 ? GameConfigService.ResolveCs2CfgFile(rawPath) : GameConfigService.ResolveDota2CfgFile(rawPath));
                var outCfg = new JsonObject { ["configPath"] = resolved, ["authToken"] = token };
                cfg = outCfg;
                break;
            }
            case GameCatalog.RocketLeague:
            {
                var typed = Deserialize<RocketLeagueTrackingConfig>(cfg);
                typed.PlayerName = (GetStrFrom(cfg, "playerName") ?? typed.PlayerName).Trim();
                var rlRaw = (GetStrFrom(cfg, "configPath") ?? typed.ConfigPath ?? string.Empty).Trim();
                typed.ConfigPath = string.IsNullOrWhiteSpace(rlRaw) ? string.Empty : GameConfigService.ResolveRlIniFile(rlRaw);
                cfg = JsonSerializer.SerializeToNode(typed, JsonOpts)!.AsObject();
                break;
            }
            case GameCatalog.Lol:
            {
                var typed = Deserialize<LolTrackingConfig>(cfg);
                if (string.IsNullOrWhiteSpace(typed.BaselineUtc)) typed.BaselineUtc = nowIso;
                cfg = JsonSerializer.SerializeToNode(typed, JsonOpts)!.AsObject();
                break;
            }
            case GameCatalog.Pubg:
            {
                var typed = Deserialize<PubgTrackingConfig>(cfg);
                var oldName = typed.PlayerName;
                typed.PlayerName = (GetStrFrom(cfg, "playerName") ?? typed.PlayerName).Trim();
                typed.Shard = NormalizeChoice(GetStrFrom(cfg, "shard") ?? typed.Shard, new[] { "steam", "kakao", "psn", "xbox" }, "steam");
                if (!string.Equals(oldName, typed.PlayerName, StringComparison.OrdinalIgnoreCase)) typed.PlayerId = string.Empty;
                if (string.IsNullOrWhiteSpace(typed.BaselineUtc)) typed.BaselineUtc = nowIso;
                cfg = JsonSerializer.SerializeToNode(typed, JsonOpts)!.AsObject();
                break;
            }
        }

        rec.ConfigJson = cfg.ToJsonString();
        _tracking.Configs.Save(rec);
        _tracking.OnConfigSaved(game);

        // Turning tracking off clears pending retries of this game (they would otherwise retry forever).
        if (wasEnabled && !rec.Enabled) _tracking.Store.DeletePendingForGame(game);

        return BuildTrackingConfigView(game, rec);
    }

    private static T Deserialize<T>(JsonObject cfg) where T : new()
    {
        try { return JsonSerializer.Deserialize<T>(cfg.ToJsonString(), JsonOpts) ?? new T(); }
        catch { return new T(); }
    }

    private static string NormalizeChoice(string? value, string[] allowed, string fallback)
    {
        var v = (value ?? string.Empty).Trim().ToLowerInvariant();
        return allowed.Contains(v) ? v : fallback;
    }

    private static string? GetStrFrom(JsonObject cfg, string key) =>
        cfg.TryGetPropertyValue(key, out var node) && node != null ? node.GetValue<string>() : null;

    private static bool? GetBoolFrom(JsonObject cfg, string key)
    {
        if (!cfg.TryGetPropertyValue(key, out var node) || node == null) return null;
        try { return node.GetValue<bool>(); } catch { return null; }
    }

    private async Task<TestResult> HandleTrackingTestAsync(JsonObject? p)
    {
        await Task.Yield();
        var game = GetString(p, "game");
        if (!GameCatalog.IsKnown(game)) return new TestResult { Ok = false, Message = "Unknown game." };

        var rec = _tracking.Configs.GetRecord(game);
        var cfg = ParseConfigObject(rec) ?? new JsonObject();
        if (p?["config"] is JsonObject incoming)
        {
            foreach (var kv in incoming.ToList()) cfg[kv.Key] = kv.Value?.DeepClone();
        }

        var secretPlain = GetStringOrNull(p, "secret");
        if (string.IsNullOrWhiteSpace(secretPlain)) secretPlain = SecretProtector.Unprotect(rec.SecretProtected);

        var temp = new TrackingConfigRecord
        {
            Game = game,
            Enabled = true,
            ConfigJson = cfg.ToJsonString(),
            SecretProtected = rec.SecretProtected
        };

        // For CS2 / Dota 2 / Rocket League, make sure the test sees the resolved config path (and a token for GSI games).
        if (game == GameCatalog.Cs2 || game == GameCatalog.Dota2 || game == GameCatalog.RocketLeague)
        {
            var raw = GetStrFrom(cfg, "configPath") ?? string.Empty;
            if (game == GameCatalog.RocketLeague)
            {
                cfg["configPath"] = ResolveTrackingCfgFile(game, raw, detectWhenEmpty: true);
            }
            else
            {
                var token = GetStrFrom(cfg, "authToken") ?? string.Empty;
                if (string.IsNullOrWhiteSpace(token)) token = rec.SecretProtected.Length > 0 ? SecretProtector.Unprotect(rec.SecretProtected) : string.Empty;
                if (string.IsNullOrWhiteSpace(token)) token = Guid.NewGuid().ToString("N");
                cfg["configPath"] = ResolveTrackingCfgFile(game, raw, detectWhenEmpty: true);
                cfg["authToken"] = token;
            }
            if (game != GameCatalog.RocketLeague && cfg["authToken"] == null)
                cfg["authToken"] = Guid.NewGuid().ToString("N");
            temp.ConfigJson = cfg.ToJsonString();
        }

        return await _tracking.TestAsync(game, temp, secretPlain ?? string.Empty).ConfigureAwait(false);
    }

    private object TrackingCfgAction(JsonObject? p)
    {
        var game = GetString(p, "game");
        var action = GetString(p, "action").ToLowerInvariant();
        if (game != GameCatalog.Cs2 && game != GameCatalog.Dota2 && game != GameCatalog.RocketLeague)
            throw new InvalidOperationException("This game does not use a config file.");

        var rec = _tracking.Configs.GetRecord(game);
        var cfg = ParseConfigObject(rec) ?? new JsonObject();
        var raw = (GetStrFrom(cfg, "configPath") ?? string.Empty).Trim();

        switch (action)
        {
            case "detect":
            {
                var detected = ResolveTrackingCfgFile(game, string.Empty, detectWhenEmpty: true);
                var folder = game == GameCatalog.RocketLeague ? GameConfigService.RlFolderFromIni(detected) : SafeDir(detected);
                return new { path = detected, exists = !string.IsNullOrWhiteSpace(detected) && File.Exists(detected), folder };
            }
            case "write":
            {
                if (string.IsNullOrWhiteSpace(raw)) throw new InvalidOperationException("Choose the game folder first, then save the setup.");
                var cfgFile = ResolveTrackingCfgFile(game, raw, detectWhenEmpty: false);
                if (game == GameCatalog.RocketLeague)
                {
                    // Merge into an existing ini so other user settings stay intact.
                    var existing = File.Exists(cfgFile) ? File.ReadAllText(cfgFile) : string.Empty;
                    GameConfigService.WriteCfgFile(cfgFile, GameConfigService.MergeRlIni(existing));
                }
                else
                {
                    var token = GetStrFrom(cfg, "authToken") ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(token)) throw new InvalidOperationException("Save the setup first (a local token is generated automatically).");
                    var content = game == GameCatalog.Cs2
                        ? GameConfigService.Cs2CfgContent(token, GameCatalog.Cs2GsiPort)
                        : GameConfigService.Dota2CfgContent(token, GameCatalog.Dota2GsiPort);
                    GameConfigService.WriteCfgFile(cfgFile, content);
                }
                _tracking.OnConfigSaved(game);
                return new { path = cfgFile, exists = true, written = true };
            }
            case "remove":
            {
                if (game == GameCatalog.RocketLeague)
                {
                    // Never delete the game's ini blindly: turn the NEXUS Stats API settings off instead.
                    if (string.IsNullOrWhiteSpace(raw)) return new { path = string.Empty, exists = false, removed = false };
                    var iniFile = ResolveTrackingCfgFile(game, raw, detectWhenEmpty: false);
                    if (!File.Exists(iniFile)) return new { path = iniFile, exists = false, removed = false };
                    var existing = File.ReadAllText(iniFile);
                    GameConfigService.WriteCfgFile(iniFile, GameConfigService.MergeRlIni(existing, enabled: false));
                    _tracking.OnConfigSaved(game);
                    return new { path = iniFile, exists = true, removed = true };
                }
                if (string.IsNullOrWhiteSpace(raw)) return new { path = string.Empty, exists = false, removed = false };
                var cfgFile = ResolveTrackingCfgFile(game, raw, detectWhenEmpty: false);
                var removed = GameConfigService.RemoveCfgFile(cfgFile);
                _tracking.OnConfigSaved(game);
                return new { path = cfgFile, exists = File.Exists(cfgFile), removed };
            }
            default:
                throw new InvalidOperationException($"Unknown config action: {action}");
        }
    }

    private static string ResolveTrackingCfgFile(string game, string raw, bool detectWhenEmpty)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            if (!detectWhenEmpty) return string.Empty;
            return game switch
            {
                GameCatalog.Cs2 => GameConfigService.DetectCs2CfgFile() ?? string.Empty,
                GameCatalog.Dota2 => GameConfigService.DetectDota2CfgFile() ?? string.Empty,
                GameCatalog.RocketLeague => GameConfigService.DetectRlIniFile() ?? string.Empty,
                _ => string.Empty
            };
        }
        return game switch
        {
            GameCatalog.Cs2 => GameConfigService.ResolveCs2CfgFile(raw),
            GameCatalog.Dota2 => GameConfigService.ResolveDota2CfgFile(raw),
            GameCatalog.RocketLeague => GameConfigService.ResolveRlIniFile(raw),
            _ => string.Empty
        };
    }

    private static string SafeDir(string path)
    {
        try { return string.IsNullOrWhiteSpace(path) ? string.Empty : Path.GetDirectoryName(path) ?? string.Empty; }
        catch { return string.Empty; }
    }

    private TrackedMatch? UpdateTrackedMatch(JsonObject? p)
    {
        var id = GetString(p, "id");
        var m = _tracking.Store.GetTrackedMatchById(id);
        if (m == null) return null;

        // Editing a stat marks the row as corrected. Favorite, notes and session changes do not.
        var statsChanged = false;
        if (p?.ContainsKey("sessionId") == true) m.SessionId = GetStringOrNull(p, "sessionId");
        if (p?.ContainsKey("mode") == true) { m.Mode = GetString(p, "mode").Trim(); statsChanged = true; }
        if (p?.ContainsKey("map") == true) { m.Map = GetString(p, "map").Trim(); statsChanged = true; }
        if (p?.ContainsKey("agent") == true) { m.Agent = GetString(p, "agent").Trim(); statsChanged = true; }
        if (p?.ContainsKey("kills") == true) { m.Kills = GetInt(p, "kills"); statsChanged = true; }
        if (p?.ContainsKey("deaths") == true) { m.Deaths = GetInt(p, "deaths"); statsChanged = true; }
        if (p?.ContainsKey("assists") == true) { m.Assists = GetInt(p, "assists"); statsChanged = true; }
        if (p?.ContainsKey("damage") == true) { m.Damage = GetInt(p, "damage"); statsChanged = true; }
        if (p?.ContainsKey("placement") == true) { m.Placement = GetInt(p, "placement"); statsChanged = true; }
        if (p?.ContainsKey("durationSeconds") == true) { m.DurationSeconds = GetInt(p, "durationSeconds"); statsChanged = true; }
        if (p?.ContainsKey("notes") == true) m.Notes = GetString(p, "notes");
        if (p?.ContainsKey("isFavorite") == true) m.IsFavorite = GetBool(p, "isFavorite") ?? false;
        if (p?.ContainsKey("win") == true)
        {
            if (p["win"] == null) m.Win = null;
            else m.Win = GetBool(p, "win");
            statsChanged = true;
        }
        if (statsChanged) m.Corrected = true;
        _tracking.Store.UpdateTrackedMatch(m);
        RecheckClipLinksAfterTimingChange();
        _tracking.RefreshOverview();
        return _tracking.Store.GetTrackedMatchById(id);
    }

    private object ExportTrackedCsv(JsonObject? p = null)
    {
        var explicitPath = GetStringOrNull(p, "path");
        if (!string.IsNullOrWhiteSpace(explicitPath)) return WriteTrackedCsv(explicitPath);
        return InvokeUi(() =>
        {
            var sfd = new SaveFileDialog
            {
                Title = "Export Tracked Matches to CSV",
                Filter = "CSV files (*.csv)|*.csv",
                FileName = $"NEXUS-tracked-matches-{DateTime.Now:yyyy-MM-dd}.csv"
            };
            if (sfd.ShowDialog(_window) != true) return (object)new { ok = false, cancelled = true };
            return WriteTrackedCsv(sfd.FileName);
        });
    }

    private object WriteTrackedCsv(string filePath)
    {
        var tracked = _tracking.Store.GetTrackedMatches(null, 5000);
        var sessionNames = _db.GetSessions().ToDictionary(s => s.Id, s => s.Name, StringComparer.OrdinalIgnoreCase);
        var sb = new StringBuilder();
        sb.AppendLine("DateUTC,Game,Session,Mode,Map,Agent,Result,Kills,Deaths,Assists,KD,Damage,Placement,Score,DurationSec,Favorite,Notes");
        foreach (var m in tracked)
        {
            string kd = m.Kills.HasValue && m.Deaths.HasValue
                ? (m.Deaths.Value == 0
                    ? m.Kills.Value.ToString("0.##", CultureInfo.InvariantCulture)
                    : (m.Kills.Value / (double)m.Deaths.Value).ToString("0.00", CultureInfo.InvariantCulture))
                : string.Empty;
            string result = m.Win == true ? "Win" : m.Win == false ? "Loss" : m.Placement.HasValue ? "#" + m.Placement.Value.ToString(CultureInfo.InvariantCulture) : string.Empty;
            string session = m.SessionId != null && sessionNames.TryGetValue(m.SessionId, out var sn) ? sn : string.Empty;
            sb.AppendLine(string.Join(",",
                Csv(m.StartedAtUtc), Csv(m.Game), Csv(session), Csv(m.Mode), Csv(m.Map), Csv(m.Agent), Csv(result),
                m.Kills?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                m.Deaths?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                m.Assists?.ToString(CultureInfo.InvariantCulture) ?? string.Empty, kd,
                m.Damage?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                m.Placement?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                m.Score?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                m.DurationSeconds?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                m.IsFavorite ? "Yes" : "No", Csv(m.Notes)));
        }
        File.WriteAllText(filePath, sb.ToString(), Encoding.UTF8);
        return new { ok = true, path = filePath, count = tracked.Count };
    }

    private object DeleteTrackedMatch(string id)
    {
        var undoId = _db.DeleteTrackedMatchWithUndo(id);
        _tracking.RefreshOverview();
        return new { ok = true, undoId };
    }

    private bool ClipsEnabled() => _settings.HasValidClipFolders();

    private object GetSettingsBundle() => new
    {
        settings = _settings.Current,
        customization = _customization.Load(),
        profile = _customization.LoadProfile(),
        dataDirectory = _db.DataDirectory,
        databasePath = _db.DatabasePath,
        demosFolderExists = Directory.Exists(_settings.Current.ReplaySourceFolder),
        clipsEnabled = ClipsEnabled(),
        backupDirectory = _dataSafety.BackupDirectory,
        defaultBackupDirectory = _dataSafety.DefaultBackupDirectory,
        rollback = UpdateInstaller.GetRollbackInfo(RollbackRoot),
        appVersion = UpdateService.CurrentVersion,
        releasesUrl = UpdateService.ReleasesPage
    };

    private object CompleteTour()
    {
        var current = _settings.Current;
        var json = JsonSerializer.Serialize(current, JsonOpts);
        var copy = JsonSerializer.Deserialize<AppSettings>(json, JsonOpts) ?? new AppSettings();
        copy.TourCompleted = true;
        var saved = _settings.Save(copy);
        return new { ok = true, settings = saved };
    }

    private object ListWallpapers()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "wwwroot", "assets", "wallpapers");
        if (!Directory.Exists(dir))
        {
            var devDir = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "assets", "wallpapers");
            if (Directory.Exists(devDir)) dir = devDir;
        }
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["aurora"] = "Aurora",
            ["ember"] = "Ember",
            ["ocean"] = "Deep Ocean",
            ["violet"] = "Nightfall",
            ["mint"] = "Mint Core",
            ["dusk"] = "Dusk",
            ["sakura"] = "Sakura",
            ["synthwave"] = "Synthwave",
            ["forest"] = "Forest"
        };
        var list = new List<object>();
        if (Directory.Exists(dir))
        {
            foreach (var file in Directory.GetFiles(dir, "*.svg").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                var id = Path.GetFileName(file);
                var key = Path.GetFileNameWithoutExtension(file);
                list.Add(new
                {
                    id = key,
                    name = names.TryGetValue(key, out var n) ? n : key,
                    path = file,
                    previewUrl = $"https://nexus-media.local/wallpaper?id={Uri.EscapeDataString(id)}"
                });
            }
        }
        return new { wallpapers = list };
    }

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
            ClipsFolderFound = clipsOn,
            Tracking = _tracking.CurrentOverview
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

        // Tracked matches in a tournament session earn points too (every game, not only archived replays).
        var tournamentById = tournaments.ToDictionary(t => t.Id, t => t, StringComparer.OrdinalIgnoreCase);
        var archivedHashesBySession = matches
            .Where(m => !string.IsNullOrEmpty(m.SessionId))
            .GroupBy(m => m.SessionId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => new HashSet<string>(g.Where(m => !string.IsNullOrWhiteSpace(m.FileHash)).Select(m => m.FileHash), StringComparer.OrdinalIgnoreCase),
                StringComparer.OrdinalIgnoreCase);
        var trackedBySession = _tracking.Store.GetTrackedMatches(null, 5000)
            .Where(tm => !string.IsNullOrEmpty(tm.SessionId))
            .GroupBy(tm => tm.SessionId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        foreach (var s in sessions)
        {
            double pts = ptsBySession.TryGetValue(s.Id, out var archivedPts) ? archivedPts : 0;
            if (!string.IsNullOrEmpty(s.TournamentId) &&
                tournamentById.TryGetValue(s.TournamentId, out var tournament) &&
                trackedBySession.TryGetValue(s.Id, out var tracked))
            {
                archivedHashesBySession.TryGetValue(s.Id, out var hashes);
                pts += tracked
                    .Where(tm => string.IsNullOrWhiteSpace(tm.ExternalId) || hashes == null || !hashes.Contains(tm.ExternalId))
                    .Sum(tm => TournamentService.CalculateTrackedMatchPoints(tm, tournament.Scoring));
            }
            s.TotalPoints = Math.Round(pts, 2);
        }
        return sessions;
    }

    private object? GetSessionDetail(string id)
    {
        var session = _db.GetSessionById(id);
        if (session == null) return null;
        var matches = GetMatches(id, null);
        // Fortnite replays keep a tracked copy of the same replay hash. Keep the archived row as the single source.
        var archivedHashes = new HashSet<string>(
            matches.Where(m => !string.IsNullOrWhiteSpace(m.FileHash)).Select(m => m.FileHash),
            StringComparer.OrdinalIgnoreCase);
        var tracked = _tracking.Store.GetTrackedMatches(null, 5000)
            .Where(m => string.Equals(m.SessionId, id, StringComparison.OrdinalIgnoreCase))
            .Where(m => string.IsNullOrWhiteSpace(m.ExternalId) || !archivedHashes.Contains(m.ExternalId))
            .ToList();
        // Keep detail points in line with the session list (archived + tracked tournament points).
        double points = matches.Sum(m => m.ComputedPoints);
        if (!string.IsNullOrWhiteSpace(session.TournamentId))
        {
            var tournament = _db.GetTournaments().FirstOrDefault(t => string.Equals(t.Id, session.TournamentId, StringComparison.OrdinalIgnoreCase));
            if (tournament != null) points += tracked.Sum(t => TournamentService.CalculateTrackedMatchPoints(t, tournament.Scoring));
        }
        session.TotalPoints = Math.Round(points, 2);
        List<ClipRecord> clips = new();
        try { clips = _clips.GetSessionClips(id, autoLink: _settings.Current.ClipAutoLink && ClipsEnabled()); } catch { }
        return new { session, matches, tracked, clips };
    }

    // ---------- Compare tab ----------

    private sealed class ComparisonData
    {
        public List<SessionRecord> Sessions { get; init; } = new();
        public List<ComparisonInputMatch> Matches { get; init; } = new();
    }

    private static DateTime ParseUtc(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return DateTime.MinValue;
        return DateTime.TryParse(value, CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var dt)
            ? dt
            : DateTime.MinValue;
    }

    private static SessionRecord? FindSessionForMatch(List<SessionRecord> sessions, string game, DateTime startedUtc)
    {
        if (startedUtc == DateTime.MinValue) return null;
        foreach (var s in sessions)
        {
            if (!string.Equals(s.Source, "auto", StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.IsNullOrWhiteSpace(s.Game) && !string.Equals(s.Game, game, StringComparison.OrdinalIgnoreCase)) continue;
            var start = ParseUtc(s.StartedAtUtc);
            if (start == DateTime.MinValue) continue;
            if (startedUtc < start.AddMinutes(-2)) continue;
            if (!string.IsNullOrWhiteSpace(s.EndedAtUtc))
            {
                var end = ParseUtc(s.EndedAtUtc);
                if (end != DateTime.MinValue && startedUtc > end.AddMinutes(2)) continue;
            }
            else if (startedUtc > DateTime.UtcNow.AddMinutes(5)) continue;
            return s;
        }
        return null;
    }

    private ComparisonData LoadComparisonData()
    {
        var sessions = _db.GetSessions();
        var byId = sessions.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
        var tracked = _tracking.Store.GetTrackedMatches(null, 5000);
        var archived = _db.GetMatches();
        var trackedHashes = new HashSet<string>(
            tracked.Where(m => !string.IsNullOrWhiteSpace(m.ExternalId)).Select(m => m.ExternalId),
            StringComparer.OrdinalIgnoreCase);

        var matches = new List<ComparisonInputMatch>();
        foreach (var m in tracked)
        {
            var dt = ParseUtc(m.StartedAtUtc);
            var sid = m.SessionId;
            // Matches saved shortly after a game closes (Valorant polling window, deferred replays)
            // have no session id yet; place them in the auto session that was open when they started.
            if (string.IsNullOrWhiteSpace(sid) || !byId.ContainsKey(sid))
                sid = FindSessionForMatch(sessions, m.Game, dt)?.Id;
            // Older LoL/Dota 2 saves stored CS/GPM in the generic score field; keep them as extras.
            var extra = m.Extra != null ? new Dictionary<string, double>(m.Extra) : new Dictionary<string, double>();
            var score = m.Score;
            if (string.Equals(m.Game, GameCatalog.Lol, StringComparison.OrdinalIgnoreCase))
            {
                if (!extra.ContainsKey("cs") && score.HasValue) extra["cs"] = score.Value;
                score = null;
            }
            else if (string.Equals(m.Game, GameCatalog.Dota2, StringComparison.OrdinalIgnoreCase))
            {
                if (!extra.ContainsKey("gpm") && score.HasValue) extra["gpm"] = score.Value;
                score = null;
            }
            matches.Add(new ComparisonInputMatch
            {
                Id = m.Id,
                Label = string.IsNullOrWhiteSpace(m.Label) ? GameStatsCalculator.Describe(m) : m.Label,
                Game = m.Game,
                SessionId = sid,
                StartedAtUtc = dt,
                Kills = m.Kills,
                Deaths = GameStatsCalculator.ResolveDeaths(m.Game, m.Deaths, m.Placement),
                Assists = m.Assists,
                Damage = m.Damage,
                Placement = m.Placement,
                Win = m.Win,
                Map = m.Map,
                Agent = m.Agent,
                Mode = m.Mode,
                Score = score,
                DurationSeconds = m.DurationSeconds,
                Extra = extra
            });
        }

        // Replay-archive sessions (manual Fortnite imports) have no tracked rows. Use their archived
        // matches when no tracked match has the same replay hash, so every session can be compared.
        foreach (var m in archived)
        {
            if (!string.IsNullOrWhiteSpace(m.FileHash) && trackedHashes.Contains(m.FileHash)) continue;
            byId.TryGetValue(m.SessionId ?? string.Empty, out var session);
            var game = session != null && !string.IsNullOrWhiteSpace(session.Game) ? session.Game : GameCatalog.Fortnite;
            matches.Add(new ComparisonInputMatch
            {
                Id = m.Id,
                Label = string.IsNullOrWhiteSpace(m.Label) ? "Replay" : m.Label,
                Game = game,
                SessionId = m.SessionId,
                StartedAtUtc = ParseUtc(m.RecordedAtUtc),
                Kills = m.Eliminations,
                Deaths = GameStatsCalculator.ResolveDeaths(game, null, m.Placement),
                Assists = m.Assists,
                Damage = m.DamageDealt,
                Placement = m.Placement,
                Win = null,
                Map = string.Empty,
                Agent = string.Empty,
                Mode = m.Mode,
                Score = null,
                DurationSeconds = m.DurationSeconds
            });
        }

        return new ComparisonData { Sessions = sessions, Matches = matches };
    }

    private object GetCompareOverview()
    {
        var data = LoadComparisonData();
        var sessions = data.Sessions;
        var bySession = data.Matches
            .Where(m => !string.IsNullOrWhiteSpace(m.SessionId))
            .GroupBy(m => m.SessionId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var sessionNames = sessions.ToDictionary(s => s.Id, s => s.Name, StringComparer.OrdinalIgnoreCase);

        var list = sessions.Select(s =>
        {
            bySession.TryGetValue(s.Id, out var sessionMatches);
            var metrics = ComparisonCalculator.Compute(sessionMatches ?? new List<ComparisonInputMatch>());
            return new
            {
                s.Id,
                s.Name,
                s.Game,
                s.StartedAtUtc,
                s.EndedAtUtc,
                s.Status,
                s.Source,
                trackedCount = metrics.Matches,
                stats = new
                {
                    matches = metrics.Matches,
                    wins = metrics.Wins,
                    losses = metrics.Losses,
                    decided = metrics.Decided,
                    winRate = metrics.WinRate,
                    kd = metrics.Kd,
                    kda = metrics.Kda,
                    kills = metrics.Kills,
                    deaths = metrics.Deaths,
                    assists = metrics.Assists,
                    damage = metrics.Damage,
                    score = metrics.Score,
                    placement = metrics.Placement
                }
            };
        }).Where(x => x.trackedCount > 0).ToList();

        var matches = data.Matches
            .OrderByDescending(m => m.StartedAtUtc)
            .Take(400)
            .Select(m => new
            {
                m.Id,
                m.Game,
                label = m.Label,
                startedAtUtc = m.StartedAtUtc,
                sessionId = m.SessionId,
                sessionName = m.SessionId != null && sessionNames.TryGetValue(m.SessionId, out var sn) ? sn : null
            }).ToList();
        return new { sessions = list, matches, totalTracked = data.Matches.Count };
    }

    private ComparisonResult RunComparison(JsonObject? p)
    {
        var data = LoadComparisonData();
        var byId = data.Matches
            .GroupBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var sessionLabels = data.Sessions.ToDictionary(s => s.Id, s => s.Name, StringComparer.OrdinalIgnoreCase);

        var a = ParseComparisonSide(p?["a"]?.AsObject());
        var b = ParseComparisonSide(p?["b"]?.AsObject());
        if (a.Type == "session") a.Label = a.SessionId != null && sessionLabels.TryGetValue(a.SessionId, out var an) ? an : "Session";
        if (b.Type == "session") b.Label = b.SessionId != null && sessionLabels.TryGetValue(b.SessionId, out var bn) ? bn : "Session";
        if (a.Type == "match")
            a.Label = a.MatchId != null && byId.TryGetValue(a.MatchId, out var am) ? am.Label : "Match";
        if (b.Type == "match")
            b.Label = b.MatchId != null && byId.TryGetValue(b.MatchId, out var bm) ? bm.Label : "Match";
        if (string.IsNullOrEmpty(a.Label)) a.Label = ComparisonCalculator.PresetLabel(a.Preset);
        if (string.IsNullOrEmpty(b.Label)) b.Label = ComparisonCalculator.PresetLabel(b.Preset);

        return ComparisonCalculator.Run(data.Matches, a, b, DateTime.UtcNow, GetStringOrNull(p, "game"));
    }

    private static ComparisonSide ParseComparisonSide(JsonObject? o)
    {
        var side = new ComparisonSide
        {
            Type = (GetStringOrNull(o, "type") ?? "period").ToLowerInvariant(),
            SessionId = GetStringOrNull(o, "sessionId"),
            MatchId = GetStringOrNull(o, "matchId"),
            Preset = (GetStringOrNull(o, "preset") ?? "30d").ToLowerInvariant()
        };
        if (side.Type != "session" && side.Type != "match") side.Type = "period";
        return side;
    }

    private SessionRecord StartSession(JsonObject? p)
    {
        var session = _watcher.StartSession(
            GetString(p, "name"),
            GetString(p, "mode"),
            GetStringOrNull(p, "tournamentId"),
            GetString(p, "notes"),
            GetStringOrNull(p, "game"));
        _tracking.OnSessionChanged();
        return session;
    }

    private SessionRecord? StopSession()
    {
        var stopped = _watcher.StopSession();
        _tracking.OnSessionChanged();
        if (stopped != null) QueueMirrorSync("session stop");
        return stopped;
    }

    private void QueueMirrorSync(string reason)
    {
        try
        {
            if (!_settings.Current.ReplayMirrorAutoSync) return;
            _ = Task.Run(() =>
            {
                try { Mirror.SyncAll(); }
                catch (Exception ex) { CrashLogger.Log("Replay mirror sync (" + reason + ")", ex); }
            });
        }
        catch { }
    }

    private SessionRecord? UpdateSession(JsonObject? p)
    {
        var id = GetString(p, "id");
        var existing = _db.GetSessionById(id);
        if (existing == null) return null;
        if (p?.ContainsKey("name") == true)
        {
            var nextName = GetString(p, "name").Trim();
            if (nextName.Length > 0) existing.Name = nextName;
        }
        if (p?.ContainsKey("mode") == true) existing.Mode = GetString(p, "mode");
        if (p?.ContainsKey("tournamentId") == true) existing.TournamentId = GetStringOrNull(p, "tournamentId");
        if (p?.ContainsKey("notes") == true) existing.Notes = GetString(p, "notes");
        _db.UpdateSession(existing);
        RecheckClipLinksAfterTimingChange();
        // Keep archived replay folder and file names in step with the session name.
        var renamed = _watcher.ReorganizeSessionArchive(id);
        var updated = _db.GetSessionById(id);
        if (updated != null)
        {
            updated.RenamedReplayCount = renamed;
            _watcher.SyncActiveSession(updated);
        }
        _tracking.RefreshOverview();
        return updated;
    }

    private object DeleteSession(string id)
    {
        if (_db.GetActiveSession()?.Id == id) _watcher.StopSession();
        var undoId = _db.DeleteSession(id);
        _tracking.OnSessionChanged();
        return new { ok = true, undoId };
    }

    private object OrganizeSessionArchive()
    {
        var result = _watcher.ReorganizeAllSessionArchives();
        _tracking.RefreshOverview();
        return new { ok = true, sessions = result.Sessions, files = result.Files };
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
        var imported = _watcher.ImportReplays(paths, GetStringOrNull(p, "sessionId"), GetStringOrNull(p, "sessionName"), out var duplicates);
        return new
        {
            importedCount = imported.Count,
            matches = imported,
            duplicateCount = duplicates.Count,
            duplicates,
            sessionId = imported.FirstOrDefault()?.SessionId,
            sessionName = imported.FirstOrDefault()?.SessionName
        };
    }

    private string RollbackRoot => Path.Combine(_db.DataDirectory, "updates", "rollback");

    private UpdateInstallResult StartRollbackUpdate()
    {
        var result = UpdateInstaller.StartRollback(RollbackRoot, logDirectory: Path.Combine(_db.DataDirectory, "logs"));
        if (result.Ok && result.Started && _requestQuit != null)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(1200).ConfigureAwait(false);
                try { _ = _window.Dispatcher.BeginInvoke(new Action(() => _requestQuit())); } catch { }
            });
        }
        return result;
    }

    private object RunAutoImport()
    {
        var r = _watcher.AutoImportNewReplays();
        QueueMirrorSync("auto import");
        return new { imported = r.Imported, sessionId = r.SessionId, sessionName = r.SessionName };
    }

    private object OpenSessionArchiveFolder(string id)
    {
        var session = _db.GetSessionById(id);
        if (session == null) throw new InvalidOperationException("Session was not found.");
        var folder = session.ArchivePath ?? string.Empty;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            throw new InvalidOperationException("The session archive folder was not found.");
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{folder}\"")
            {
                UseShellExecute = true
            });
        }
        catch { }
        return new { ok = true, path = folder };
    }

    private object? GetSessionRecap(string id)
    {
        var session = _db.GetSessionById(id);
        if (session == null) return null;
        var matches = GetMatches(id, null);
        var archivedHashes = new HashSet<string>(
            matches.Where(m => !string.IsNullOrWhiteSpace(m.FileHash)).Select(m => m.FileHash),
            StringComparer.OrdinalIgnoreCase);
        var tracked = _tracking.Store.GetTrackedMatches(null, 5000)
            .Where(m => string.Equals(m.SessionId, id, StringComparison.OrdinalIgnoreCase))
            .Where(m => string.IsNullOrWhiteSpace(m.ExternalId) || !archivedHashes.Contains(m.ExternalId))
            .ToList();

        int games = matches.Count + tracked.Count;
        int kills = 0, deaths = 0, assists = 0, wins = 0, losses = 0, playedSeconds = 0;
        var candidates = new List<(string Title, string Game, string Result, string Line, int Kills, int WinRank)>();

        foreach (var m in matches)
        {
            int k = m.Eliminations ?? 0;
            int? d = m.Deaths ?? (m.Placement.HasValue ? (m.Placement.Value == 1 ? 0 : 1) : null);
            int a = m.Assists ?? 0;
            kills += k; deaths += d ?? 0; assists += a; playedSeconds += m.DurationSeconds ?? 0;
            bool isWin = m.Placement == 1;
            if (isWin) wins++;
            else if (m.Placement.HasValue) losses++;
            var game = string.IsNullOrWhiteSpace(session.Game) ? "general" : session.Game;
            var result = m.Placement == 1 ? "Win" : m.Placement.HasValue ? $"#{m.Placement}" : "—";
            var titleBits = new List<string> { m.Label };
            if (!string.IsNullOrWhiteSpace(m.DropSpot)) titleBits.Add(m.DropSpot);
            candidates.Add((string.Join(" · ", titleBits), game, result, $"{k} K / {(d.HasValue ? d.Value.ToString() : "—")} D / {a} A", k, isWin ? 1 : 0));
        }
        foreach (var m in tracked)
        {
            int k = m.Kills ?? 0;
            int? d = m.Deaths ?? (m.Placement.HasValue ? (m.Placement.Value == 1 ? 0 : 1) : null);
            int a = m.Assists ?? 0;
            kills += k; deaths += d ?? 0; assists += a; playedSeconds += m.DurationSeconds ?? 0;
            bool decided = m.Win.HasValue || m.Placement.HasValue;
            bool isWin = m.Win == true || (!m.Win.HasValue && m.Placement == 1);
            if (isWin) wins++;
            else if (decided) losses++;
            var result = isWin ? "Win" : m.Win == false ? "Loss" : m.Placement.HasValue ? $"#{m.Placement}" : "—";
            var title = new[] { m.Map, m.Agent, m.Mode }.Where(x => !string.IsNullOrWhiteSpace(x)).DefaultIfEmpty("Match").FirstOrDefault()!;
            candidates.Add((title!, m.Game ?? "general", result, $"{k} K / {(d.HasValue ? d.Value.ToString() : "—")} D / {a} A", k, isWin ? 1 : 0));
        }
        var best = candidates.OrderByDescending(c => c.Kills).ThenByDescending(c => c.WinRank).FirstOrDefault();
        // Manual matches and data-only imports have no replay file; do not list them as missing replays.
        var replays = matches
            .Where(m => !string.IsNullOrWhiteSpace(m.ArchivedFilePath) || !string.IsNullOrWhiteSpace(m.OriginalFileName))
            .OrderBy(m => m.GameNumber).Select(m => new
        {
            label = m.Label,
            fileName = Path.GetFileName(m.ArchivedFilePath) ?? m.OriginalFileName,
            path = m.ArchivedFilePath,
            exists = !string.IsNullOrWhiteSpace(m.ArchivedFilePath) && File.Exists(m.ArchivedFilePath)
        }).ToList();
        List<ClipRecord> linkedClips = new();
        try { linkedClips = _clips.GetSessionClips(id, autoLink: _settings.Current.ClipAutoLink && ClipsEnabled()); } catch { }
        return new
        {
            session,
            totals = new
            {
                games,
                wins,
                losses,
                kills,
                deaths,
                assists,
                kd = deaths > 0 ? Math.Round((double)kills / deaths, 2) : (double?)null,
                playedSeconds
            },
            bestMatch = best == default ? null : new { best.Title, best.Game, best.Result, best.Line, best.Kills },
            replays,
            clips = linkedClips,
            archiveFolder = session.ArchivePath
        };
    }

    private object RelinkArchiveMatch(JsonObject? p)
    {
        var ok = _archiveHealth.Relink(GetString(p, "matchId"), GetString(p, "path"));
        if (ok) RecheckClipLinksAfterTimingChange();
        return new { ok };
    }

    private string? PickReplayFile()
    {
        return InvokeUi(() =>
        {
            var ofd = new OpenFileDialog
            {
                Title = "Find the moved replay file",
                Filter = "Replay files (*.replay)|*.replay|All files (*.*)|*.*"
            };
            return ofd.ShowDialog(_window) == true ? ofd.FileName : null;
        });
    }

    private object RemoveArchiveEntry(JsonObject? p)
    {
        var undoId = _archiveHealth.RemoveEntry(GetString(p, "matchId"));
        return new { ok = true, undoId };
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
        if (p?.ContainsKey("deaths") == true) m.Deaths = GetInt(p, "deaths");
        if (p?.ContainsKey("assists") == true) m.Assists = GetInt(p, "assists");
        if (p?.ContainsKey("damageDealt") == true) m.DamageDealt = GetInt(p, "damageDealt");
        if (p?.ContainsKey("damageTaken") == true) m.DamageTaken = GetInt(p, "damageTaken");
        if (p?.ContainsKey("durationSeconds") == true) m.DurationSeconds = GetInt(p, "durationSeconds");
        if (p?.ContainsKey("dropSpot") == true) m.DropSpot = GetString(p, "dropSpot");
        if (p?.ContainsKey("tags") == true) m.Tags = GetString(p, "tags");
        if (p?.ContainsKey("notes") == true) m.Notes = GetString(p, "notes");

        _db.UpdateMatchStats(m);
        RecheckClipLinksAfterTimingChange();
        var updated = _db.GetMatchById(id);
        if (updated != null)
        {
            _tournaments.ApplyPointsToMatches(new List<MatchRecord> { updated });
        }
        return updated;
    }

    private object DeleteMatch(string id)
    {
        var undoId = _db.DeleteMatch(id);
        return new { ok = true, undoId };
    }

    private object ExportMatchesCsv(JsonObject? p = null)
    {
        var explicitPath = GetStringOrNull(p, "path");
        if (!string.IsNullOrWhiteSpace(explicitPath)) return WriteMatchesCsv(explicitPath);
        return InvokeUi(() =>
        {
            var sfd = new SaveFileDialog
            {
                Title = "Export Match History to CSV",
                Filter = "CSV files (*.csv)|*.csv",
                FileName = $"NEXUS-matches-{DateTime.Now:yyyy-MM-dd}.csv"
            };
            if (sfd.ShowDialog(_window) != true) return (object)new { ok = false, cancelled = true };
            return WriteMatchesCsv(sfd.FileName);
        });
    }

    private object WriteMatchesCsv(string filePath)
    {
        var matches = GetMatches(null, null);
        var sb = new StringBuilder();
        sb.AppendLine("Label,Session,Tournament,RecordedAtUTC,Mode,Placement,Eliminations,Deaths,Assists,DamageDealt,DamageTaken,DurationSec,Points,DropSpot,Tags,Notes,OriginalFile");
        foreach (var m in matches)
        {
            sb.AppendLine(string.Join(",",
                Csv(m.Label), Csv(m.SessionName), Csv(m.TournamentName), Csv(m.RecordedAtUtc),
                Csv(m.Mode), m.Placement?.ToString() ?? "", m.Eliminations?.ToString() ?? "",
                m.Deaths?.ToString() ?? "", m.Assists?.ToString() ?? "", m.DamageDealt?.ToString() ?? "", m.DamageTaken?.ToString() ?? "",
                m.DurationSeconds?.ToString() ?? "", m.ComputedPoints.ToString("0.##"),
                Csv(m.DropSpot), Csv(m.Tags), Csv(m.Notes), Csv(m.OriginalFileName)));
        }
        File.WriteAllText(filePath, sb.ToString(), Encoding.UTF8);
        return new { ok = true, path = filePath, count = matches.Count };
    }

    private TournamentRecord SaveTournament(JsonObject? p)
    {
        if (p == null) throw new ArgumentException("Missing tournament payload.");
        var model = p.Deserialize<TournamentRecord>(JsonOpts) ?? throw new ArgumentException("Invalid tournament data.");
        return _tournaments.Save(model);
    }

    private object DeleteTournament(string id)
    {
        var undoId = _tournaments.Delete(id);
        return new { ok = true, undoId };
    }

    private object UpdateClip(JsonObject? p)
    {
        _clips.UpdateClip(
            GetString(p, "id"),
            GetStringOrNull(p, "matchId"),
            GetBool(p, "isFavorite") ?? false,
            GetString(p, "tags"),
            GetString(p, "notes"),
            GetBool(p, "unlink") ?? false);
        return _clips.GetClipById(GetString(p, "id")) ?? new object();
    }

    private object SetClipTime(JsonObject? p)
    {
        var id = GetString(p, "id");
        _clips.UpdateClipTime(id, GetStringOrNull(p, "recordedAtUtc"));
        return _clips.GetClipById(id) ?? new object();
    }

    private object StartClipScan()
    {
        if (!ClipsEnabled()) throw new InvalidOperationException("Choose a clips folder in Settings first.");
        return _clips.StartScanInBackground(_settings.Current.ClipAutoLink);
    }

    private object ApplyReplayTiming(JsonObject? p)
    {
        var ok = _replayTimings.ApplyHeaderTiming(GetString(p, "matchId"));
        if (ok) RecheckClipLinksAfterTimingChange();
        return new
        {
            ok,
            message = ok ? "Stored match time now uses the replay header." : "Replay header time and length could not be applied."
        };
    }

    private object DismissReplayTimingWarning(JsonObject? p)
    {
        var ok = _replayTimings.DismissWarning(GetString(p, "matchId"));
        return new { ok, message = ok ? "Timing warning dismissed." : "Match was not found." };
    }

    private void RecheckClipLinksAfterTimingChange()
    {
        try { _clips.RecheckAutomaticLinks(includeLegacy: false); } catch { }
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
        if (p["tourCompleted"] == null) updated.TourCompleted = _settings.Current.TourCompleted;
        if (p["autoUpdateCheck"] == null) updated.AutoUpdateCheck = _settings.Current.AutoUpdateCheck;
        if (p["skippedUpdateVersion"] == null) updated.SkippedUpdateVersion = _settings.Current.SkippedUpdateVersion;
        if (p["clipFolderCovers"] == null) updated.ClipFolderCovers = _settings.Current.ClipFolderCovers;
        var saved = _settings.Save(updated);
        _dataSafety.SetBackupDirectory(saved.BackupFolder);
        _watcher.Reconfigure();
        StartupService.Apply(saved.StartWithWindows);
        _tracking.OnSettingsChanged();
        RestartClipFolderWatcher();
        if (_settings.HasValidClipFolders())
        {
            _ = Task.Run(() => _clips.ScanAndRefresh(_settings.Current.ClipAutoLink));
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

    private object GetDataDiagnostics()
    {
        return new
        {
            database = _db.GetDiagnostics(),
            backups = _dataSafety.ListBackups(),
            backupDirectory = _dataSafety.BackupDirectory,
            defaultBackupDirectory = _dataSafety.DefaultBackupDirectory,
            maxBackups = DataSafetyService.MaxBackups,
            deleted = _db.ListDeleted(50),
            dataDirectory = _db.DataDirectory,
            databasePath = _db.DatabasePath,
            crashLog = new
            {
                path = CrashLogger.LogFilePath,
                directory = CrashLogger.LogDirectory,
                sizeBytes = CrashLogger.GetSizeBytes(),
                text = CrashLogger.ReadTail(200)
            }
        };
    }

    private object PickBackupFile()
    {
        return InvokeUi(() =>
        {
            var ofd = new OpenFileDialog
            {
                Title = "Import NEXUS Backup",
                Filter = "NEXUS database backup (*.db)|*.db|All files (*.*)|*.*"
            };
            if (ofd.ShowDialog(_window) != true) return (object)new { ok = false, cancelled = true };
            return _dataSafety.InspectBackupFile(ofd.FileName);
        });
    }

    private object RestoreBackup(JsonObject? p)
    {
        var path = GetString(p, "path");
        if (string.IsNullOrWhiteSpace(path)) throw new InvalidOperationException("Choose a backup to restore.");
        if (_db.GetActiveSession() != null)
        {
            try { _watcher.StopSession(); } catch { }
        }
        var result = _dataSafety.RestoreFromFile(path);
        try { _settings.Reload(); } catch { }
        try { _dataSafety.SetBackupDirectory(_settings.Current.BackupFolder); } catch { }
        try { _watcher.Reconfigure(); } catch { }
        try
        {
            foreach (var def in GameCatalog.All)
            {
                try { _tracking.OnConfigSaved(def.Id); } catch { }
            }
            _tracking.RefreshOverview();
        }
        catch { }
        return result;
    }

    private object RestoreDeleted(string id)
    {
        var result = _db.RestoreDeleted(id);
        if (result.Ok)
        {
            RecheckClipLinksAfterTimingChange();
            try { _tracking.RefreshOverview(); } catch { }
        }
        return result;
    }

    private object OpenDataFolder(string? which)
    {
        var dir = which switch
        {
            "logs" => CrashLogger.LogDirectory,
            "backups" => _dataSafety.BackupDirectory,
            "archive" => _settings.Current.ArchiveFolder,
            _ => _db.DataDirectory
        };
        Directory.CreateDirectory(dir);
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{dir}\"")
            {
                UseShellExecute = true
            });
        }
        catch { }
        return new { ok = true, path = dir };
    }

    private bool ClearCrashLog()
    {
        CrashLogger.Clear();
        return true;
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

    private string? PickImage(string? title = null)
    {
        return InvokeUi(() =>
        {
            var dialog = new OpenFileDialog
            {
                Title = string.IsNullOrWhiteSpace(title) ? "Choose background image" : title,
                Filter = "Images (*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif)|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif"
            };
            return dialog.ShowDialog(_window) == true ? dialog.FileName : null;
        });
    }

    private object SavePngBase64(string? data, string? defaultName)
    {
        var bytes = DecodeDataUrl(data, "image/png");
        if (bytes.Length == 0) throw new ArgumentException("Missing or invalid PNG data.");
        return InvokeUi(() =>
        {
            var sfd = new SaveFileDialog
            {
                Title = "Save PNG image",
                Filter = "PNG image (*.png)|*.png",
                FileName = string.IsNullOrWhiteSpace(defaultName) ? $"NEXUS-card-{DateTime.Now:yyyy-MM-dd}.png" : SafeName(defaultName!)
            };
            if (sfd.ShowDialog(_window) != true) return (object)new { ok = false, cancelled = true };
            File.WriteAllBytes(sfd.FileName, bytes);
            return new { ok = true, path = sfd.FileName };
        });
    }

    private object CopyPngBase64(string? data)
    {
        var bytes = DecodeDataUrl(data, "image/png");
        if (bytes.Length == 0) return new { ok = false, message = "Missing or invalid PNG data." };
        return InvokeUi(() =>
        {
            try
            {
                using var ms = new MemoryStream(bytes);
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = ms;
                image.EndInit();
                image.Freeze();
                Clipboard.SetImage(image);
                return (object)new { ok = true };
            }
            catch (Exception ex)
            {
                return new { ok = false, message = ex.Message };
            }
        });
    }

    private object SaveHtmlFile(string html, string? defaultName)
    {
        if (string.IsNullOrWhiteSpace(html)) throw new ArgumentException("Missing HTML content.");
        return InvokeUi(() =>
        {
            var sfd = new SaveFileDialog
            {
                Title = "Save standalone HTML page",
                Filter = "HTML page (*.html)|*.html",
                FileName = string.IsNullOrWhiteSpace(defaultName) ? "NEXUS-profile.html" : SafeName(defaultName!)
            };
            if (sfd.ShowDialog(_window) != true) return (object)new { ok = false, cancelled = true };
            File.WriteAllText(sfd.FileName, html, new UTF8Encoding(false));
            return new { ok = true, path = sfd.FileName };
        });
    }

    private string ReadImageAsDataUrl(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            throw new InvalidOperationException("Image file not found.");
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var mime = ext switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            ".bmp" => "image/bmp",
            ".gif" => "image/gif",
            _ => throw new InvalidOperationException("Choose a PNG, JPG, WEBP, BMP or GIF image.")
        };
        var info = new FileInfo(path);
        if (info.Length <= 0 || info.Length > 12 * 1024 * 1024)
            throw new InvalidOperationException("Choose an image smaller than 12 MB.");
        return $"data:{mime};base64,{Convert.ToBase64String(File.ReadAllBytes(path))}";
    }

    private static byte[] DecodeDataUrl(string? data, string mime)
    {
        if (string.IsNullOrWhiteSpace(data)) return Array.Empty<byte>();
        var comma = data.IndexOf(',');
        if (comma < 0) return Array.Empty<byte>();
        var header = data[..comma].ToLowerInvariant();
        if (!header.StartsWith($"data:{mime}", StringComparison.Ordinal) || !header.EndsWith(";base64", StringComparison.Ordinal))
            return Array.Empty<byte>();
        try { return Convert.FromBase64String(data[(comma + 1)..]); }
        catch { return Array.Empty<byte>(); }
    }

    private static string SafeName(string name)
    {
        var clean = Path.GetFileName(name);
        foreach (var c in Path.GetInvalidFileNameChars()) clean = clean.Replace(c, '_');
        if (string.IsNullOrWhiteSpace(clean)) clean = "NEXUS-export";
        return clean.Length > 80 ? clean[..80] : clean;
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
