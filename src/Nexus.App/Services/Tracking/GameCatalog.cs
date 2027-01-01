using Nexus.App.Models;

namespace Nexus.App.Services.Tracking;

public sealed record GameDefinition(
    string Id,
    string Name,
    string ShortName,
    string[] ProcessNames,
    string Source,
    bool NeedsApiKey,
    string KeyPageUrl,
    string KeyPageLabel);

/// <summary>One place that describes every supported game. Order = build & display order.</summary>
public static class GameCatalog
{
    public const string Fortnite = "fortnite";
    public const string Valorant = "valorant";
    public const string Cs2 = "cs2";
    public const string Lol = "lol";
    public const string Dota2 = "dota2";
    public const string Pubg = "pubg";
    public const string RocketLeague = "rocketleague";

    public const int Cs2GsiPort = 36541;
    public const int Dota2GsiPort = 36542;
    public const int RlStatsPort = 49123;

    public static readonly GameDefinition[] All =
    {
        new(Fortnite, "Fortnite", "FN",
            new[] { "FortniteClient-Win64-Shipping", "FortniteClient-Win64-Shipping_EAC", "FortniteClient-Win64-Shipping_EAC-E", "FortniteLauncher" },
            "New .replay files (FortniteReplayReader, copy, separate process)", false, string.Empty, string.Empty),
        new(Valorant, "Valorant", "VAL",
            new[] { "VALORANT-Win64-Shipping" },
            "HenrikDev API (unofficial)", true, "https://docs.henrikdev.xyz/authentication", "Open HenrikDev API docs"),
        new(Cs2, "Counter-Strike 2", "CS2",
            new[] { "cs2" },
            "Official Game State Integration (local)", false, string.Empty, string.Empty),
        new(Lol, "League of Legends", "LOL",
            new[] { "League of Legends" },
            "Official Live Client Data API (local)", false, string.Empty, string.Empty),
        new(Dota2, "Dota 2", "DOTA",
            new[] { "dota2" },
            "Official Game State Integration (local)", false, string.Empty, string.Empty),
        new(Pubg, "PUBG: Battlegrounds", "PUBG",
            new[] { "TslGame", "TslGame_BE" },
            "Official PUBG API", true, "https://developer.pubg.com", "Open PUBG developer portal"),
        new(RocketLeague, "Rocket League", "RL",
            new[] { "RocketLeague" },
            "Official Rocket League Stats API (local)", false, string.Empty, string.Empty)
    };

    public static GameDefinition? Get(string id) =>
        All.FirstOrDefault(g => string.Equals(g.Id, id, StringComparison.OrdinalIgnoreCase));

    public static bool IsKnown(string id) => Get(id) != null;
}
