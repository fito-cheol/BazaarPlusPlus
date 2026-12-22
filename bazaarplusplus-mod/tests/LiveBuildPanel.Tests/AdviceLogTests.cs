using BazaarPlusPlus.Game.ChoiceGuide;
using Newtonsoft.Json.Linq;
using Xunit;

namespace LiveBuildPanel.Tests;

public sealed class AdviceLogTests
{
    private static (AdviceLog Log, List<(string Path, string Text)> Lines, List<Exception> Errors) Make(Func<int, bool>? fail = null)
    {
        var lines = new List<(string, string)>();
        var errors = new List<Exception>();
        var calls = 0;
        var log = new AdviceLog(
            Path.Combine("root", AdviceLog.FolderName),
            errors.Add,
            (path, text) =>
            {
                if (fail?.Invoke(calls++) == true)
                    throw new IOException("disk full");
                lines.Add((path, text));
            },
            work => work()
        );
        return (log, lines, errors);
    }

    private static JObject Shop(string kind, double? next = null) =>
        new() { ["kind"] = kind, ["next_shops"] = next is { } n ? new JObject { ["average"] = n } : null };

    [Fact]
    public async Task SameContentIsWrittenOnce()
    {
        var (log, lines, _) = Make();
        log.Record("run-1", Shop("Weak"), 1);
        log.Record("run-1", Shop("Weak"), 2, new JObject { ["read_ms"] = 3.1 });
        log.Record("run-1", Shop("Weak"), 3, new JObject { ["read_ms"] = 4.2 });
        await log.Flush();
        Assert.Single(lines);
        Assert.EndsWith(Path.Combine("root", "AdviceLog", "run-1.jsonl"), lines[0].Path);
        var line = JObject.Parse(lines[0].Text);
        Assert.Equal(1, (long)line["t"]!);
        Assert.Equal("run-1", (string)line["run_id"]!);
    }

    [Fact]
    public async Task LateNextShopResultIsANewLine()
    {
        var (log, lines, _) = Make();
        log.Record("run-1", Shop("Weak"), 1);
        log.Record("run-1", Shop("Weak", 0.31), 2);
        await log.Flush();
        Assert.Equal(2, lines.Count);
        Assert.Equal(0.31, (double)JObject.Parse(lines[1].Text)["next_shops"]!["average"]!);
    }

    [Fact]
    public async Task UnableToJudgeIsRecordedWithItsReason()
    {
        var (log, lines, _) = Make();
        log.Record("run-1", new JObject { ["kind"] = "none", ["reason"] = "empty_sample" }, 1);
        log.Record("run-1", Shop(nameof(ShopActionKind.NoMatch)), 2);
        await log.Flush();
        Assert.Equal("empty_sample", (string)JObject.Parse(lines[0].Text)["reason"]!);
        Assert.Equal("NoMatch", (string)JObject.Parse(lines[1].Text)["kind"]!);
    }

    [Fact]
    public async Task FailedWritesAreReportedOnceAndLaterWritesGoOn()
    {
        var (log, lines, errors) = Make(call => call < 2);
        log.Record("run-1", Shop("Weak"), 1);
        log.Record("run-1", Shop("Buy"), 2);
        log.Record("run-1", Shop("SaveGold"), 3);
        await log.Flush();
        Assert.Single(errors);
        Assert.Single(lines);
        Assert.Equal("SaveGold", (string)JObject.Parse(lines[0].Text)["kind"]!);
    }

    [Fact]
    public void RunIdCannotLeaveTheFolder()
    {
        var (log, lines, _) = Make();
        log.Record("../../BundleOutbox/x", Shop("Weak"), 1);
        Assert.Equal(Path.Combine("root", "AdviceLog"), Path.GetDirectoryName(lines[0].Path));
    }
}
