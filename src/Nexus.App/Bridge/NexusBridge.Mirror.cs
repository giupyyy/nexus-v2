using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using Nexus.App.Services;

namespace Nexus.App.Bridge;

public sealed partial class NexusBridge
{
    private ReplayMirrorService? _mirrorService;

    private ReplayMirrorService Mirror => _mirrorService ??= new ReplayMirrorService(_db, _settings, _clips);

    private object MirrorStatusAction() => Mirror.GetStatus();

    private object MirrorListAction() => Mirror.ListMirror();

    private object MirrorSyncAction() => Mirror.SyncAll();

    private object MirrorVerifyAction() => Mirror.VerifyCopies();

    private object MirrorTestRestoreAction() => Mirror.TestRestore();

    private object MirrorConfigureAction(JsonObject? p)
    {
        var s = _settings.Current;
        if (p?.ContainsKey("folder") == true)
            s.ReplayMirrorFolder = (GetStringOrNull(p, "folder") ?? string.Empty).Trim();
        var autoSync = GetBool(p, "autoSync");
        if (autoSync.HasValue) s.ReplayMirrorAutoSync = autoSync.Value;
        _settings.Save(s);
        try { Mirror.RefreshWatching(); } catch { }
        return Mirror.GetStatus();
    }

    private object MirrorRemoveOrphansAction(JsonObject? p)
    {
        var paths = ReadStringArray(p, "paths");
        return Mirror.RemoveOrphans(paths);
    }

    private object MirrorOpenFolderAction()
    {
        var dir = Mirror.MirrorFolder;
        try
        {
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("Could not open the replay mirror folder: " + ex.Message);
        }
        return new { ok = true, path = dir };
    }

    private object MirrorOpenReplayAction(JsonObject? p) => ReplayMirrorService.OpenWithShell(GetStringOrNull(p, "path"));

    private object ReplayOpenAction(JsonObject? p) => ReplayMirrorService.OpenWithShell(GetStringOrNull(p, "path"));

    private object ReplayRevealAction(JsonObject? p) => ReplayMirrorService.RevealInExplorer(GetStringOrNull(p, "path"));
}
