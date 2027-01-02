using System.IO;
using System.Text;
using Nexus.App.Models;

namespace Nexus.App.Services;

/// <summary>
/// Strictly read-only parser for Unreal Engine / Fortnite .replay outer headers.
/// Never modifies, locks exclusively, or decrypts replay files.
/// </summary>
public static class ReplayHeaderParser
{
    private const uint ReplayMagic = 0x1CA2E27F;

    public static ReplayHeaderInfo Parse(string filePath)
    {
        var info = new ReplayHeaderInfo();
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var br = new BinaryReader(fs, Encoding.UTF8, leaveOpen: true);

            if (fs.Length < 16)
            {
                info.Error = "File too small to be a replay.";
                return info;
            }

            var magic = br.ReadUInt32();
            if (magic != ReplayMagic)
            {
                info.Error = "Unrecognized replay header signature.";
                return info;
            }

            info.IsValid = true;
            info.FileVersion = br.ReadUInt32();

            // UE5 / Fortnite FileVersion >= 7 includes serialized custom versions before LengthInMs
            if (info.FileVersion >= 7)
            {
                var customCount = br.ReadInt32();
                if (customCount < 0 || customCount > 1000)
                {
                    info.Error = "Invalid custom version count.";
                    return info;
                }
                for (int i = 0; i < customCount; i++)
                {
                    if (fs.Position + 20 > fs.Length) break;
                    fs.Seek(16, SeekOrigin.Current); // 16-byte GUID
                    _ = br.ReadInt32();              // version int32
                }
            }

            if (fs.Position + 12 > fs.Length) return info;
            info.LengthInMs = br.ReadUInt32();
            info.NetworkVersion = br.ReadUInt32();
            info.Changelist = br.ReadUInt32();

            info.FriendlyName = ReadFString(br, fs);

            if (fs.Position + 4 <= fs.Length)
            {
                info.IsLive = br.ReadUInt32() != 0;
            }

            if (info.FileVersion >= 3 && fs.Position + 8 <= fs.Length)
            {
                var ticks = br.ReadInt64();
                try
                {
                    // Headers can hold raw UTC ticks (Unreal FDateTime) or a DateTime binary value.
                    var dt = DateTime.FromBinary(ticks);
                    if (dt.Kind == DateTimeKind.Unspecified)
                        dt = DateTime.SpecifyKind(dt, DateTimeKind.Utc);
                    else
                        dt = dt.ToUniversalTime();
                    if (dt.Year is >= 2000 and <= 2100)
                        info.RecordedAtUtc = dt;
                }
                catch
                {
                    info.RecordedAtUtc = null;
                }
            }

            if (info.FileVersion >= 2 && fs.Position + 4 <= fs.Length)
            {
                info.IsCompressed = br.ReadUInt32() != 0;
            }

            if (info.FileVersion >= 6 && fs.Position + 4 <= fs.Length)
            {
                info.IsEncrypted = br.ReadUInt32() != 0;
            }
        }
        catch (Exception ex)
        {
            info.Error = ex.Message;
        }

        return info;
    }

    private static string ReadFString(BinaryReader br, Stream fs)
    {
        if (fs.Position + 4 > fs.Length) return string.Empty;
        var length = br.ReadInt32();
        if (length == 0) return string.Empty;

        // Guard against malformed lengths
        if (Math.Abs((long)length) > 16384)
        {
            return string.Empty;
        }

        if (length < 0)
        {
            var byteCount = -length * 2;
            if (fs.Position + byteCount > fs.Length) return string.Empty;
            var bytes = br.ReadBytes(byteCount);
            return Encoding.Unicode.GetString(bytes).TrimEnd('\0', ' ');
        }
        else
        {
            if (fs.Position + length > fs.Length) return string.Empty;
            var bytes = br.ReadBytes(length);
            return Encoding.UTF8.GetString(bytes).TrimEnd('\0', ' ');
        }
    }
}
