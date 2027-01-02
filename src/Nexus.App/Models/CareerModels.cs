namespace Nexus.App.Models;

/// <summary>Career totals, records, weekly goal progress, activity and achievements for one player.</summary>
public sealed class CareerStats
{
    public int TotalMatches { get; set; }
    public int Wins { get; set; }
    public int Losses { get; set; }
    public int Decided { get; set; }
    public double? WinRate { get; set; }
    public int TotalElims { get; set; }
    public long TotalDurationSeconds { get; set; }
    // Positive = current win streak, negative = current loss streak, 0 = no decided matches.
    public int CurrentStreak { get; set; }
    public int BestWinStreak { get; set; }
    public int ActiveDays { get; set; }
    public int CurrentDayStreak { get; set; }
    public int BestDayMatches { get; set; }
    public string BestDayDate { get; set; } = string.Empty;
    public string? TopGame { get; set; }
    // Weekly goals (0 = off) and the current week (Monday 00:00 UTC) progress.
    public int WeeklyMatchGoal { get; set; }
    public int WeeklyWinGoal { get; set; }
    public int WeekMatches { get; set; }
    public int WeekWins { get; set; }
    public List<CareerGameStat> Games { get; set; } = new();
    public CareerRecord? MostElims { get; set; }
    public CareerRecord? BestKd { get; set; }
    // Last 112 UTC days (oldest first), one entry per day, for the activity heatmap.
    public List<CareerDay> Activity { get; set; } = new();
    public List<CareerAchievement> Achievements { get; set; } = new();
}

public sealed class CareerGameStat
{
    public string Game { get; set; } = string.Empty;
    public int Matches { get; set; }
    public int Wins { get; set; }
    public double? WinRate { get; set; }
}

public sealed class CareerRecord
{
    public string Label { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string Game { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
    public string AtUtc { get; set; } = string.Empty;
}

public sealed class CareerDay
{
    public string Date { get; set; } = string.Empty;
    public int Matches { get; set; }
    public int Wins { get; set; }
}

public sealed class CareerAchievement
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Icon { get; set; } = "trophy";
    public bool Unlocked { get; set; }
    public int Progress { get; set; }
    public int Target { get; set; }
}
