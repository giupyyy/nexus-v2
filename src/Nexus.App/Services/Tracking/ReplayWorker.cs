using System.Text.Json;
using FortniteReplayReader;
using FortniteReplayReader.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Nexus.App.Services.Tracking.Parsers;
using Unreal.Core.Models.Enums;

namespace Nexus.App.Services.Tracking;

/// <summary>
/// Runs inside a separate NEXUS process (NEXUS.exe --replay-worker &lt;copy&gt; &lt;normal|events&gt;).
/// Parses a COPY of a Fortnite replay with FortniteReplayReader and prints one JSON line.
/// This isolates crashes, hangs and high memory use of the parser from the app.
/// </summary>
public static class ReplayWorker
{
    public const string Flag = "--replay-worker";
    public const int DefaultNormalTimeoutMs = 90_000;
    public const int DefaultEventsTimeoutMs = 60_000;

    public static int Run(string[] args)
    {
        try
        {
            if (args.Length >= 2 && string.Equals(args[1], "--version", StringComparison.OrdinalIgnoreCase))
            {
                Console.Out.WriteLine(JsonSerializer.Serialize(new { ok = true, version = "FortniteReplayReader 3.2.1" }));
                Console.Out.Flush();
                return 0;
            }
            if (args.Length < 2)
            {
                Console.Out.WriteLine(JsonSerializer.Serialize(new { ok = false, error = "Missing replay file argument." }));
                Console.Out.Flush();
                return 2;
            }

            var path = args[1];
            var eventsOnly = args.Length > 2 && string.Equals(args[2], "events", StringComparison.OrdinalIgnoreCase);
            var modeName = eventsOnly ? "events" : "normal";

            if (!System.IO.File.Exists(path))
            {
                Console.Out.WriteLine(JsonSerializer.Serialize(new { ok = false, mode = modeName, error = "Replay copy not found." }));
                Console.Out.Flush();
                return 3;
            }

            try
            {
                var reader = new ReplayReader(NullLogger.Instance, eventsOnly ? ParseMode.EventsOnly : ParseMode.Normal);
                var replay = reader.ReadReplay(path);

                var stats = replay.Stats;
                var teamStats = replay.TeamStats;
                var players = replay.PlayerData?.ToList() ?? new List<PlayerData>();
                // Owner: the recorder first. Newer Fortnite builds do not always send the
                // recorder actor, so fall back to the game session owner, then a single player.
                var owner = players.FirstOrDefault(p => p.IsReplayOwner)
                    ?? players.FirstOrDefault(p => p.IsGameSessionOwner == true)
                    ?? (players.Count == 1 ? players[0] : null);

                // The end-of-match stats block is missing in partial replays (for example
                // when Fortnite rolls over an unsaved replay after 30 minutes). In that case
                // take kills and placement from the owner's player state instead of N/A.
                int? kills = stats != null ? (int)stats.Eliminations : (owner?.Kills != null ? (int?)owner.Kills : null);
                int? assists = stats != null ? (int)stats.Assists : null;
                int? damage = null;
                if (stats != null)
                {
                    damage = stats.DamageToPlayers > 0 ? (int)stats.DamageToPlayers : (int)stats.WeaponDamage;
                }
                double? accuracy = stats != null && stats.Accuracy > 0 ? Math.Round(stats.Accuracy, 1) : null;

                int? placement = null;
                if (teamStats != null && teamStats.Position > 0) placement = (int)teamStats.Position;
                if (placement == null && owner?.Placement != null && owner.Placement > 0) placement = owner.Placement;

                bool? won = placement == 1 ? true : null;

                var result = new
                {
                    ok = true,
                    mode = modeName,
                    kills,
                    assists,
                    damage,
                    accuracy,
                    placement,
                    totalPlayers = teamStats != null && teamStats.TotalPlayers > 0 ? (int?)teamStats.TotalPlayers : null,
                    won,
                    playerName = owner?.PlayerName ?? string.Empty,
                    playlist = replay.GameData?.CurrentPlaylist ?? string.Empty,
                    statsSource = stats != null ? "match" : (kills != null ? "player" : "none")
                };
                Console.Out.WriteLine(JsonSerializer.Serialize(result));
                Console.Out.Flush();
                return 0;
            }
            catch (Exception ex)
            {
                var message = $"{ex.GetType().Name}: {ex.Message}";
                if (message.Length > 220) message = message[..220];
                Console.Out.WriteLine(JsonSerializer.Serialize(new { ok = false, mode = modeName, error = message }));
                Console.Out.Flush();
                return 1;
            }
        }
        catch (Exception ex)
        {
            try
            {
                Console.Out.WriteLine(JsonSerializer.Serialize(new { ok = false, error = ex.GetType().Name }));
                Console.Out.Flush();
            }
            catch { }
            return 4;
        }
    }
}

/// <summary>Starts the worker process on a replay copy with a hard timeout and reads its JSON result.</summary>
public static class ReplayWorkerRunner
{
    public static async Task<(FortniteParseResult? Result, bool TimedOut)> RunAsync(string replayCopyPath, string mode, int timeoutMs, CancellationToken ct)
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe)) return (null, false);

            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = false
            };
            psi.ArgumentList.Add(ReplayWorker.Flag);
            psi.ArgumentList.Add(replayCopyPath);
            psi.ArgumentList.Add(mode);

            using var proc = System.Diagnostics.Process.Start(psi);
            if (proc == null) return (null, false);

            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            _ = proc.StandardError.ReadToEndAsync();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeoutMs);
            try
            {
                await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return (null, !ct.IsCancellationRequested);
            }

            var stdout = await stdoutTask.ConfigureAwait(false);
            var parsed = Parsers.FortniteResultParser.Parse(stdout);
            if (parsed != null) parsed.Mode = mode;
            return (parsed, false);
        }
        catch
        {
            return (null, false);
        }
    }
}
