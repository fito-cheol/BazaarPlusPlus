using RunAi;
using Xunit;

namespace RunAi.Tests;

public class GoldTableTests
{
    [Fact]
    public void Gold_value_never_drops_as_gold_grows_and_flattens_at_high_gold()
    {
        foreach (var (key, v) in GoldTable.All)
        {
            for (var g = 1; g < v.Length; g++)
                Assert.True(v[g] >= v[g - 1] - 1e-9, $"D{key.Day}H{key.Hour}: {g - 1}→{g}골드에서 값이 줄어듦");
            var last = v.Length - 1;
            Assert.True(v[last] - v[last - 50] <= v[50] - v[0] + 1e-9, $"D{key.Day}H{key.Hour}: 많이 모을수록 더 빨리 늘어남");
        }
    }

    [Fact]
    public void Value_past_the_table_uses_the_nearest_row_and_caps_gold()
    {
        Assert.Equal(GoldTable.Value(1, 1, 300), GoldTable.Value(1, 1, 5000));
        Assert.True(GoldTable.Value(1, 1, 30) >= GoldTable.Value(1, 1, 0));
    }
}
