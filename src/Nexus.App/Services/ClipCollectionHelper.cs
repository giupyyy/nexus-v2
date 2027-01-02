using Nexus.App.Models;

namespace Nexus.App.Services;

/// <summary>
/// Groups clips that contain the same video file (same content hash). Only one clip per group
/// is shown and counted; the extra copies are marked with DuplicateOfClipId.
/// </summary>
public static class ClipCollectionHelper
{
    public static List<ClipRecord> CollapseDuplicates(IEnumerable<ClipRecord> source)
    {
        var list = source.ToList();
        foreach (var clip in list)
        {
            clip.DuplicateOfClipId = null;
            clip.DuplicateCount = 0;
        }

        var primaries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var groups = list.GroupBy(c => string.IsNullOrWhiteSpace(c.ContentHash)
            ? "path:" + c.Id
            : "hash:" + c.ContentHash!, StringComparer.OrdinalIgnoreCase);

        foreach (var group in groups)
        {
            var items = group.ToList();
            if (items.Count == 1)
            {
                primaries.Add(items[0].Id);
                continue;
            }

            var primary = items
                .OrderByDescending(c => !string.IsNullOrEmpty(c.MatchId) || !string.IsNullOrEmpty(c.TrackedMatchId) || !string.IsNullOrEmpty(c.SessionId))
                .ThenByDescending(c => c.IsFavorite)
                .ThenByDescending(c => !string.IsNullOrWhiteSpace(c.Tags) || !string.IsNullOrWhiteSpace(c.Notes))
                .ThenBy(c => c.CreatedAtUtc, StringComparer.Ordinal)
                .ThenBy(c => c.FilePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.Id, StringComparer.OrdinalIgnoreCase)
                .First();
            primaries.Add(primary.Id);
            primary.DuplicateCount = items.Count - 1;
            foreach (var other in items.Where(c => !ReferenceEquals(c, primary)))
            {
                other.DuplicateOfClipId = primary.Id;
                other.DuplicateCount = 0;
            }
        }

        return list.Where(c => primaries.Contains(c.Id) && string.IsNullOrEmpty(c.DuplicateOfClipId)).ToList();
    }
}
