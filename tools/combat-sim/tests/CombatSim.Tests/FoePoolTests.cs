using CombatSim.Core;
using Xunit;

namespace CombatSim.Tests;

/// <summary>상대 풀에 봉인 판이 섞이면 읽기에서 멈춘다.</summary>
public class FoePoolTests
{
    [Fact]
    public void CleanPoolIsRead()
    {
        var pool = FoePool.Parse("""[{"id":"a","run":"b59051c3","day":3}]""");
        Assert.Equal(("a", "b59051c3", 3), pool.Single());
    }

    [Theory]
    [InlineData("795557ca")]
    [InlineData("8d016806")]
    [InlineData("c678065a")]
    [InlineData("81be19e1")]
    public void SealedRunStops(string run)
    {
        var e = Assert.Throws<InvalidDataException>(() => FoePool.Parse($$"""[{"id":"a","run":"b59051c3","day":3},{"id":"b","run":"{{run}}","day":4}]"""));
        Assert.Contains(run, e.Message);
    }
}
