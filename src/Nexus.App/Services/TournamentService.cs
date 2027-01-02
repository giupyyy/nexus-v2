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
        var sessions = _db.GetSessions();
        var matches = _db.GetMatches();

        foreach (var t in tournaments)
        {
            var linkedSessions = sessions
                .Where(s => string.Equals(s.TournamentId, t.Id, StringComparison.OrdinalIgnoreCase))
                .ToList();
            ComputeTournamentMetrics(t, linkedSessions, matches);
        }

        return tournaments;
    }

    public TournamentRecord? GetWithStats(string id)
    {
        var t = _db.GetTournamentById(id);
        if (t == null) return null;
        var linkedSessions = _db.GetSessions()
            .Where(s => string.Equals(s.TournamentId, id, StringComparison.OrdinalIgnoreCase))
            .ToList();
        ComputeTournamentMetrics(t, linkedSessions, _db.GetMatches());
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
            // Cumulative threshold model (placement ladder scoring):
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

    private static void ComputeTournamentMetrics(TournamentRecord t, List<SessionRecord> sessions, List<MatchRecord> allMatches)
    {
        var linkedSessionIds = new HashSet<string>(sessions.Select(s => s.Id), StringComparer.OrdinalIgnoreCase);
        // Archived matches linked directly to the tournament or through one of its sessions.
        var relevantMatches = allMatches
            .Where(m => string.Equals(m.TournamentId, t.Id, StringComparison.OrdinalIgnoreCase) ||
                        (!string.IsNullOrEmpty(m.SessionId) && linkedSessionIds.Contains(m.SessionId)))
            .OrderBy(m => m.RecordedAtUtc)
            .ToList();
        // Matches assigned to the tournament without a linked session (legacy or manual links).
        var directMatches = relevantMatches
            .Where(m => string.IsNullOrEmpty(m.SessionId) || !linkedSessionIds.Contains(m.SessionId))
            .ToList();

        // Session totals cover every game (tracked matches and archived replays) in the linked sessions.
        t.SessionCount = sessions.Count;
        t.MatchCount = sessions.Sum(s => s.MatchCount) + directMatches.Count;
        t.TotalElims = sessions.Sum(s => s.TotalElims) + directMatches.Sum(m => m.Eliminations ?? 0);
        t.Wins = sessions.Sum(s => s.Wins) + directMatches.Count(m => m.Placement == 1);

        // Scoring stays optional: it applies to archived matches that have placement or elimination stats.
        var scored = t.Scoring.MaxGames > 0 ? relevantMatches.Take(t.Scoring.MaxGames).ToList() : relevantMatches;
        t.TotalPoints = Math.Round(scored.Sum(m => CalculateMatchPoints(m, t.Scoring)), 2);
        t.AvgPoints = scored.Count > 0 ? Math.Round(t.TotalPoints / scored.Count, 2) : null;

        var placements = relevantMatches.Where(m => m.Placement.HasValue).Select(m => m.Placement!.Value).ToList();
        t.AvgPlacement = placements.Count > 0 ? Math.Round(placements.Average(), 1) : null;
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
