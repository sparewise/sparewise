using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

public sealed class SimilarImagesTests
{
    private static byte[] Gradient(int start, int step)
    {
        var g = new byte[72];
        for (var y = 0; y < 8; y++)
        for (var x = 0; x < 9; x++)
            g[y * 9 + x] = (byte)Math.Clamp(start + (y % 2 == 0 ? x : 8 - x) * step, 0, 255);
        return g;
    }

    [Fact]
    public void The_fingerprint_records_whether_each_dot_is_brighter_than_its_right_neighbour()
    {
        var falling = new byte[72];
        for (var i = 0; i < 72; i++) falling[i] = (byte)(200 - i % 9 * 10);   // each row gets darker to the right

        Assert.Equal(ulong.MaxValue, SimilarImages.DifferenceHash(falling));
        Assert.Equal(0UL, SimilarImages.DifferenceHash(new byte[72]));
    }

    [Fact]
    public void A_brighter_copy_of_a_picture_has_the_same_fingerprint()
    {
        Assert.Equal(SimilarImages.DifferenceHash(Gradient(20, 10)), SimilarImages.DifferenceHash(Gradient(60, 10)));
    }

    [Fact]
    public void Alike_pictures_are_grouped_and_different_ones_kept_apart()
    {
        const ulong photo = 0xF0F0_F0F0_0F0F_0F0FUL;
        var groups = SimilarImages.Group(
        [
            ("burst1.jpg", photo),
            ("burst2.jpg", photo ^ 0b101),           // 2 bits differ
            ("burst3.jpg", photo ^ 0b1110000),       // 3 bits differ
            ("other.jpg", ~photo),                   // all bits differ
            ("lonely.jpg", 0x1234_5678_9ABC_DEF0UL)
        ]);

        var group = Assert.Single(groups);
        Assert.Equal(["burst1.jpg", "burst2.jpg", "burst3.jpg"], group);
    }

    [Theory]
    [InlineData(0UL, 0UL, 0)]
    [InlineData(0UL, 0b1011UL, 3)]
    [InlineData(0UL, ulong.MaxValue, 64)]
    public void Distance_counts_differing_bits(ulong a, ulong b, int expected) =>
        Assert.Equal(expected, SimilarImages.Distance(a, b));
}
