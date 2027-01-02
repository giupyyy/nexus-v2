using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using Microsoft.Win32;
using Nexus.App.Services;

namespace Nexus.App.Bridge;

public sealed partial class NexusBridge
{
    private InsightsService? _insightsService;
    private StorageService? _storageService;

    private InsightsService InsightsSvc => _insightsService ??= new InsightsService(_db, _settings);
    private StorageService StorageSvc => _storageService ??= new StorageService(_db, _settings, _dataSafety);

    private object InsightsReportAction(JsonObject? p)
    {
        var period = GetStringOrNull(p, "period") ?? "week";
        return InsightsSvc.Build(period);
    }

    private object InsightsExportCsvAction(JsonObject? p)
    {
        var period = GetStringOrNull(p, "period") ?? "week";
        var explicitPath = GetStringOrNull(p, "path");
        if (!string.IsNullOrWhiteSpace(explicitPath)) return WriteInsightsCsv(period, explicitPath);
        return InvokeUi(() =>
        {
            var sfd = new SaveFileDialog
            {
                Title = "Export Insights to CSV",
                Filter = "CSV files (*.csv)|*.csv",
                FileName = $"NEXUS-Insights-{period}-{DateTime.Now:yyyy-MM-dd}.csv"
            };
            if (sfd.ShowDialog(_window) != true) return (object)new { ok = false, cancelled = true };
            return WriteInsightsCsv(period, sfd.FileName);
        });
    }

    private object WriteInsightsCsv(string period, string filePath)
    {
        var report = InsightsSvc.Build(period);
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(filePath, InsightsService.BuildCsv(report), Encoding.UTF8);
        return new
        {
            ok = true,
            path = filePath,
            period = report.Period,
            count = report.Current.Games,
            message = $"Insights exported to {filePath}"
        };
    }

    private object StorageOverviewAction() => StorageSvc.Overview();

    private object StoragePreviewMoveAction(JsonObject? p)
    {
        var ids = ReadStringArray(p, "sessionIds");
        var target = GetStringOrNull(p, "targetFolder") ?? string.Empty;
        return StorageSvc.PreviewMove(ids, target);
    }

    private object StorageMoveSessionsAction(JsonObject? p)
    {
        var ids = ReadStringArray(p, "sessionIds");
        var target = GetStringOrNull(p, "targetFolder");
        if (string.IsNullOrWhiteSpace(target))
            throw new InvalidOperationException("Choose a destination folder first.");
        return StorageSvc.MoveSessions(ids, target);
    }

    private object StorageUndoMoveAction(JsonObject? p)
    {
        var undoId = GetStringOrNull(p, "undoId") ?? GetStringOrNull(p, "id");
        if (string.IsNullOrWhiteSpace(undoId))
            throw new InvalidOperationException("Missing undo id.");
        return StorageSvc.UndoMove(undoId);
    }

    private static List<string> ReadStringArray(JsonObject? p, string key)
    {
        var list = new List<string>();
        if (p == null || !p.ContainsKey(key) || p[key] is not JsonArray arr) return list;
        foreach (var item in arr)
        {
            if (item == null) continue;
            try
            {
                var value = item.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(value)) list.Add(value);
            }
            catch
            {
                var text = item.ToString();
                if (!string.IsNullOrWhiteSpace(text)) list.Add(text);
            }
        }
        return list;
    }
}
