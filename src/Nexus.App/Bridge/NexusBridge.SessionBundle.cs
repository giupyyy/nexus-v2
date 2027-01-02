using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using Microsoft.Win32;
using Nexus.App.Services;

namespace Nexus.App.Bridge;

public sealed partial class NexusBridge
{
    private SessionBundleService? _sessionBundleService;
    private SessionBundleService SessionBundle => _sessionBundleService ??= new SessionBundleService(_db, _settings, _clips);

    // Routes: sessionBundle:export, sessionBundle:preview, sessionBundle:import
    private object SessionBundleExportAction(JsonObject? p)
    {
        var sessionId = GetString(p, "sessionId");
        if (string.IsNullOrWhiteSpace(sessionId)) throw new InvalidOperationException("Choose a session to export.");
        var includeReplays = p?["includeReplays"]?.GetValue<bool>() ?? true;
        var includeClips = p?["includeClips"]?.GetValue<bool>() ?? true;
        var explicitPath = GetStringOrNull(p, "path");
        if (!string.IsNullOrWhiteSpace(explicitPath))
            return SessionBundle.Export(sessionId, explicitPath!, includeReplays, includeClips, UpdateService.CurrentVersion);

        var session = _db.GetSessionById(sessionId);
        var sessionName = SessionBundleSafeName(session?.Name ?? "Session", 60);
        return InvokeUi(() =>
        {
            var sfd = new SaveFileDialog
            {
                Title = "Export Session Bundle",
                Filter = "NEXUS session bundle (*.nexus-session.zip)|*.nexus-session.zip",
                FileName = $"NEXUS-{sessionName}-{DateTime.Now:yyyy-MM-dd}.nexus-session.zip"
            };
            if (sfd.ShowDialog(_window) != true)
                return (object)new SessionBundleExportResult { Cancelled = true, Message = "Export cancelled." };
            return SessionBundle.Export(sessionId, sfd.FileName, includeReplays, includeClips, UpdateService.CurrentVersion);
        });
    }

    private object SessionBundlePreviewAction(JsonObject? p)
    {
        var path = GetString(p, "path");
        return SessionBundle.Preview(path);
    }

    private object SessionBundleImportAction(JsonObject? p)
    {
        var path = GetString(p, "path");
        if (string.IsNullOrWhiteSpace(path)) throw new InvalidOperationException("Choose a session bundle first.");
        var includeReplays = p?["includeReplays"]?.GetValue<bool>() ?? true;
        var includeClips = p?["includeClips"]?.GetValue<bool>() ?? true;
        var archiveFolder = GetStringOrNull(p, "archiveFolder");
        if (string.IsNullOrWhiteSpace(archiveFolder))
        {
            archiveFolder = _settings.Current.ArchiveFolder;
            if (string.IsNullOrWhiteSpace(archiveFolder))
                archiveFolder = Path.Combine(_db.DataDirectory, "Replays");
        }
        var clipsFolder = GetStringOrNull(p, "clipsFolder");
        var result = SessionBundle.Import(path!, includeReplays, includeClips, archiveFolder!, clipsFolder);
        try { _tracking.OnSessionChanged(); } catch { }
        try { Emit("sessions:changed", new { }); } catch { }
        return result;
    }

    private static string SessionBundleSafeName(string? value, int maxLength)
    {
        var text = (value ?? string.Empty).Trim();
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(text.Select(ch => invalid.Contains(ch) || ch == '\\' || ch == '/' || ch == ':' ? '_' : ch).ToArray()).Trim().TrimEnd('.', ' ');
        if (cleaned.Length == 0) cleaned = "Session";
        if (cleaned.Length > maxLength) cleaned = cleaned[..maxLength].Trim().TrimEnd('.', ' ');
        return cleaned;
    }
}
