using System.IO;
using Nexus.App.Services.Tracking;
using Nexus.App.Services.Tracking.Parsers;
using Xunit;

namespace Nexus.App.Tests;

public class ParserTests
{
    private static string Sample(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Samples", name));

    // ---------- Valorant (HenrikDev) ----------

    [Fact]
    public void Valorant_Account_IsParsed()
    {
        var info = ValorantParser.ParseAccount(Sample("valorant_account.json"));
        Assert.NotNull(info);
        Assert.Equal("TestPlayer", info!.Name);
        Assert.Equal("EUW", info.Tag);
        Assert.Equal("eu", info.Region);
        Assert.Equal("9f1b2c3d-1111-4222-8333-444455556666", info.Puuid);
    }

    [Fact]
    public void Valorant_Account_ErrorBody_ReturnsNull_AndMessage()
    {
        Assert.Null(ValorantParser.ParseAccount("{\"status\":400,\"errors\":[{\"message\":\"Invalid API key\"}]}"));
        Assert.Equal("Invalid API key", ValorantParser.ExtractErrorMessage("{\"status\":400,\"errors\":[{\"message\":\"Invalid API key\"}]}"));
    }

    [Fact]
    public void Valorant_Match_IsParsed_For_Player_Only()
    {
        var json = Sample("valorant_match.json");
        var m = ValorantParser.ParseMatch(json, "9f1b2c3d-1111-4222-8333-444455556666", "TestPlayer", "EUW");
        Assert.NotNull(m);
        Assert.Equal("valorant", m!.Game);
        Assert.Equal("a1b2c3d4-0001-4000-8000-aaaaaaaaaaaa", m.ExternalId);
        Assert.Equal("Competitive", m.Mode);
        Assert.Equal("Ascent", m.Map);
        Assert.Equal("Jett", m.Agent);
        Assert.Equal(24, m.Kills);
        Assert.Equal(12, m.Deaths);
        Assert.Equal(5, m.Assists);
        Assert.Equal(3560, m.Damage);
        Assert.True(m.Win);
        Assert.Null(m.Placement); // no placement in competitive queue
        Assert.Equal(2013, m.DurationSeconds);
        Assert.Equal(9, m.Extra["headshots"]);
        Assert.Equal(30, m.Extra["bodyshots"]);
        Assert.Equal(3, m.Extra["legshots"]);
        Assert.Equal(1880, m.Extra["damageTaken"]);
        Assert.Equal(13, m.Extra["roundsWon"]);
        Assert.Equal(7, m.Extra["roundsLost"]);
        Assert.Equal(new DateTime(2026, 12, 30, 19, 5, 0, DateTimeKind.Utc), DateTime.Parse(m.StartedAtUtc).ToUniversalTime());
        Assert.Equal(new DateTime(2026, 12, 30, 19, 38, 33, DateTimeKind.Utc), DateTime.Parse(m.EndedAtUtc!).ToUniversalTime());
        Assert.True(ValorantParser.IsCompleted(json));
        Assert.Equal("a1b2c3d4-0001-4000-8000-aaaaaaaaaaaa", ValorantParser.GetMatchId(json));
        Assert.NotNull(ValorantParser.GetStartedAt(json));
    }

    [Fact]
    public void Valorant_Match_Without_Player_ReturnsNull()
    {
        var json = Sample("valorant_match.json");
        Assert.Null(ValorantParser.ParseMatch(json, "unknown-puuid", "Someone", "ELSE"));
    }

    // ---------- CS2 GSI ----------

    [Fact]
    public void Cs2_Live_Payload_IsParsed()
    {
        var p = Cs2GsiParser.Parse(Sample("cs2_live.json"));
        Assert.NotNull(p);
        Assert.Equal("test-token", p!.AuthToken);
        Assert.Equal("de_mirage", p.MapName);
        Assert.Equal("competitive", p.MapMode);
        Assert.Equal("live", p.Phase);
        Assert.Equal(4, p.CtScore);
        Assert.Equal(1, p.TScore);
        Assert.Equal("CT", p.PlayerTeam);
        Assert.Equal("TestPlayer", p.PlayerName);
        Assert.Equal(7, p.Kills);
        Assert.Equal(2, p.Deaths);
        Assert.Equal(2, p.Assists);
        Assert.Equal(520, p.Score);
    }

    [Fact]
    public void Cs2_GameOver_Payload_IsParsed()
    {
        var p = Cs2GsiParser.Parse(Sample("cs2_gameover.json"));
        Assert.NotNull(p);
        Assert.Equal("gameover", p!.Phase);
        Assert.Equal(13, p.CtScore);
        Assert.Equal(9, p.TScore);
        Assert.Equal(21, p.Kills);
        Assert.Equal(12, p.Deaths);
        Assert.Equal(4, p.Mvps);
    }

    [Fact]
    public void Cs2_InvalidJson_ReturnsNull()
    {
        Assert.Null(Cs2GsiParser.Parse("not json"));
        Assert.Null(Cs2GsiParser.Parse("[]"));
    }

    // ---------- Dota 2 GSI ----------

    [Fact]
    public void Dota_InProgress_Payload_IsParsed()
    {
        var p = Dota2GsiParser.Parse(Sample("dota2_inprogress.json"));
        Assert.NotNull(p);
        Assert.Equal(570, p!.AppId);
        Assert.Equal("test-token", p.AuthToken);
        Assert.Equal("7912345678", p.MatchId);
        Assert.Equal("DOTA_GAMERULES_STATE_GAME_IN_PROGRESS", p.GameState);
        Assert.Equal("none", p.WinTeam);
        Assert.Equal(1194, p.ClockTime);
        Assert.Equal("TestPlayer", p.PlayerName);
        Assert.Equal("radiant", p.TeamName);
        Assert.Equal(6, p.Kills);
        Assert.Equal(3, p.Deaths);
        Assert.Equal(11, p.Assists);
        Assert.Equal("Invoker", Dota2GsiParser.HeroDisplayName(p.HeroName));
        Assert.Null(p.HeroDamage);
        Assert.Equal(142, p.LastHits);
        Assert.Equal(9, p.Denies);
        Assert.Equal(12800, p.NetWorth);
    }

    [Fact]
    public void Dota_PostGame_Payload_IsParsed_With_HeroDamage()
    {
        var p = Dota2GsiParser.Parse(Sample("dota2_postgame.json"));
        Assert.NotNull(p);
        Assert.Equal("DOTA_GAMERULES_STATE_POST_GAME", p!.GameState);
        Assert.Equal("radiant", p.WinTeam);
        Assert.Equal(2194, p.ClockTime);
        Assert.Equal(32450, p.HeroDamage);
        Assert.Equal(12, p.Kills);
        Assert.Equal(5, p.Deaths);
        Assert.Equal(18, p.Assists);
        Assert.Equal(260, p.LastHits);
        Assert.Equal(14, p.Denies);
        Assert.Equal(560, p.Gpm);
        Assert.Equal(690, p.Xpm);
        Assert.Equal(25, p.HeroLevel);
    }

    [Fact]
    public void Dota_HeroDisplayName_StripsPrefix()
    {
        Assert.Equal("Invoker", Dota2GsiParser.HeroDisplayName("npc_dota_hero_invoker"));
        Assert.Equal("Queenofpain", Dota2GsiParser.HeroDisplayName("npc_dota_hero_queenofpain"));
        Assert.Equal(string.Empty, Dota2GsiParser.HeroDisplayName(""));
    }

    // ---------- League of Legends Live Client Data ----------

    [Fact]
    public void Lol_AllGameData_IsParsed_For_Active_Player()
    {
        var json = Sample("lol_allgamedata.json");
        var p = LolLiveParser.Parse(json, null);
        Assert.NotNull(p);
        Assert.Equal("Annie", p!.Champion);
        Assert.Equal("ORDER", p.Team);
        Assert.Equal(9, p.Kills);
        Assert.Equal(4, p.Deaths);
        Assert.Equal(7, p.Assists);
        Assert.Equal(182, p.CreepScore);
        Assert.Equal("CLASSIC", p.GameMode);
        Assert.Equal(1890.4, p.GameTime, 3);
        Assert.True(p.GameEnded);
        Assert.True(p.Win);
        Assert.True(p.Level.HasValue && p.Level.Value == 14);
        Assert.Equal("TestPlayer", LolLiveParser.GetActiveSummonerName(json));
    }

    [Fact]
    public void Lol_AllGameData_CanPick_Another_Player()
    {
        var p = LolLiveParser.Parse(Sample("lol_allgamedata.json"), "EnemyTop");
        Assert.NotNull(p);
        Assert.Equal("Garen", p!.Champion);
        Assert.Equal(3, p.Kills);
        Assert.Equal(6, p.Deaths);
        Assert.Equal("CHAOS", p.Team);
    }

    [Fact]
    public void Lol_Payload_Provides_No_Damage()
    {
        // The Live Client Data API does not provide player damage; the parser must not invent it.
        Assert.DoesNotContain(typeof(LolPayload).GetProperties(), prop => prop.Name.Contains("Damage", StringComparison.OrdinalIgnoreCase));
    }

    // ---------- PUBG ----------

    [Fact]
    public void Pubg_Player_Seasons_And_MatchList_AreParsed()
    {
        var player = PubgParser.ParsePlayer(Sample("pubg_player.json"), "fallback");
        Assert.NotNull(player);
        Assert.Equal("account.5f0a1b2c3d4e5f60718293a4", player!.Id);
        Assert.Equal("TestPlayer", player.Name);

        Assert.Equal("division.bro.official.pc-2018-36", PubgParser.ParseCurrentSeasonId(Sample("pubg_seasons.json")));

        var ids = PubgParser.ParseSeasonMatchIds(Sample("pubg_season_matches.json"));
        Assert.Equal(2, ids.Count);
        Assert.Equal("9c8b7a6d5e4f3a2b1c0d9e8f", ids[0]);
    }

    [Fact]
    public void Pubg_Match_IsParsed_For_Player()
    {
        var json = Sample("pubg_match.json");
        var m = PubgParser.ParseMatch(json, "account.5f0a1b2c3d4e5f60718293a4", "TestPlayer");
        Assert.NotNull(m);
        Assert.Equal("pubg", m!.Game);
        Assert.Equal("9c8b7a6d5e4f3a2b1c0d9e8f", m.ExternalId);
        Assert.Equal("squad-fpp", m.Mode);
        Assert.Equal("Baltic_Main", m.Map);
        Assert.Equal(6, m.Kills);
        Assert.Equal(1, m.Deaths); // loss = one death (derived from placement)
        Assert.Equal(2, m.Assists);
        Assert.Equal(746, m.Damage); // 745.6 rounded
        Assert.Equal(3, m.Placement);
        Assert.False(m.Win);
        Assert.Equal(1812, m.DurationSeconds);
        Assert.Equal(new DateTime(2026, 12, 30, 21, 12, 0, DateTimeKind.Utc), DateTime.Parse(m.EndedAtUtc!).ToUniversalTime());
        Assert.Equal(new DateTime(2026, 12, 30, 20, 41, 48, DateTimeKind.Utc), DateTime.Parse(m.StartedAtUtc).ToUniversalTime());
        Assert.Equal("official", PubgParser.ParseMatchType(json));
        Assert.Equal(3, m.Extra["dbnos"]);
        Assert.Equal(2, m.Extra["headshotKills"]);
        Assert.Equal(2, m.Extra["killStreaks"]);
        Assert.Equal(82.5, m.Extra["longestKill"]);
        Assert.Equal(3, m.Extra["killPlace"]);
        Assert.Equal(5, m.Extra["boosts"]);
        Assert.Equal(6, m.Extra["heals"]);
        Assert.Equal(1, m.Extra["revives"]);
        Assert.Equal(14, m.Extra["weaponsAcquired"]);
        Assert.Equal(7500.7, m.Extra["distance"], 1);
        Assert.Equal(1760, m.Extra["timeSurvived"]);

        var win = PubgParser.ParseMatch(json.Replace("\"winPlace\": 3", "\"winPlace\": 1"), "account.5f0a1b2c3d4e5f60718293a4", "TestPlayer");
        Assert.NotNull(win);
        Assert.Equal(0, win!.Deaths);
        Assert.True(win.Win);
    }

    [Fact]
    public void Pubg_Match_Without_Player_ReturnsNull()
    {
        Assert.Null(PubgParser.ParseMatch(Sample("pubg_match.json"), "account.nope", "NotInMatch"));
    }

    // ---------- Fortnite worker result ----------

    [Fact]
    public void Fortnite_Worker_Result_IsParsed()
    {
        var r = FortniteResultParser.Parse("noise line\n" + Sample("fortnite_worker.json") + "\n");
        Assert.NotNull(r);
        Assert.True(r!.Ok);
        Assert.Equal("events", r.Mode);
        Assert.Equal(4, r.Kills);
        Assert.Equal(2, r.Deaths);
        Assert.Equal(1, r.Assists);
        Assert.Equal(812, r.Damage);
        Assert.Equal(5, r.Placement);
        Assert.False(r.Won);
        Assert.Equal(31.5, r.Accuracy);
        Assert.Equal(100, r.TotalPlayers);
    }

    [Fact]
    public void Fortnite_Worker_Error_Result_IsParsed()
    {
        var r = FortniteResultParser.Parse("{\"ok\":false,\"mode\":\"normal\",\"error\":\"InvalidDataException: bad replay\"}");
        Assert.NotNull(r);
        Assert.False(r!.Ok);
        Assert.Equal("InvalidDataException: bad replay", r.Error);
        Assert.Null(FortniteResultParser.Parse("no json here"));
    }

    [Fact]
    public void GameCatalog_HasOneEntryPerGame_InBuildOrder()
    {
        var ids = GameCatalog.All.Select(g => g.Id).ToArray();
        Assert.Equal(new[] { "fortnite", "valorant", "cs2", "lol", "dota2", "pubg", "rocketleague" }, ids);
        Assert.Equal(7, GameCatalog.All.Select(g => g.ProcessNames.Length > 0).Count(x => x));
    }
}
