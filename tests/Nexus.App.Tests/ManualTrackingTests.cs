using System.IO;
using Nexus.App.Services;
using Xunit;

namespace Nexus.App.Tests;

public class ManualTrackingTests : IDisposable
{
    private readonly string _dir;

    public ManualTrackingTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "nexus-manual-tracking-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void Create_New_Session_And_Match_For_Unsupported_Game()
    {
        var db = new DatabaseService(Path.Combine(_dir, "data"));
        var settings = new SettingsService(db);
        var service = new ManualTrackingService(db, settings);

        var result = service.Create(new ManualMatchRequest
        {
            SessionName = "Apex Night",
            Game = "Apex Legends",
            Label = "Ranked Match",
            Map = "World's Edge",
            Agent = "Wraith",
            Placement = 3,
            Eliminations = 5,
            Deaths = 2,
            Assists = 1,
            DamageDealt = 1400,
            DurationMinutes = 18,
            Notes = "Clutch endgame",
            Tags = "ranked, clutch, ranked"
        });

        Assert.True(result.Ok);
        Assert.False(string.IsNullOrWhiteSpace(result.SessionId));
        Assert.NotNull(result.Session);
        Assert.NotNull(result.Match);
        Assert.Equal("Apex Night", result.Session!.Name);
        Assert.Equal("apex", result.Session.Game);
        Assert.Equal("completed", result.Session.Status);
        Assert.Equal("manual", result.Session.Source);
        Assert.Equal(1, result.Session.MatchCount);

        var match = result.Match!;
        Assert.Equal(result.SessionId, match.SessionId);
        Assert.Equal(1, match.GameNumber);
        Assert.Equal("Ranked Match", match.Label);
        Assert.Equal("World's Edge", match.DropSpot);
        Assert.Equal("Wraith", match.Mode);
        Assert.Equal(3, match.Placement);
        Assert.Equal(5, match.Eliminations);
        Assert.Equal(2, match.Deaths);
        Assert.Equal(1, match.Assists);
        Assert.Equal(1400, match.DamageDealt);
        Assert.Equal(18 * 60, match.DurationSeconds);
        Assert.Equal("ranked, clutch", match.Tags);
        Assert.Equal("Clutch endgame", match.Notes);
        Assert.StartsWith("manual-", match.FileHash);
        Assert.Equal(string.Empty, match.ArchivedFilePath);
        Assert.True(match.StatsComplete);
        Assert.NotNull(db.GetSessionById(result.SessionId));
        Assert.NotNull(db.GetMatchById(match.Id));
    }

    [Fact]
    public void Adding_To_Existing_Session_Increments_Game_Number_And_Default_Label()
    {
        var db = new DatabaseService(Path.Combine(_dir, "data"));
        var settings = new SettingsService(db);
        var service = new ManualTrackingService(db, settings);
        var first = service.Create(new ManualMatchRequest
        {
            SessionName = "Overwatch Night",
            Game = "Overwatch 2",
            Label = "Control",
            Placement = 2
        });
        Assert.Equal("overwatch2", first.Session!.Game);

        var second = service.Create(new ManualMatchRequest
        {
            SessionId = first.SessionId,
            Game = "overwatch2",
            Placement = 1,
            Eliminations = 12,
            Deaths = 4
        });
        Assert.True(second.Ok);
        Assert.Equal(first.SessionId, second.SessionId);
        Assert.Equal(2, second.Match!.GameNumber);
        Assert.Equal("Manual Match 2", second.Match.Label);
        Assert.Equal(1, second.Match.Placement);
        Assert.Equal(2, second.Session!.MatchCount);
        Assert.Equal(1, second.Session.Wins);

        var third = service.Create(new ManualMatchRequest
        {
            SessionId = first.SessionId,
            Game = "Overwatch 2",
            Win = true
        });
        Assert.Equal(3, third.Match!.GameNumber);
        Assert.Equal(1, third.Match.Placement);
    }

    [Fact]
    public void Custom_Game_Name_Is_Sanitized_And_Marvel_Rivals_Maps_To_Stable_Id()
    {
        var db = new DatabaseService(Path.Combine(_dir, "data"));
        var service = new ManualTrackingService(db, new SettingsService(db));

        var custom = service.Create(new ManualMatchRequest
        {
            SessionName = "Custom Night",
            Game = "Rocket Arena!!",
            Win = true
        });
        Assert.Equal("rocket-arena", custom.Session!.Game);
        Assert.Equal(1, custom.Match!.Placement);

        var rivals = service.Create(new ManualMatchRequest
        {
            SessionName = "Rivals Night",
            Game = "Marvel Rivals"
        });
        Assert.Equal("marvel_rivals", rivals.Session!.Game);
    }

    [Fact]
    public void Create_Validates_Required_Fields_And_Negative_Stats()
    {
        var db = new DatabaseService(Path.Combine(_dir, "data"));
        var service = new ManualTrackingService(db, new SettingsService(db));

        Assert.Throws<InvalidOperationException>(() => service.Create(new ManualMatchRequest { SessionName = "No Game" }));
        Assert.Throws<InvalidOperationException>(() => service.Create(new ManualMatchRequest { Game = "apex" }));
        Assert.Throws<InvalidOperationException>(() => service.Create(new ManualMatchRequest { Game = "apex", SessionName = " " }));
        Assert.Throws<InvalidOperationException>(() => service.Create(new ManualMatchRequest { Game = "apex", SessionName = "Bad Stats", Eliminations = -1 }));
        Assert.Throws<InvalidOperationException>(() => service.Create(new ManualMatchRequest { Game = "apex", SessionName = "Bad Stats", Deaths = -2 }));
        Assert.Throws<InvalidOperationException>(() => service.Create(new ManualMatchRequest { Game = "apex", SessionName = "Bad Stats", Placement = 0 }));
        Assert.Throws<InvalidOperationException>(() => service.Create(new ManualMatchRequest { Game = "apex", SessionName = "Bad Stats", DurationMinutes = 24 * 60 + 1 }));
        Assert.Throws<InvalidOperationException>(() => service.Create(new ManualMatchRequest { Game = "apex", SessionName = "Bad Stats", Win = true, Placement = 2 }));
        Assert.Throws<InvalidOperationException>(() => service.Create(new ManualMatchRequest { Game = "apex", SessionId = "missing-session" }));
    }

    [Fact]
    public void Supported_Manual_Games_List_Contains_The_Unsupported_Games_And_Custom_Option()
    {
        var games = ManualTrackingService.GetSupportedGames();
        Assert.Contains(games, g => g.Id == "apex" && g.Name == "Apex Legends" && !g.Custom);
        Assert.Contains(games, g => g.Id == "overwatch2" && g.Name == "Overwatch 2" && !g.Custom);
        Assert.Contains(games, g => g.Id == "marvel_rivals" && g.Name == "Marvel Rivals" && !g.Custom);
        Assert.Contains(games, g => g.Custom);
    }
}
