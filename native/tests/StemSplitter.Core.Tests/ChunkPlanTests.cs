using StemSplitter.Core.Engine;

namespace StemSplitter.Core.Tests;

public class ChunkPlanTests
{
    [Theory]
    [InlineData(0, 10, 0)]
    [InlineData(1, 10, 1)]
    [InlineData(10, 10, 1)]
    [InlineData(11, 10, 2)]
    [InlineData(441000, 441000, 1)]
    [InlineData(14_949_000, 441000, 34)]
    public void NumChunks_is_ceiling_division(long samples, int chunk, int expected) =>
        Assert.Equal(expected, new ChunkPlan(samples, chunk).NumChunks);

    [Fact]
    public void Bounds_cover_the_track_and_the_last_chunk_is_short()
    {
        var plan = new ChunkPlan(25, 10);
        Assert.Equal((0L, 10L), plan.Bounds(0));
        Assert.Equal((10L, 20L), plan.Bounds(1));
        Assert.Equal((20L, 25L), plan.Bounds(2));
        Assert.Throws<ArgumentOutOfRangeException>(() => plan.Bounds(3));
        Assert.Throws<ArgumentOutOfRangeException>(() => plan.Bounds(-1));
    }

    [Fact]
    public void ChunkAt_finds_the_chunk_holding_a_sample()
    {
        var plan = new ChunkPlan(25, 10);
        Assert.Equal(0, plan.ChunkAt(0));
        Assert.Equal(0, plan.ChunkAt(9));
        Assert.Equal(1, plan.ChunkAt(10));
        Assert.Equal(2, plan.ChunkAt(24));
        Assert.Throws<ArgumentOutOfRangeException>(() => plan.ChunkAt(25));
        Assert.Throws<ArgumentOutOfRangeException>(() => plan.ChunkAt(-1));
    }

    [Fact]
    public void Invalid_plans_are_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChunkPlan(10, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChunkPlan(-1, 10));
    }
}
