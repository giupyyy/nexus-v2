using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using Microsoft.Win32;
using Nexus.App.Services;
using Nexus.App.Services.Tracking;

namespace Nexus.App.Bridge;

public sealed partial class NexusBridge
{
    private object MigrationExportAction(JsonObject? p)
    {
        var includeReplays = p?["includeReplays"]?.GetValue<bool>() ?? false;
        var explicitPath = GetStringOrNull(p, "path");
        if (!string.IsNullOrWhiteSpace(explicitPath))
            return WriteMigrationBundle(explicitPath!, includeReplays);

        return InvokeUi(() =>
        {
            var sfd = new SaveFileDialog
            {
                Title = "Export NEXUS Migration Bundle",
                Filter = "NEXUS bundle (*.nexusbundle.zip)|*.nexusbundle.zip",
                FileName = $"NEXUS-Migration-{DateTime.Now:yyyy-MM-dd}.nexusbundle.zip"
            };
            if (sfd.ShowDialog(_window) != true)
                return (object)new MigrationExportResult { Cancelled = true, Message = "Export cancelled." };
            return WriteMigrationBundle(sfd.FileName, includeReplays);
        });
    }

    private object WriteMigrationBundle(string path, bool includeReplays)
    {
        var service = new MigrationBundleService(_db, _settings);
        return service.Export(path, includeReplays, UpdateService.CurrentVersion);
    }

    private object MigrationPreviewAction(JsonObject? p)
    {
        var path = GetString(p, "path");
        return new MigrationBundleService(_db, _settings).Preview(path);
    }

    private object MigrationImportAction(JsonObject? p)
    {
        var path = GetString(p, "path");
        if (string.IsNullOrWhiteSpace(path)) throw new InvalidOperationException("Choose a migration bundle first.");
        var includeReplays = p?["includeReplays"]?.GetValue<bool>() ?? false;
        if (_db.GetActiveSession() != null)
        {
            try { _watcher.StopSession(); } catch { }
        }

        var archiveFolder = _settings.Current.ArchiveFolder;
        var service = new MigrationBundleService(_db, _settings);
        var result = service.Import(path, includeReplays, archiveFolder, tempDb =>
        {
            _dataSafety.RestoreFromFile(tempDb);
        });

        try { _settings.Reload(); } catch { }
        if (includeReplays && result.RestoredReplays > 0 && !string.IsNullOrWhiteSpace(archiveFolder))
        {
            try
            {
                var current = _settings.Current;
                if (!string.Equals(current.ArchiveFolder, archiveFolder, StringComparison.OrdinalIgnoreCase))
                {
                    current.ArchiveFolder = archiveFolder;
                    _settings.Save(current);
                }
            }
            catch { }
        }
        try { _dataSafety.SetBackupDirectory(_settings.Current.BackupFolder); } catch { }
        try { _watcher.Reconfigure(); } catch { }
        try
        {
            foreach (var def in GameCatalog.All)
            {
                try { _tracking.OnConfigSaved(def.Id); } catch { }
            }
            _tracking.RefreshOverview();
        }
        catch { }
        return result;
    }

    private object TopPlaysScopesAction()
    {
        return new TopPlaysService(_db).GetScopes();
    }

    private object TopPlaysGetAction(JsonObject? p)
    {
        var scope = GetString(p, "scope");
        var id = GetString(p, "id");
        var limit = GetInt(p, "limit") ?? TopPlaysService.DefaultLimit;
        return new TopPlaysService(_db).Build(scope, id, limit);
    }
}
