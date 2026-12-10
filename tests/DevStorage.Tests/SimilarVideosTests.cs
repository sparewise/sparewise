using System.Buffers.Binary;
using System.Text;
using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

public sealed class SimilarVideosTests
{
    private static byte[] Box(string type, byte[] content)
    {
        var b = new byte[8 + content.Length];
        BinaryPrimitives.WriteUInt32BigEndian(b, (uint)b.Length);
        Encoding.ASCII.GetBytes(type).CopyTo(b, 4);
        content.CopyTo(b, 8);
        return b;
    }

    private static byte[] Mvhd(uint timescale, ulong duration, bool version1)
    {
        var c = new byte[version1 ? 112 : 100];
        c[0] = (byte)(version1 ? 1 : 0);
        if (version1) { BinaryPrimitives.WriteUInt32BigEndian(c.AsSpan(20), timescale); BinaryPrimitives.WriteUInt64BigEndian(c.AsSpan(24), duration); }
        else { BinaryPrimitives.WriteUInt32BigEndian(c.AsSpan(12), timescale); BinaryPrimitives.WriteUInt32BigEndian(c.AsSpan(16), (uint)duration); }
        return Box("mvhd", c);
    }

    private static MemoryStream Mp4(params byte[][] boxes) => new(boxes.SelectMany(b => b).ToArray());

    [Fact]
    public void Reads_the_length_from_the_movie_header_wherever_it_sits()
    {
        var ftyp = Box("ftyp", Encoding.ASCII.GetBytes("isom0000"));
        // Header first (streaming files), version 0: 90,000 ticks at 1,000 per second.
        Assert.Equal(90.0, SimilarVideos.Mp4Seconds(Mp4(ftyp, Box("moov", Mvhd(1000, 90_000, false)), Box("mdat", new byte[64])))!.Value, 3);
        // Header after the media data (camera files), version 1.
        Assert.Equal(12.5, SimilarVideos.Mp4Seconds(Mp4(ftyp, Box("mdat", new byte[256]), Box("moov", Box("trak", new byte[16]).Concat(Mvhd(600, 7500, true)).ToArray())))!.Value, 3);
        // Not a movie.
        Assert.Null(SimilarVideos.Mp4Seconds(Mp4(ftyp, Box("mdat", new byte[16]))));
        Assert.Null(SimilarVideos.Mp4Seconds(new MemoryStream(new byte[4])));
    }

    [Fact]
    public void Copies_need_the_same_length_and_a_frame_that_looks_alike()
    {
        const ulong frame = 0xF0F0_F0F0_0F0F_0F0FUL;
        var nearFrame = frame ^ 0b1111UL;            // 4 bits apart: a re-encode or resize
        var otherFrame = ~frame;

        Assert.True(SimilarVideos.Alike((frame, 120.0), (nearFrame, 121.5)));       // within 2 %
        Assert.False(SimilarVideos.Alike((frame, 120.0), (nearFrame, 140.0)));      // different length: a different video
        Assert.False(SimilarVideos.Alike((frame, 120.0), (otherFrame, 120.0)));     // same length, different picture
        Assert.False(SimilarVideos.Alike((frame, null), (nearFrame, 120.0)));       // no length: only near-identical frames count
        Assert.True(SimilarVideos.Alike((frame, null), (frame ^ 0b1UL, null)));

        var groups = SimilarVideos.Group([("a.mp4", frame, 60.0), ("b.mov", nearFrame, 60.5), ("c.mp4", otherFrame, 60.0)]);
        Assert.Equal(["a.mp4", "b.mov"], Assert.Single(groups));
    }
}
