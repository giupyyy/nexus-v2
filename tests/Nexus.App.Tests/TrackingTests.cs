using System.Text;
using System.Text.Json;
using Nexus.App.Models;
using Nexus.App.Services;
using Nexus.App.Services.Tracking;
using Nexus.App.Services.Tracking.Parsers;
using Xunit;

namespace Nexus.App.Tests;

public class TrackingTests
{
    // ---------- Rocket League official Stats API parser ----------

    private static string Envelope(string ev, string dataJson) =>
        "{\"Event\":\"" + ev + "\",\"Data\":" + JsonSerializer.Serialize(dataJson) + "}";

    [Fact]
    public void RlStats_Framer_Splits_Concatenated_And_Fragmented_Objects()
    {
        var obj1 = Envelope("MatchCreated", "{\"MatchGuid\":\"GUID1\"}");
        var obj2 = Envelope("MatchEnded", "{\"MatchGuid\":\"GUID1\",\"WinnerTeamNum\":1}");
        var stream = obj1 + obj2;

        var buffer = new StringBuilder();
        // Feed one character at a time to simulate TCP fragmentation.
        var got = new List<string>();
        foreach (var ch in stream)
        {
            buffer.Append(ch);
            foreach (var raw in RlStatsParser.DrainObjects(buffer)) got.Add(raw);
        }
        Assert.Equal(2, got.Count);
        Assert.Equal(obj1, got[0]);
        Assert.Equal(obj2, got[1]);
        Assert.Equal(0, buffer.Length);

        // Sticky packets: two objects in one read.
        buffer.Append(obj1).Append(obj2);
        Assert.Equal(2, RlStatsParser.DrainObjects(buffer).Count);
    }

    [Fact]
    public void RlStats_Framer_Handles_Braces_And_Escapes_Inside_Strings()
    {
        var obj = Envelope("UpdateState", "{\"MatchGuid\":\"A{B}\",\"Note\":\"quote \\\" } still string\"}");
        var buffer = new StringBuilder(obj + "{\"Event\":\"MatchEnded\"");
        var drained = RlStatsParser.DrainObjects(buffer);
        Assert.Single(drained);
        var ev = RlStatsParser.ParseEvent(drained[0]);
        Assert.NotNull(ev);
        Assert.Equal("UpdateState", ev!.EventName);
        Assert.Equal("A{B}", ev.Data.GetProperty("MatchGuid").GetString());
        // Incomplete second object stays in the buffer.
        Assert.Equal("{\"Event\":\"MatchEnded\"", buffer.ToString());
    }

    [Fact]
    public void RlStats_ParseEvent_Accepts_Data_As_String_Or_Object()
    {
        var asString = RlStatsParser.ParseEvent(Envelope("MatchEnded", "{\"MatchGuid\":\"G1\",\"WinnerTeamNum\":0}"));
        Assert.NotNull(asString);
        Assert.Equal(0, asString!.Data.GetProperty("WinnerTeamNum").GetInt32());

        var rawObj = "{\"Event\":\"MatchEnded\",\"Data\":{\"MatchGuid\":\"G2\",\"WinnerTeamNum\":1}}";
        var asObject = RlStatsParser.ParseEvent(rawObj);
        Assert.NotNull(asObject);
        Assert.Equal("G2", asObject!.Data.GetProperty("MatchGuid").GetString());
        Assert.Equal(1, asObject.Data.GetProperty("WinnerTeamNum").GetInt32());

        Assert.Null(RlStatsParser.ParseEvent("not json"));
        Assert.Null(RlStatsParser.ParseEvent("{\"Data\":{\"x\":1}}"));
    }

    [Fact]
    public void RlStats_Playlist_And_Arena_Names()
    {
        Assert.Equal("Ranked Doubles 2v2", RlStatsParser.PlaylistName(11));
        Assert.Equal("Ranked Standard 3v3", RlStatsParser.PlaylistName(12));
        Assert.Equal("Rumble", RlStatsParser.PlaylistName(13));
        Assert.Equal("Playlist 99", RlStatsParser.PlaylistName(99));
        Assert.Equal(string.Empty, RlStatsParser.PlaylistName(0));

        Assert.Equal("Stadium", RlStatsParser.ArenaName("Stadium_P"));
        Assert.Equal("Park Night", RlStatsParser.ArenaName("Park_Night_P"));
        Assert.Equal("Utopia Stadium", RlStatsParser.ArenaName("UtopiaStadium_P"));
        Assert.Equal("Neo Tokyo", RlStatsParser.ArenaName("NeoTokyo_P"));
        Assert.Equal(string.Empty, RlStatsParser.ArenaName(""));
    }

    // ---------- Rocket League ini helpers ----------

    [Fact]
    public void RlIni_Merge_Creates_Section_With_Port_And_SendRate()
    {
        var content = GameConfigService.MergeRlIni(string.Empty);
        Assert.Contains("[TAGame.MatchStatsExporter_TA]", content);
        Assert.Contains("Port=49123", content);
        Assert.Contains("PacketSendRate=5", content);
        Assert.True(RlIniConfiguredFromText(content));

        var disabled = GameConfigService.MergeRlIni(content, enabled: false);
        Assert.Contains("PacketSendRate=0", disabled);
        Assert.False(RlIniConfiguredFromText(disabled));
    }

    private static bool RlIniConfiguredFromText(string content)
    {
        var file = Path.Combine(Path.GetTempPath(), "nexus-test-" + Guid.NewGuid().ToString("N") + ".ini");
        try
        {
            File.WriteAllText(file, content);
            return GameConfigService.RlIniConfigured(file);
        }
        finally
        {
            try { File.Delete(file); } catch { }
        }
    }

    [Fact]
    public void RlIni_Merge_Keeps_Other_Sections_And_Updates_Existing_Keys()
    {
        var existing = "[OtherSection]\r\nFoo=Bar\r\n\r\n[TAGame.MatchStatsExporter_TA]\r\nPacketSendRate=60\r\nPort=50000\r\nCustom=1\r\n\r\n[Third]\r\nX=Y\r\n";
        var merged = GameConfigService.MergeRlIni(existing);
        Assert.Contains("Foo=Bar", merged);
        Assert.Contains("[OtherSection]", merged);
        Assert.Contains("Custom=1", merged);
        Assert.Contains("[Third]", merged);
        Assert.Contains("X=Y", merged);
        Assert.Contains("PacketSendRate=5", merged);
        Assert.Contains("Port=49123", merged);
        Assert.Contains("WebPort=49124", merged);
        Assert.DoesNotContain("Port=50000", merged);
        Assert.DoesNotContain("PacketSendRate=60", merged);
        // Keys stay inside our section (before [Third]).
        var idxThird = merged.IndexOf("[Third]", StringComparison.Ordinal);
        var idxPort = merged.IndexOf("Port=49123", StringComparison.Ordinal);
        Assert.True(idxPort < idxThird);
    }

    [Fact]
    public void RlIni_Resolve_Finds_Config_File_From_Root_Or_Config_Folder()
    {
        var root = Path.Combine(Path.GetTempPath(), "nexus-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var cfgDir = Path.Combine(root, "TAGame", "Config");
            Directory.CreateDirectory(cfgDir);
            var expected = Path.Combine(cfgDir, "TAStatsAPI.ini");

            Assert.Equal(expected, GameConfigService.ResolveRlIniFile(root));
            Assert.Equal(expected, GameConfigService.ResolveRlIniFile(cfgDir));
            Assert.Equal(expected, GameConfigService.ResolveRlIniFile(expected));

            // An existing DefaultStatsAPI.ini is reused instead of creating a second file.
            var def = Path.Combine(cfgDir, "DefaultStatsAPI.ini");
            File.WriteAllText(def, "[TAGame.MatchStatsExporter_TA]\nPort=49123\nPacketSendRate=5\n");
            Assert.Equal(def, GameConfigService.ResolveRlIniFile(root));
            Assert.True(GameConfigService.RlIniConfigured(def));

            // Reading the real file: port must be ours and rate must be > 0.
            File.WriteAllText(def, "[TAGame.MatchStatsExporter_TA]\nPort=49123\nPacketSendRate=0\n");
            Assert.False(GameConfigService.RlIniConfigured(def));
            File.WriteAllText(def, "[Other]\nPort=49123\nPacketSendRate=5\n");
            Assert.False(GameConfigService.RlIniConfigured(def));
            Assert.False(GameConfigService.RlIniConfigured(Path.Combine(cfgDir, "missing.ini")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    // ---------- History sync surface ----------

    [Fact]
    public void Only_Api_Backed_Games_Advertise_History_Sync()
    {
        using var host = new TestHost();
        var overview = host.Tracking.CurrentOverview;
        var byGame = overview.Games.ToDictionary(g => g.Game);
        Assert.True(byGame[GameCatalog.Valorant].SupportsHistorySync);
        Assert.True(byGame[GameCatalog.Pubg].SupportsHistorySync);
        Assert.False(byGame[GameCatalog.Fortnite].SupportsHistorySync);
        Assert.False(byGame[GameCatalog.Cs2].SupportsHistorySync);
        Assert.False(byGame[GameCatalog.Lol].SupportsHistorySync);
        Assert.False(byGame[GameCatalog.Dota2].SupportsHistorySync);
        Assert.False(byGame[GameCatalog.RocketLeague].SupportsHistorySync);
    }

    [Fact]
    public async Task History_Sync_For_Unsupported_Game_Returns_Clear_Error()
    {
        using var host = new TestHost();
        var result = await host.Tracking.SyncHistoryAsync(GameCatalog.RocketLeague);
        Assert.False(result.Ok);
        Assert.Contains("no history API", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task History_Sync_Without_Setup_Asks_For_Setup()
    {
        using var host = new TestHost();
        var valorant = await host.Tracking.SyncHistoryAsync(GameCatalog.Valorant);
        Assert.False(valorant.Ok);
        Assert.Contains("setup", valorant.Message, StringComparison.OrdinalIgnoreCase);
        var pubg = await host.Tracking.SyncHistoryAsync(GameCatalog.Pubg);
        Assert.False(pubg.Ok);
        Assert.Contains("setup", pubg.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RocketLeague_Capabilities_And_Describe()
    {
        var caps = GameStatsCalculator.CapabilitiesFor(GameCatalog.RocketLeague);
        Assert.False(caps.ProvidesDeaths);
        Assert.False(caps.ProvidesDamage);
        Assert.False(caps.ProvidesPlacement);
        Assert.True(caps.ProvidesWin);

        var summary = GameStatsCalculator.Compute(GameCatalog.RocketLeague, new[]
        {
            new TrackedMatch { Game = GameCatalog.RocketLeague, ExternalId = "rl-1", Kills = 2, Assists = 1, Win = true, Map = "Stadium", Mode = "Ranked Doubles 2v2", StartedAtUtc = "2026-12-01T10:00:00.0000000Z" },
            new TrackedMatch { Game = GameCatalog.RocketLeague, ExternalId = "rl-2", Kills = 0, Assists = 2, Win = false, Map = "Stadium", Mode = "Ranked Doubles 2v2", StartedAtUtc = "2026-12-01T10:10:00.0000000Z" }
        });
        Assert.Equal(2, summary.Matches);
        Assert.Equal(1, summary.Wins);
        Assert.Equal(1, summary.Losses);
        Assert.Equal(50.0, summary.WinRate);
        Assert.Equal(1.0, summary.AvgKills);
        Assert.Null(summary.Kd); // no deaths in Rocket League
        Assert.Null(summary.AvgDeaths);
        Assert.Equal("Rocket League · Stadium (Win / 2 K / 1 A)", summary.BestMatchLabel);
    }

    [Fact]
    public void Settings_Default_To_Session_Mode_And_Keep_The_Track_All_Switch()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nexus-settings-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var db = new DatabaseService(dir);
            var settings = new SettingsService(db);
            Assert.False(settings.Current.TrackAllGamesWhenEnabled);
            Assert.Equal("Standard", settings.Current.DefaultGameMode);

            var copy = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings.Current))!;
            copy.TrackAllGamesWhenEnabled = true;
            settings.Save(copy);

            var reloaded = new SettingsService(db);
            Assert.True(reloaded.Current.TrackAllGamesWhenEnabled);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void ReplayWatcher_StartSession_Stores_The_Chosen_Game_Or_General()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nexus-watcher-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var watcher = (ReplayWatcherService?)null;
        try
        {
            var db = new DatabaseService(dir);
            var settings = new SettingsService(db);
            var s = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings.Current))!;
            s.ReplaySourceFolder = "";
            s.ArchiveFolder = Path.Combine(dir, "Replays");
            settings.Save(s);
            var tournaments = new TournamentService(db);
            watcher = new ReplayWatcherService(db, settings, tournaments);

            var general = watcher.StartSession("Any game session", "Standard", null, "", null);
            Assert.Equal(string.Empty, general.Game);
            Assert.Contains("General", general.ArchivePath);

            var valo = watcher.StartSession("Valo session", "Competitive", null, "", "valorant");
            Assert.Equal("valorant", valo.Game);
            Assert.Contains("Valorant", valo.ArchivePath);
            Assert.Equal("completed", db.GetSessionById(general.Id)!.Status);

            watcher.StopSession();
            Assert.Equal("completed", db.GetSessionById(valo.Id)!.Status);
        }
        finally
        {
            try { watcher?.Dispose(); } catch { }
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void Replay_Files_Are_Renamed_After_Session_And_On_Rename()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nexus-watcher-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var watcher = (ReplayWatcherService?)null;
        try
        {
            var db = new DatabaseService(dir);
            var settings = new SettingsService(db);
            var s = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings.Current))!;
            s.ReplaySourceFolder = "";
            s.ArchiveFolder = Path.Combine(dir, "Replays");
            settings.Save(s);
            watcher = new ReplayWatcherService(db, settings, new TournamentService(db));

            var session = watcher.StartSession("Friday Ranked", "Competitive", null, "", "valorant");
            Directory.CreateDirectory(session.ArchivePath);
            var oldFile = Path.Combine(session.ArchivePath, "Game 01 - source.replay");
            File.WriteAllBytes(oldFile, new byte[] { 1, 2, 3, 4 });
            var now = DateTime.UtcNow.ToString("O");
            db.InsertMatch(new MatchRecord
            {
                Id = "m-rename",
                SessionId = session.Id,
                GameNumber = 1,
                Label = "Game 1",
                OriginalFileName = "source.replay",
                OriginalFilePath = Path.Combine(dir, "source.replay"),
                ArchivedFilePath = oldFile,
                FileHash = "rename-hash",
                FileSizeBytes = 4,
                RecordedAtUtc = now,
                CreatedAtUtc = now
            });

            // Stopping the session renames the archived replay after the session.
            var stopped = watcher.StopSession()!;
            var stoppedPath = Path.Combine(session.ArchivePath, "Friday Ranked - Game 01.replay");
            Assert.True(File.Exists(stoppedPath));
            Assert.False(File.Exists(oldFile));
            Assert.Equal(stoppedPath, db.GetMatchById("m-rename")!.ArchivedFilePath);
            Assert.Equal(1, stopped.RenamedReplayCount);

            // Renaming the session also renames its archive folder and replay files.
            var stored = db.GetSessionById(session.Id)!;
            stored.Name = "Ranked: Night / Finals?";
            db.UpdateSession(stored);
            var renamedCount = watcher.ReorganizeSessionArchive(session.Id);
            var updatedSession = db.GetSessionById(session.Id)!;
            var updatedMatch = db.GetMatchById("m-rename")!;
            Assert.Equal(1, renamedCount);
            Assert.True(Directory.Exists(updatedSession.ArchivePath));
            Assert.NotEqual(session.ArchivePath, updatedSession.ArchivePath);
            Assert.Contains("Ranked_ Night _ Finals_", updatedSession.ArchivePath);
            Assert.Equal("Ranked_ Night _ Finals_ - Game 01.replay", Path.GetFileName(updatedMatch.ArchivedFilePath));
            Assert.True(File.Exists(updatedMatch.ArchivedFilePath));
            Assert.Equal(updatedSession.ArchivePath, Path.GetDirectoryName(updatedMatch.ArchivedFilePath));

            // Imported replays are named after their imported session right away.
            var importSource = Path.Combine(dir, "import-me.replay");
            File.WriteAllBytes(importSource, new byte[] { 9, 8, 7, 6, 5 });
            var imported = watcher.ImportReplays(new List<string> { importSource });
            Assert.Single(imported);
            var importName = Path.GetFileName(imported[0].ArchivedFilePath);
            Assert.StartsWith("Imported ", importName);
            Assert.EndsWith(" - Game 01.replay", importName);
            Assert.True(File.Exists(imported[0].ArchivedFilePath));
        }
        finally
        {
            try { watcher?.Dispose(); } catch { }
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void Organize_All_Sessions_Renames_Old_Replay_Files_And_Skips_Active_Session()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nexus-watcher-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var watcher = (ReplayWatcherService?)null;
        try
        {
            var db = new DatabaseService(dir);
            var settings = new SettingsService(db);
            var s = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings.Current))!;
            s.ReplaySourceFolder = "";
            var root = Path.Combine(dir, "Replays");
            s.ArchiveFolder = root;
            settings.Save(s);
            watcher = new ReplayWatcherService(db, settings, new TournamentService(db));
            var now = DateTime.UtcNow.ToString("O");

            var oldDir = Path.Combine(root, "General", "2026-12-30_10-00-00_Old Session");
            Directory.CreateDirectory(oldDir);
            var oldFile = Path.Combine(oldDir, "Game 01 - old.replay");
            File.WriteAllBytes(oldFile, new byte[] { 1, 2, 3 });
            db.InsertSession(new SessionRecord
            {
                Id = "s-old", Name = "Old Session Renamed", Mode = "Competitive", StartedAtUtc = now,
                Status = "completed", ArchivePath = oldDir, Notes = "", Game = "valorant", Source = "manual"
            });
            db.InsertMatch(new MatchRecord
            {
                Id = "m-old", SessionId = "s-old", GameNumber = 1, Label = "Game 1", OriginalFileName = "old.replay",
                ArchivedFilePath = oldFile, FileHash = "org-h1", FileSizeBytes = 3, RecordedAtUtc = now, CreatedAtUtc = now
            });

            var activeDir = Path.Combine(root, "General", "2026-12-30_11-00-00_Active One");
            Directory.CreateDirectory(activeDir);
            var activeFile = Path.Combine(activeDir, "Game 01 - active.replay");
            File.WriteAllBytes(activeFile, new byte[] { 4, 5, 6 });
            db.InsertSession(new SessionRecord
            {
                Id = "s-active", Name = "Active One Renamed", Mode = "Competitive", StartedAtUtc = now,
                Status = "active", ArchivePath = activeDir, Notes = "", Game = "", Source = "manual"
            });
            db.InsertMatch(new MatchRecord
            {
                Id = "m-active", SessionId = "s-active", GameNumber = 1, Label = "Game 1", OriginalFileName = "active.replay",
                ArchivedFilePath = activeFile, FileHash = "org-h2", FileSizeBytes = 3, RecordedAtUtc = now, CreatedAtUtc = now
            });

            var result = watcher.ReorganizeAllSessionArchives();
            Assert.Equal(1, result.Sessions);
            Assert.Equal(1, result.Files);

            var updatedSession = db.GetSessionById("s-old")!;
            var updatedMatch = db.GetMatchById("m-old")!;
            Assert.Contains("Valorant", updatedSession.ArchivePath);
            Assert.EndsWith("_Old Session Renamed", updatedSession.ArchivePath);
            Assert.Equal(Path.Combine(updatedSession.ArchivePath, "Old Session Renamed - Game 01.replay"), updatedMatch.ArchivedFilePath);
            Assert.True(File.Exists(updatedMatch.ArchivedFilePath));
            Assert.False(File.Exists(oldFile));

            // The active session keeps its working names until it ends.
            Assert.True(File.Exists(activeFile));
            Assert.Equal(activeDir, db.GetSessionById("s-active")!.ArchivePath);
            Assert.Equal(activeFile, db.GetMatchById("m-active")!.ArchivedFilePath);

            var again = watcher.ReorganizeAllSessionArchives();
            Assert.Equal(0, again.Sessions);
            Assert.Equal(0, again.Files);
        }
        finally
        {
            try { watcher?.Dispose(); } catch { }
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private sealed class TestHost : IDisposable
    {
        private readonly string _dir;
        public AutoTrackingService Tracking { get; }

        public TestHost()
        {
            _dir = Path.Combine(Path.GetTempPath(), "nexus-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            var db = new DatabaseService(_dir);
            var settings = new SettingsService(db);
            var tournaments = new TournamentService(db);
            var watcher = new ReplayWatcherService(db, settings, tournaments);
            Tracking = new AutoTrackingService(db, settings, watcher);
            Tracking.Start();
        }

        public void Dispose()
        {
            try { Tracking.Dispose(); } catch { }
            try { Directory.Delete(_dir, true); } catch { }
        }
    }
}
