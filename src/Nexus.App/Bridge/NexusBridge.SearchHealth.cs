using System.Text.Json;
using System.Text.Json.Nodes;
using Nexus.App.Services;

namespace Nexus.App.Bridge;

public sealed partial class NexusBridge
{
    private GlobalSearchService? _globalSearch;
    private TrackingHealthService? _trackingHealth;

    private GlobalSearchService GlobalSearch => _globalSearch ??= new GlobalSearchService(_db);
    private TrackingHealthService TrackingHealth => _trackingHealth ??= new TrackingHealthService(_db, _tracking);

    private object SearchQueryAction(JsonObject? p)
    {
        var favorite = GetBool(p, "favorite") ?? false;
        var request = new SearchRequest
        {
            Query = GetString(p, "query").Trim(),
            Game = GetString(p, "game").Trim(),
            FromUtc = GetString(p, "fromUtc").Trim(),
            ToUtc = GetString(p, "toUtc").Trim(),
            Result = GetString(p, "result").Trim(),
            Favorite = favorite,
            Tag = GetString(p, "tag").Trim(),
            Limit = GetInt(p, "limit") ?? 25,
            SearchClipText = GetBool(p, "searchClipText") ?? false
        };
        return GlobalSearch.Query(request);
    }

    private object SearchSavedViewsAction() => GlobalSearch.ListSavedViews();

    private object SearchSaveViewAction(JsonObject? p)
    {
        var name = GetString(p, "name").Trim();
        string json;
        try
        {
            json = p?["query"] is JsonObject q ? q.ToJsonString(JsonOpts) : (p?["query"]?.ToString() ?? "{}");
        }
        catch
        {
            json = "{}";
        }
        var saved = GlobalSearch.SaveView(name, json);
        return new { ok = true, view = saved, views = GlobalSearch.ListSavedViews() };
    }

    private object SearchDeleteViewAction(JsonObject? p)
    {
        var deleted = GlobalSearch.DeleteView(GetString(p, "id"));
        return new { ok = deleted, views = GlobalSearch.ListSavedViews() };
    }

    private object TrackingHealthAction()
    {
        try { _tracking.RefreshOverview(); } catch { }
        return TrackingHealth.Build();
    }
}
