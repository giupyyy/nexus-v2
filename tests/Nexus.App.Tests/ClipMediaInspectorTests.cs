using System.Buffers.Binary;
using System.IO;
using System.Text;
using Nexus.App.Services;
using Xunit;

namespace Nexus.App.Tests;

public class ClipMediaInspectorTests : IDisposable
{
    private readonly string _dir;

    public ClipMediaInspectorTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "nexus-clip-media-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static byte[] Box(string type, byte[] payload)
    {
        var result = new byte[8 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(0, 4), (uint)result.Length);
        Encoding.ASCII.GetBytes(type, result.AsSpan(4, 4));
        payload.CopyTo(result.AsSpan(8));
        return result;
    }

    private static byte[] Concat(params byte[][] parts)
    {
        int total = parts.Sum(p => p.Length);
        var result = new byte[total];
        int offset = 0;
        foreach (var part in parts)
        {
            part.CopyTo(result.AsSpan(offset));
            offset += part.Length;
        }
        return result;
    }

    private static byte[] MvhdV0(uint creationSecondsSince1904, uint timescale, uint duration)
    {
        var payload = new byte[100];
        payload[0] = 0; // version 0
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(4, 4), creationSecondsSince1904);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(8, 4), creationSecondsSince1904);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(12, 4), timescale);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(16, 4), duration);
        return Box("mvhd", payload);
    }

    private static byte[] MvhdV1(ulong creationSecondsSince1904, uint timescale, ulong duration)
    {
        var payload = new byte[112];
        payload[0] = 1; // version 1
        BinaryPrimitives.WriteUInt64BigEndian(payload.AsSpan(4, 8), creationSecondsSince1904);
        BinaryPrimitives.WriteUInt64BigEndian(payload.AsSpan(12, 8), creationSecondsSince1904);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(20, 4), timescale);
        BinaryPrimitives.WriteUInt64BigEndian(payload.AsSpan(24, 8), duration);
        return Box("mvhd", payload);
    }

    private static byte[] EbmlId(byte[] id, byte[] payload)
    {
        Assert.True(payload.Length < 127);
        var header = new byte[id.Length + 1];
        id.CopyTo(header, 0);
        header[^1] = (byte)(0x80 | payload.Length);
        return Concat(header, payload);
    }

    private static byte[] UIntBytes(ulong value, int length)
    {
        var bytes = new byte[length];
        for (int i = length - 1; i >= 0; i--)
        {
            bytes[i] = (byte)(value & 0xFF);
            value >>= 8;
        }
        return bytes;
    }

    private string Write(string name, byte[] content)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, content);
        return path;
    }

    [Fact]
    public void Mp4_Version0_Reads_Exact_Creation_Time_And_Duration()
    {
        var expected = new DateTime(2026, 12, 31, 20, 0, 0, DateTimeKind.Utc);
        var epoch = new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        uint creation = (uint)(expected - epoch).TotalSeconds;
        var mp4 = Write("clip.mp4", Concat(
            Box("ftyp", Encoding.ASCII.GetBytes("isom")),
            Box("moov", MvhdV0(creation, 1000, 42500))));

        var info = ClipMediaInspector.Inspect(mp4);

        Assert.Equal("mp4", info.Source);
        Assert.Equal(expected, info.RecordedAtUtc);
        Assert.Equal(43, info.DurationSeconds);
    }

    [Fact]
    public void Mp4_Version1_Reads_Creation_Time_And_Duration()
    {
        var expected = new DateTime(2027, 1, 1, 12, 30, 0, DateTimeKind.Utc);
        var epoch = new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        ulong creation = (ulong)(expected - epoch).TotalSeconds;
        var mp4 = Write("clip-v1.mov", Concat(
            Box("ftyp", Encoding.ASCII.GetBytes("qt  ")),
            Box("moov", MvhdV1(creation, 600, 36000))));

        var info = ClipMediaInspector.Inspect(mp4);

        Assert.Equal("mp4", info.Source);
        Assert.Equal(expected, info.RecordedAtUtc);
        Assert.Equal(60, info.DurationSeconds);
    }

    [Fact]
    public void Mp4_Zero_Metadata_Stays_Null_And_File_Is_Not_Modified()
    {
        var mp4 = Write("zero.mp4", Concat(
            Box("ftyp", Encoding.ASCII.GetBytes("isom")),
            Box("moov", MvhdV0(0, 1000, 0))));
        var beforeWrite = File.GetLastWriteTimeUtc(mp4);
        var beforeLength = new FileInfo(mp4).Length;

        var info = ClipMediaInspector.Inspect(mp4);

        Assert.Equal("mp4", info.Source);
        Assert.Null(info.RecordedAtUtc);
        Assert.Null(info.DurationSeconds);
        Assert.Equal(beforeWrite, File.GetLastWriteTimeUtc(mp4));
        Assert.Equal(beforeLength, new FileInfo(mp4).Length);
    }

    [Fact]
    public void Mkvm_Info_Reads_DateUtc_And_Duration()
    {
        var expected = new DateTime(2026, 12, 31, 20, 0, 0, DateTimeKind.Utc);
        var epoch = new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        long dateNs = (expected - epoch).Ticks * 100;
        var durationPayload = new byte[8];
        BinaryPrimitives.WriteDoubleBigEndian(durationPayload, 42_500); // ticks at 1 ms scale = 42.5 s
        var datePayload = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(datePayload, dateNs);

        var infoPayload = Concat(
            EbmlId(new byte[] { 0x2A, 0xD7, 0xB1 }, UIntBytes(1_000_000, 3)),
            EbmlId(new byte[] { 0x44, 0x89 }, durationPayload),
            EbmlId(new byte[] { 0x44, 0x61 }, datePayload));
        var segment = EbmlId(new byte[] { 0x18, 0x53, 0x80, 0x67 }, EbmlId(new byte[] { 0x15, 0x49, 0xA9, 0x66 }, infoPayload));
        var file = Write("clip.mkv", Concat(
            EbmlId(new byte[] { 0x1A, 0x45, 0xDF, 0xA3 }, new byte[] { 0x42, 0x86, 0x81, 0x01 }),
            segment));

        var info = ClipMediaInspector.Inspect(file);

        Assert.Equal("mkv", info.Source);
        Assert.Equal(expected, info.RecordedAtUtc);
        Assert.Equal(43, info.DurationSeconds);
    }

    [Fact]
    public void Mkv_Without_Date_And_Duration_Stays_Null()
    {
        var infoPayload = EbmlId(new byte[] { 0x2A, 0xD7, 0xB1 }, UIntBytes(1_000_000, 3));
        var segment = EbmlId(new byte[] { 0x18, 0x53, 0x80, 0x67 }, EbmlId(new byte[] { 0x15, 0x49, 0xA9, 0x66 }, infoPayload));
        var file = Write("nodate.webm", Concat(
            EbmlId(new byte[] { 0x1A, 0x45, 0xDF, 0xA3 }, Array.Empty<byte>()),
            segment));

        var info = ClipMediaInspector.Inspect(file);

        Assert.Equal("mkv", info.Source);
        Assert.Null(info.RecordedAtUtc);
        Assert.Null(info.DurationSeconds);
    }

    [Fact]
    public void Missing_File_And_Garbage_Return_Empty_Info()
    {
        var missing = ClipMediaInspector.Inspect(Path.Combine(_dir, "missing.mp4"));
        Assert.Null(missing.RecordedAtUtc);
        Assert.Null(missing.DurationSeconds);
        Assert.Equal(string.Empty, missing.Source);

        var garbage = Write("garbage.mp4", Encoding.ASCII.GetBytes("this is not a video file at all"));
        var garbageInfo = ClipMediaInspector.Inspect(garbage);
        Assert.Null(garbageInfo.RecordedAtUtc);
        Assert.Null(garbageInfo.DurationSeconds);
        Assert.Equal(string.Empty, garbageInfo.Source);
    }
}
