using Nexus.App.Models;

namespace Nexus.App.Services;

public sealed class TournamentService
{
    private readonly DatabaseService _db;

    public TournamentService(DatabaseService db)
    {
        _db = db;
    }

    public List<TournamentRecord> GetAllWithStats()
    {
        var tournaments = _db.GetTournaments();
        var matches = _db.GetMatches();
        var byTournament = matches
            .Where(m => !string.IsNullOrEmpty(m.TournamentId))
            .GroupBy(m => m.TournamentId!)
            .ToDictionary(g => g.Key, g => g.ToList());

        foreach (var t in tournaments)
        {
            if (byTournament.TryGetValue(t.Id, out var tMatches))
            {
                ComputeTournamentMetrics(t, tMatches);
            }
        }

        return tournaments;
    }

    public TournamentRecord? GetWithStats(string id)
    {
        var t = _db.GetTournamentById(id);
        if (t == null) return null;
        var matches = _db.GetMatches(tournamentId: id);
        ComputeTournamentMetrics(t, matches);
        return t;
    }

    public void ApplyPointsToMatches(List<MatchRecord> matches, List<TournamentRecord>? preloadedTournaments = null)
    {
        var dict = (preloadedTournaments ?? _db.GetTournaments()).ToDictionary(t => t.Id, t => t);
        foreach (var m in matches)
        {
            if (!string.IsNullOrEmpty(m.TournamentId) && dict.TryGetValue(m.TournamentId, out var t))
            {
                m.ComputedPoints = CalculateMatchPoints(m, t.Scoring);
            }
            else
            {
                m.ComputedPoints = 0;
            }
        }
    }

    public static double CalculateMatchPoints(MatchRecord match, TournamentScoringConfig scoring)
    {
        double total = 0;

        if (match.Eliminations.HasValue && match.Eliminations.Value > 0)
        {
            double elimPts = match.Eliminations.Value * scoring.PointsPerElimination;
            if (scoring.MaxEliminationPoints.HasValue)
            {
                elimPts = Math.Min(elimPts, scoring.MaxEliminationPoints.Value);
            }
            total += elimPts;
        }

        if (match.Placement.HasValue && scoring.PlacementThresholds != null)
        {
            // Cumulative threshold model (standard Fortnite scoring):
            // Earn points for every threshold where placement <= threshold.Placement
            foreach (var rule in scoring.PlacementThresholds)
            {
                if (match.Placement.Value <= rule.Placement)
                {
                    total += rule.Points;
                }
            }
        }

        return Math.Round(total, 2);
    }

    private static void ComputeTournamentMetrics(TournamentRecord t, List<MatchRecord> matches)
    {
        t.MatchCount = matches.Count;
        t.TotalPoints = 0;
        t.TotalElims = 0;
        t.Wins = 0;
        var placements = new List<int>();

        var ordered = matches.OrderBy(m => m.RecordedAtUtc).Take(t.Scoring.MaxGames > 0 ? t.Scoring.MaxGames : int.MaxValue).ToList();
        foreach (var m in ordered)
        {
            t.TotalPoints += CalculateMatchPoints(m, t.Scoring);
            if (m.Eliminations.HasValue) t.TotalElims += m.Eliminations.Value;
            if (m.Placement.HasValue)
            {
                placements.Add(m.Placement.Value);
                if (m.Placement.Value == 1) t.Wins++;
            }
        }

        t.TotalPoints = Math.Round(t.TotalPoints, 2);
        if (ordered.Count > 0) t.AvgPoints = Math.Round(t.TotalPoints / ordered.Count, 2);
        if (placements.Count > 0) t.AvgPlacement = Math.Round(placements.Average(), 1);
    }

    public TournamentRecord Save(TournamentRecord t)
    {
        if (string.IsNullOrWhiteSpace(t.Id)) t.Id = Guid.NewGuid().ToString("N");
        if (string.IsNullOrWhiteSpace(t.CreatedAtUtc)) t.CreatedAtUtc = DateTime.UtcNow.ToString("O");
        if (string.IsNullOrWhiteSpace(t.EventDate)) t.EventDate = DateTime.UtcNow.ToString("yyyy-MM-dd");
        t.Scoring ??= new TournamentScoringConfig();
        t.Scoring.PlacementThresholds = (t.Scoring.PlacementThresholds ?? new List<PlacementPointRule>())
            .Where(r => r.Placement >= 1 && r.Placement <= 100 && r.Points >= 0)
            .OrderByDescending(r => r.Placement)
            .ToList();

        _db.UpsertTournament(t);
        return GetWithStats(t.Id) ?? t;
    }

    public string? Delete(string id) => _db.DeleteTournament(id);
}
