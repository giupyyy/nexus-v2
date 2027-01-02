using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Nexus.App.Models;

namespace Nexus.App.Services;

public sealed class TextIndexResult
{
    public bool Ok { get; set; } = true;
    public int Indexed { get; set; }
    public int Skipped { get; set; }
    public bool WhisperAvailable { get; set; }
    public string Message { get; set; } = string.Empty;
}

public sealed class ClipTextMatch
{
    public string ClipId { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string FolderGroup { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string Snippet { get; set; } = string.Empty;
    public int Score { get; set; }
}

/// <summary>
/// Local-only text index for clips: subtitle/text sidecars, manual transcripts and optional
/// local Whisper when the user already has the executable and model on this PC.
/// </summary>
public static class ClipTextIndexService
{
    private static readonly string[] SidecarExtensions = { ".srt", ".vtt", ".txt", ".md" };
    private static readonly Regex TimestampLine = new(@"^\s*\d{1,2}:\d{2}(?::\d{2})?[.,]\d{1,3}\s*-->", RegexOptions.Compiled);
    private static readonly Regex IndexLine = new(@"^\s*\d+\s*$", RegexOptions.Compiled);
    private static readonly Regex TagRegex = new(@"<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex SpacesRegex = new(@"\s+", RegexOptions.Compiled);

    /// <summary>Returns the local Whisper executable and model when both exist on this PC.</summary>
    public static (string Exe, string Model) FindWhisper()
    {
        try
        {
            string exe = string.Empty;
            var fromEnv = (Environment.GetEnvironmentVariable("NEXUS_WHISPER") ?? string.Empty).Trim().Trim('"');
            if (fromEnv.Length > 0 && File.Exists(fromEnv)) exe = Path.GetFullPath(fromEnv);
            if (exe.Length == 0)
            {
                var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
                foreach (var rawDir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                {
                    var dir = rawDir.Trim().Trim('"');
                    if (dir.Length == 0) continue;
                    foreach (var name in new[] { "whisper-cli.exe", "whisper.exe", "whisper-cpp.exe" })
                    {
                        try
                        {
                            var candidate = Path.Combine(dir, name);
                            if (File.Exists(candidate)) { exe = Path.GetFullPath(candidate); break; }
                        }
                        catch { }
                    }
                    if (exe.Length > 0) break;
                }
            }
            if (exe.Length == 0) return (string.Empty, string.Empty);

            string model = string.Empty;
            var modelEnv = (Environment.GetEnvironmentVariable("NEXUS_WHISPER_MODEL") ?? string.Empty).Trim().Trim('"');
            if (modelEnv.Length > 0 && File.Exists(modelEnv)) model = Path.GetFullPath(modelEnv);
            if (model.Length == 0)
            {
                var exeDir = Path.GetDirectoryName(exe) ?? string.Empty;
                foreach (var relative in new[]
                {
                    Path.Combine("models", "ggml-base.en.bin"),
                    "ggml-base.en.bin",
                    Path.Combine("models", "ggml-small.en.bin"),
                    "ggml-small.en.bin"
                })
                {
                    try
                    {
                        var candidate = Path.Combine(exeDir, relative);
                        if (File.Exists(candidate)) { model = Path.GetFullPath(candidate); break; }
                    }
                    catch { }
                }
            }
            return (exe, model);
        }
        catch
        {
            return (string.Empty, string.Empty);
        }
    }

    public static bool IsWhisperAvailable()
    {
        var (exe, model) = FindWhisper();
        return exe.Length > 0 && model.Length > 0;
    }

    /// <summary>Rebuilds sidecar and (optional) local Whisper text for every clip. Manual transcripts are kept.</summary>
    public static async Task<TextIndexResult> RebuildAsync(
        DatabaseService db,
        IReadOnlyList<ClipRecord> clips,
        bool includeWhisper,
        bool force,
        CancellationToken ct = default)
    {
        var result = new TextIndexResult();
        var whisper = FindWhisper();
        var whisperAvailable = whisper.Exe.Length > 0 && whisper.Model.Length > 0;
        result.WhisperAvailable = whisperAvailable;

        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var clip in clips ?? Array.Empty<ClipRecord>())
        {
            if (ct.IsCancellationRequested)
            {
                result.Ok = false;
                result.Message = "Indexing cancelled.";
                break;
            }
            if (string.IsNullOrWhiteSpace(clip.Id)) continue;
            if (!string.IsNullOrWhiteSpace(clip.FilePath) && !seenPaths.Add(clip.FilePath)) continue;

            var sidecarText = ReadSidecarText(clip.FilePath);
            if (sidecarText.Length > 0)
            {
                db.SaveClipText(clip.Id, "sidecar", sidecarText);
            }
            else if (force)
            {
                db.DeleteClipTextSource(clip.Id, "sidecar");
            }

            if (includeWhisper && whisperAvailable && File.Exists(clip.FilePath))
            {
                var hasSidecar = sidecarText.Length > 0;
                if (!hasSidecar || force)
                {
                    // Keep an existing whisper transcript unless a forced rebuild is requested.
                    var existingWhisper = db.GetClipTextEntries(clip.Id).Any(e => e.Source == "whisper" && e.Text.Length > 0);
                    string whisperText = string.Empty;
                    if (!existingWhisper || force)
                        whisperText = await RunWhisperAsync(whisper.Exe, whisper.Model, clip.FilePath, ct).ConfigureAwait(false);
                    if (whisperText.Length > 0) db.SaveClipText(clip.Id, "whisper", whisperText);
                    else if (force) db.DeleteClipTextSource(clip.Id, "whisper");
                }
            }
            else if (force)
            {
                db.DeleteClipTextSource(clip.Id, "whisper");
            }

            var hasIndexed = db.GetClipTextEntries(clip.Id).Any(e => e.Source is "sidecar" or "whisper" && e.Text.Length > 0);
            if (hasIndexed) result.Indexed++;
            else result.Skipped++;
        }

        if (result.Ok)
        {
            result.Message = whisperAvailable
                ? $"Indexed {result.Indexed} clip(s). Local Whisper is available."
                : $"Indexed {result.Indexed} clip(s) from sidecar or manual text. Local Whisper was not found (optional).";
        }
        return result;
    }

    /// <summary>Reads .srt/.vtt/.txt/.md files next to the clip with the same base name.</summary>
    public static string ReadSidecarText(string clipPath)
    {
        if (string.IsNullOrWhiteSpace(clipPath)) return string.Empty;
        try
        {
            var dir = Path.GetDirectoryName(clipPath);
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return string.Empty;
            var baseName = Path.GetFileNameWithoutExtension(clipPath);
            if (string.IsNullOrWhiteSpace(baseName)) return string.Empty;
            var parts = new List<string>();
            foreach (var ext in SidecarExtensions)
            {
                var exact = Path.Combine(dir, baseName + ext);
                string? found = File.Exists(exact) ? exact : null;
                if (found == null)
                {
                    foreach (var candidate in Directory.EnumerateFiles(dir, baseName + ".*"))
                    {
                        if (!string.Equals(Path.GetFileNameWithoutExtension(candidate), baseName, StringComparison.OrdinalIgnoreCase)) continue;
                        if (!string.Equals(Path.GetExtension(candidate), ext, StringComparison.OrdinalIgnoreCase)) continue;
                        found = candidate;
                        break;
                    }
                }
                if (found == null) continue;
                var parsed = StripSidecar(File.ReadAllText(found), Path.GetExtension(found));
                if (parsed.Length > 0 && !parts.Contains(parsed, StringComparer.OrdinalIgnoreCase)) parts.Add(parsed);
            }
            return string.Join("\n", parts);
        }
        catch
        {
            return string.Empty;
        }
    }

    public static string StripSidecar(string? raw, string extension = ".srt")
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var sb = new StringBuilder();
        foreach (var rawLine in raw.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("WEBVTT", StringComparison.OrdinalIgnoreCase)) continue;
            if (line.StartsWith("NOTE ", StringComparison.OrdinalIgnoreCase)) continue;
            if (IndexLine.IsMatch(line)) continue;
            if (line.Contains("-->") || TimestampLine.IsMatch(line)) continue;
            var clean = TagRegex.Replace(line, " ");
            clean = SpacesRegex.Replace(clean, " ").Trim();
            if (clean.Length > 0) sb.Append(clean).Append(' ');
        }
        return SpacesRegex.Replace(sb.ToString(), " ").Trim();
    }

    public static void SetManualTranscript(DatabaseService db, string clipId, string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            db.DeleteClipTextSource(clipId, "manual");
            return;
        }
        db.SaveClipText(clipId, "manual", text);
    }

    public static string GetTranscript(DatabaseService db, string clipId)
    {
        var entries = db.GetClipTextEntries(clipId);
        if (entries.Count == 0) return string.Empty;
        return string.Join("\n\n", entries.Select(e => e.Text).Where(t => !string.IsNullOrWhiteSpace(t)));
    }

    public static List<string> GetSources(DatabaseService db, string clipId) =>
        db.GetClipTextEntries(clipId)
            .Where(e => !string.IsNullOrWhiteSpace(e.Text))
            .Select(e => e.Source)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>Searches indexed clip text. Every word of the query must appear in the same clip text.</summary>
    public static List<ClipTextMatch> SearchText(DatabaseService db, string? query, int limit = 20)
    {
        var text = (query ?? string.Empty).Trim();
        if (text.Length == 0) return new List<ClipTextMatch>();
        var tokens = text.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim('"', '\'', ',', '.', '?', '!'))
            .Where(t => t.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (tokens.Count == 0) return new List<ClipTextMatch>();

        var max = Math.Clamp(limit <= 0 ? 20 : limit, 1, 100);
        var bestByClip = new Dictionary<string, ClipTextMatch>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in db.GetAllClipTextEntries())
        {
            var body = entry.Text ?? string.Empty;
            if (body.Length == 0) continue;
            var phraseHit = body.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;
            var allTokens = tokens.All(token => body.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0);
            if (!allTokens && !phraseHit) continue;

            var anchor = phraseHit
                ? body.IndexOf(text, StringComparison.OrdinalIgnoreCase)
                : tokens.Select(token => body.IndexOf(token, StringComparison.OrdinalIgnoreCase))
                    .Where(i => i >= 0)
                    .DefaultIfEmpty(0)
                    .Min();
            var snippet = BuildSnippet(body, anchor, 140);
            var score = (phraseHit ? 100 : 0) + tokens.Count * 10 + (entry.Source.Equals("manual", StringComparison.OrdinalIgnoreCase) ? 2 : 0);
            var match = new ClipTextMatch
            {
                ClipId = entry.ClipId,
                FileName = entry.FileName,
                FolderGroup = entry.FolderGroup,
                Source = entry.Source,
                Snippet = snippet,
                Score = score
            };
            if (!bestByClip.TryGetValue(entry.ClipId, out var existing) || score > existing.Score)
                bestByClip[entry.ClipId] = match;
        }

        return bestByClip.Values
            .OrderByDescending(m => m.Score)
            .ThenBy(m => m.FileName, StringComparer.OrdinalIgnoreCase)
            .Take(max)
            .ToList();
    }

    private static string BuildSnippet(string text, int anchor, int maxLength)
    {
        var clean = SpacesRegex.Replace((text ?? string.Empty).Replace('\n', ' ').Replace('\r', ' '), " ").Trim();
        if (clean.Length <= maxLength) return clean;
        anchor = Math.Clamp(anchor, 0, Math.Max(0, clean.Length - 1));
        var start = Math.Max(0, anchor - 45);
        var length = Math.Min(maxLength, clean.Length - start);
        var snippet = clean.Substring(start, length).Trim();
        if (start > 0) snippet = "…" + snippet;
        if (start + length < clean.Length) snippet += "…";
        return snippet;
    }

    private static async Task<string> RunWhisperAsync(string exe, string model, string clipPath, CancellationToken ct)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "nexus-whisper-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            var outputPrefix = Path.Combine(tempDir, "transcript");
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-m");
            psi.ArgumentList.Add(model);
            psi.ArgumentList.Add("-f");
            psi.ArgumentList.Add(clipPath);
            psi.ArgumentList.Add("-otxt");
            psi.ArgumentList.Add("-of");
            psi.ArgumentList.Add(outputPrefix);
            using var process = Process.Start(psi);
            if (process == null) return string.Empty;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            _ = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(true); } catch { }
                return string.Empty;
            }
            if (process.ExitCode != 0) return string.Empty;
            var txtPath = outputPrefix + ".txt";
            if (!File.Exists(txtPath)) return string.Empty;
            return SpacesRegex.Replace(File.ReadAllText(txtPath), " ").Trim();
        }
        catch
        {
            return string.Empty;
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
        }
    }
}
