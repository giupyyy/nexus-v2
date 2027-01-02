using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace Nexus.App.Services;

public sealed class ClipMediaInfo
{
    public DateTime? RecordedAtUtc { get; set; }
    public int? DurationSeconds { get; set; }
    public string Source { get; set; } = string.Empty; // "mp4", "mkv", or empty
}

/// <summary>
/// Read-only metadata reader for clip files. It reads the recording time and length from the
/// container when present. Missing or invalid fields stay null; nothing is estimated.
/// </summary>
public static class ClipMediaInspector
{
    private const long MaxMoovBytes = 128L * 1024 * 1024;
    private const int MaxInfoBytes = 16 * 1024 * 1024;
    private static readonly DateTime Mp4Epoch = new(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime MatroskaEpoch = new(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public static ClipMediaInfo Inspect(string filePath)
    {
        var info = new ClipMediaInfo();
        try
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return info;
            var ext = Path.GetExtension(filePath).ToLowerInvariant();
            if (ext != ".mp4" && ext != ".m4v" && ext != ".mov" && ext != ".mkv" && ext != ".webm")
                return info;
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (ext == ".mkv" || ext == ".webm") return ParseMatroska(fs, info);
            return ParseMp4(fs, info);
        }
        catch
        {
            return new ClipMediaInfo();
        }
    }

    // ---------- MP4 / MOV / M4V ----------

    private sealed class Mp4Header
    {
        public string Type = string.Empty;
        public long HeaderSize;
        public long Size;
    }

    private static ClipMediaInfo ParseMp4(FileStream fs, ClipMediaInfo info)
    {
        if (fs.Length < 8) return info;
        long pos = 0;
        bool recognized = false;
        while (pos + 8 <= fs.Length)
        {
            fs.Position = pos;
            if (!TryReadMp4Header(fs, out var box)) break;
            if (box.Size <= 0 || box.Size < box.HeaderSize) break;
            long boxStart = pos;
            long dataStart = boxStart + box.HeaderSize;
            long next = boxStart + box.Size;
            if (next > fs.Length) break;
            if (!recognized)
            {
                if (!IsPrintableBoxType(box.Type)) break;
                recognized = true;
            }
            if (box.Type == "moov")
            {
                long dataLength = box.Size - box.HeaderSize;
                if (dataLength > 0 && dataLength <= MaxMoovBytes)
                {
                    var buffer = new byte[dataLength];
                    fs.Position = dataStart;
                    int read = 0;
                    while (read < buffer.Length)
                    {
                        int n = fs.Read(buffer, read, buffer.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    if (read > 0) ParseMoov(buffer.AsSpan(0, read), info);
                }
                break;
            }
            pos = next;
        }
        if (recognized) info.Source = "mp4";
        return info;
    }

    private static bool IsPrintableBoxType(string type)
    {
        if (type.Length != 4) return false;
        foreach (char ch in type)
            if (ch < 0x20 || ch > 0x7E) return false;
        return true;
    }

    private static bool TryReadMp4Header(Stream s, out Mp4Header header)
    {
        header = new Mp4Header();
        Span<byte> head = stackalloc byte[8];
        if (!ReadExactly(s, head)) return false;
        uint size32 = BinaryPrimitives.ReadUInt32BigEndian(head[..4]);
        header.Type = Encoding.ASCII.GetString(head[4..8]);
        header.HeaderSize = 8;
        ulong size = size32;
        if (size32 == 1)
        {
            Span<byte> large = stackalloc byte[8];
            if (!ReadExactly(s, large)) return false;
            size = BinaryPrimitives.ReadUInt64BigEndian(large);
            header.HeaderSize = 16;
        }
        else if (size32 == 0)
        {
            size = (ulong)Math.Max(0, s.Length - s.Position + 8);
        }
        if (size > long.MaxValue) return false;
        header.Size = (long)size;
        return true;
    }

    private static void ParseMoov(ReadOnlySpan<byte> data, ClipMediaInfo info)
    {
        uint movieTimescale = 0;
        DateTime? mvhdCreation = null;
        double? mvhdDurationSeconds = null;
        DateTime? mdhdCreation = null;
        double? mdhdDurationSeconds = null;
        ulong? pendingMehdUnits = null;
        double? mehdDurationSeconds = null;

        void Walk(ReadOnlySpan<byte> span)
        {
            int offset = 0;
            while (offset + 8 <= span.Length)
            {
                ulong size = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(offset, 4));
                string type = Encoding.ASCII.GetString(span.Slice(offset + 4, 4));
                int headerSize = 8;
                if (size == 1)
                {
                    if (offset + 16 > span.Length) break;
                    size = BinaryPrimitives.ReadUInt64BigEndian(span.Slice(offset + 8, 8));
                    headerSize = 16;
                }
                else if (size == 0)
                {
                    size = (ulong)(span.Length - offset);
                }
                if (size < (ulong)headerSize || size > (ulong)(span.Length - offset)) break;
                int payloadStart = offset + headerSize;
                int payloadLength = (int)size - headerSize;
                var payload = span.Slice(payloadStart, payloadLength);

                switch (type)
                {
                    case "mvhd":
                        if (TryParseMvhd(payload, out var mvCreation, out var timescale, out var durationUnits))
                        {
                            if (timescale > 0) movieTimescale = timescale;
                            if (mvCreation.HasValue && !mvhdCreation.HasValue) mvhdCreation = mvCreation;
                            if (durationUnits.HasValue && timescale > 0)
                                mvhdDurationSeconds = durationUnits.Value / (double)timescale;
                            if (pendingMehdUnits.HasValue && movieTimescale > 0)
                                mehdDurationSeconds = pendingMehdUnits.Value / (double)movieTimescale;
                        }
                        break;
                    case "mdhd":
                        if (TryParseMdhd(payload, out var mdCreation, out var mdTimescale, out var mdDurationUnits))
                        {
                            if (mdCreation.HasValue && !mdhdCreation.HasValue) mdhdCreation = mdCreation;
                            if (mdTimescale > 0 && mdDurationUnits.HasValue)
                            {
                                double seconds = mdDurationUnits.Value / (double)mdTimescale;
                                if (!mdhdDurationSeconds.HasValue || seconds > mdhdDurationSeconds.Value)
                                    mdhdDurationSeconds = seconds;
                            }
                        }
                        break;
                    case "mehd":
                        if (TryParseMehd(payload, out var mehdUnits))
                        {
                            pendingMehdUnits = mehdUnits;
                            if (movieTimescale > 0)
                                mehdDurationSeconds = mehdUnits / (double)movieTimescale;
                        }
                        break;
                    case "trak":
                    case "mdia":
                    case "minf":
                    case "stbl":
                    case "edts":
                    case "mvex":
                    case "moof":
                    case "traf":
                    case "udta":
                        Walk(payload);
                        break;
                }
                offset += (int)size;
            }
        }

        Walk(data);
        if (!mehdDurationSeconds.HasValue && pendingMehdUnits.HasValue && movieTimescale > 0)
            mehdDurationSeconds = pendingMehdUnits.Value / (double)movieTimescale;
        info.RecordedAtUtc = mvhdCreation ?? mdhdCreation;
        double? chosen = mvhdDurationSeconds;
        if ((!chosen.HasValue || chosen.Value <= 0) && mehdDurationSeconds.HasValue && mehdDurationSeconds.Value > 0)
            chosen = mehdDurationSeconds;
        if ((!chosen.HasValue || chosen.Value <= 0) && mdhdDurationSeconds.HasValue && mdhdDurationSeconds.Value > 0)
            chosen = mdhdDurationSeconds;
        info.DurationSeconds = RoundSeconds(chosen);
    }

    private static bool TryParseMvhd(
        ReadOnlySpan<byte> span,
        out DateTime? creation,
        out uint timescale,
        out ulong? durationUnits)
    {
        creation = null;
        timescale = 0;
        durationUnits = null;
        if (span.Length < 20) return false;
        byte version = span[0];
        if (version == 0)
        {
            uint created = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(4, 4));
            timescale = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(12, 4));
            uint duration = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(16, 4));
            creation = ConvertMp4Time(created);
            if (duration != 0 && duration != uint.MaxValue) durationUnits = duration;
        }
        else if (version == 1)
        {
            if (span.Length < 32) return false;
            ulong created = BinaryPrimitives.ReadUInt64BigEndian(span.Slice(4, 8));
            timescale = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(20, 4));
            ulong duration = BinaryPrimitives.ReadUInt64BigEndian(span.Slice(24, 8));
            creation = ConvertMp4Time(created);
            if (duration != 0 && duration != ulong.MaxValue) durationUnits = duration;
        }
        else
        {
            return false;
        }

        // Optional mvex/mehd is read by the caller after mvhd has supplied the movie timescale;
        // the mvhd parse itself succeeds when the fields are well formed.
        return true;
    }

    private static bool TryParseMehd(ReadOnlySpan<byte> span, out ulong fragmentDuration)
    {
        fragmentDuration = 0;
        if (span.Length < 8) return false;
        byte version = span[0];
        if (version == 0)
        {
            uint value = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(4, 4));
            if (value == 0 || value == uint.MaxValue) return false;
            fragmentDuration = value;
            return true;
        }
        if (version == 1)
        {
            if (span.Length < 12) return false;
            ulong value = BinaryPrimitives.ReadUInt64BigEndian(span.Slice(4, 8));
            if (value == 0 || value == ulong.MaxValue) return false;
            fragmentDuration = value;
            return true;
        }
        return false;
    }

    private static bool TryParseMdhd(ReadOnlySpan<byte> span, out DateTime? creation, out uint timescale, out ulong? durationUnits)
    {
        creation = null;
        timescale = 0;
        durationUnits = null;
        if (span.Length < 20) return false;
        byte version = span[0];
        if (version == 0)
        {
            uint created = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(4, 4));
            timescale = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(12, 4));
            uint duration = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(16, 4));
            creation = ConvertMp4Time(created);
            if (duration != 0 && duration != uint.MaxValue) durationUnits = duration;
            return true;
        }
        if (version == 1)
        {
            if (span.Length < 32) return false;
            ulong created = BinaryPrimitives.ReadUInt64BigEndian(span.Slice(4, 8));
            timescale = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(20, 4));
            ulong duration = BinaryPrimitives.ReadUInt64BigEndian(span.Slice(24, 8));
            creation = ConvertMp4Time(created);
            if (duration != 0 && duration != ulong.MaxValue) durationUnits = duration;
            return true;
        }
        return false;
    }

    private static DateTime? ConvertMp4Time(ulong seconds)
    {
        if (seconds == 0 || seconds == uint.MaxValue || seconds == ulong.MaxValue) return null;
        try
        {
            if (seconds > 20_000_000_000UL) return null;
            var dt = Mp4Epoch.AddSeconds(seconds);
            return dt.Year is >= 1990 and <= 2100 ? dt : null;
        }
        catch
        {
            return null;
        }
    }

    // ---------- MKV / WebM ----------

    private static ClipMediaInfo ParseMatroska(FileStream fs, ClipMediaInfo info)
    {
        if (fs.Length < 8) return info;
        fs.Position = 0;
        var firstId = ReadEbmlId(fs);
        if (firstId != EbmlIdEbml) return info;
        if (!TryReadEbmlSize(fs, out var headerSize, out _)) return info;
        if (headerSize.HasValue && !TrySkip(fs, (long)Math.Min(headerSize.Value, (ulong)Math.Max(0, fs.Length - fs.Position))))
            return info;

        bool foundSegment = false;
        while (fs.Position < fs.Length)
        {
            var id = ReadEbmlId(fs);
            if (id == null) break;
            if (!TryReadEbmlSize(fs, out var size, out bool unknownSize)) break;
            if (id == EbmlIdSegment)
            {
                foundSegment = true;
                info.Source = "mkv";
                long segmentStart = fs.Position;
                long segmentEnd = unknownSize || !size.HasValue
                    ? fs.Length
                    : Math.Min(fs.Length, segmentStart + (long)Math.Min(size.Value, (ulong)long.MaxValue));
                ParseSegment(fs, segmentStart, segmentEnd, info);
                break;
            }
            if (!size.HasValue || unknownSize || !TrySkip(fs, (long)Math.Min(size.Value, (ulong)Math.Max(0, fs.Length - fs.Position))))
                break;
        }
        if (!foundSegment) info.Source = string.Empty;
        return info;
    }

    private static void ParseSegment(FileStream fs, long start, long end, ClipMediaInfo info)
    {
        fs.Position = start;
        while (fs.Position < end)
        {
            long elementStart = fs.Position;
            var id = ReadEbmlId(fs);
            if (id == null) break;
            if (!TryReadEbmlSize(fs, out var size, out bool unknownSize)) break;
            long payloadStart = fs.Position;
            if (id == EbmlIdInfo)
            {
                if (unknownSize || !size.HasValue) break;
                if (size.Value > MaxInfoBytes) break;
                int length = (int)size.Value;
                if (payloadStart + length > end) length = (int)Math.Max(0, end - payloadStart);
                var buffer = new byte[length];
                int read = 0;
                while (read < length)
                {
                    int n = fs.Read(buffer, read, length - read);
                    if (n <= 0) break;
                    read += n;
                }
                if (read > 0) ParseInfoElement(buffer.AsSpan(0, read), info);
                continue;
            }
            if (unknownSize || !size.HasValue)
            {
                // Unknown-size Cluster or other top-level element: stop safely.
                break;
            }
            long next = payloadStart + (long)Math.Min(size.Value, (ulong)long.MaxValue);
            if (next <= elementStart || next > end) break;
            fs.Position = next;
        }
    }

    private static void ParseInfoElement(ReadOnlySpan<byte> data, ClipMediaInfo info)
    {
        ulong timecodeScale = 1_000_000UL;
        double? durationUnits = null;
        long? dateUtcNs = null;
        int offset = 0;
        while (offset < data.Length)
        {
            int consumed = ReadEbmlId(data.Slice(offset), out ulong id);
            if (consumed <= 0) break;
            offset += consumed;
            int sizeConsumed = ReadEbmlSize(data.Slice(offset), out ulong size, out bool unknown);
            if (sizeConsumed <= 0) break;
            offset += sizeConsumed;
            if (unknown || size > (ulong)(data.Length - offset)) break;
            int length = (int)size;
            var payload = data.Slice(offset, length);
            switch (id)
            {
                case EbmlIdTimecodeScale:
                    if (length >= 1 && length <= 8)
                    {
                        ulong value = 0;
                        for (int i = 0; i < length; i++) value = (value << 8) | payload[i];
                        if (value > 0) timecodeScale = value;
                    }
                    break;
                case EbmlIdDuration:
                    if (length == 4)
                    {
                        float f = BinaryPrimitives.ReadSingleBigEndian(payload);
                        if (float.IsFinite(f) && f > 0) durationUnits = f;
                    }
                    else if (length == 8)
                    {
                        double d = BinaryPrimitives.ReadDoubleBigEndian(payload);
                        if (double.IsFinite(d) && d > 0) durationUnits = d;
                    }
                    break;
                case EbmlIdDateUtc:
                    if (length == 8) dateUtcNs = BinaryPrimitives.ReadInt64BigEndian(payload);
                    break;
            }
            offset += length;
        }

        if (dateUtcNs.HasValue)
        {
            try
            {
                long ticks = dateUtcNs.Value / 100;
                var dt = MatroskaEpoch.AddTicks(ticks);
                if (dt.Year is >= 1990 and <= 2100) info.RecordedAtUtc = dt;
            }
            catch { }
        }
        if (durationUnits.HasValue && timecodeScale > 0)
        {
            double seconds = durationUnits.Value * timecodeScale / 1_000_000_000.0;
            info.DurationSeconds = RoundSeconds(seconds);
        }
    }

    private const ulong EbmlIdEbml = 0x1A45DFA3;
    private const ulong EbmlIdSegment = 0x18538067;
    private const ulong EbmlIdInfo = 0x1549A966;
    private const ulong EbmlIdTimecodeScale = 0x2AD7B1;
    private const ulong EbmlIdDuration = 0x4489;
    private const ulong EbmlIdDateUtc = 0x4461;

    private static ulong? ReadEbmlId(Stream s)
    {
        int first = s.ReadByte();
        if (first <= 0) return null;
        int length = 1;
        int mask = 0x80;
        while (length <= 4 && (first & mask) == 0)
        {
            length++;
            mask >>= 1;
        }
        if (length > 4) return null;
        ulong value = (ulong)first;
        for (int i = 1; i < length; i++)
        {
            int b = s.ReadByte();
            if (b < 0) return null;
            value = (value << 8) | (ulong)b;
        }
        return value;
    }

    private static int ReadEbmlId(ReadOnlySpan<byte> data, out ulong id)
    {
        id = 0;
        if (data.Length < 1) return 0;
        int first = data[0];
        if (first == 0) return 0;
        int length = 1;
        int mask = 0x80;
        while (length <= 4 && (first & mask) == 0)
        {
            length++;
            mask >>= 1;
        }
        if (length > 4 || data.Length < length) return 0;
        ulong value = 0;
        for (int i = 0; i < length; i++) value = (value << 8) | data[i];
        id = value;
        return length;
    }

    private static bool TryReadEbmlSize(Stream s, out ulong? size, out bool unknown)
    {
        size = null;
        unknown = false;
        int first = s.ReadByte();
        if (first <= 0) return false;
        int length = 1;
        int mask = 0x80;
        while (length <= 8 && (first & mask) == 0)
        {
            length++;
            mask >>= 1;
        }
        if (length > 8 || mask == 0) return false;
        ulong value = (ulong)(first & (mask - 1));
        bool allOnes = (first & (mask - 1)) == (mask - 1);
        for (int i = 1; i < length; i++)
        {
            int b = s.ReadByte();
            if (b < 0) return false;
            value = (value << 8) | (ulong)b;
            allOnes = allOnes && b == 0xFF;
        }
        if (allOnes)
        {
            unknown = true;
            return true;
        }
        size = value;
        return true;
    }

    private static int ReadEbmlSize(ReadOnlySpan<byte> data, out ulong size, out bool unknown)
    {
        size = 0;
        unknown = false;
        if (data.Length < 1) return 0;
        int first = data[0];
        if (first == 0) return 0;
        int length = 1;
        int mask = 0x80;
        while (length <= 8 && (first & mask) == 0)
        {
            length++;
            mask >>= 1;
        }
        if (length > 8 || mask == 0 || data.Length < length) return 0;
        ulong value = (ulong)(first & (mask - 1));
        bool allOnes = (first & (mask - 1)) == (mask - 1);
        for (int i = 1; i < length; i++)
        {
            value = (value << 8) | data[i];
            allOnes = allOnes && data[i] == 0xFF;
        }
        if (allOnes) unknown = true;
        else size = value;
        return length;
    }

    private static bool TrySkip(FileStream fs, long count)
    {
        if (count < 0) return false;
        long target = fs.Position + count;
        if (target > fs.Length) target = fs.Length;
        fs.Position = target;
        return true;
    }

    private static bool ReadExactly(Stream s, Span<byte> buffer)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = s.Read(buffer[read..]);
            if (n <= 0) return false;
            read += n;
        }
        return true;
    }

    private static int? RoundSeconds(double? seconds)
    {
        if (!seconds.HasValue || double.IsNaN(seconds.Value) || double.IsInfinity(seconds.Value) || seconds.Value <= 0)
            return null;
        double rounded = Math.Round(seconds.Value, MidpointRounding.AwayFromZero);
        if (rounded < 1) rounded = 1;
        if (rounded > int.MaxValue) return int.MaxValue;
        return (int)rounded;
    }
}
