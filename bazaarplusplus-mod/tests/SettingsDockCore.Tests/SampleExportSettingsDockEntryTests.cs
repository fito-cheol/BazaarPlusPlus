#nullable enable
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Game.SampleExport;
using BazaarPlusPlus.Game.Settings;
using BazaarPlusPlus.Storage.Export;
using Xunit;

namespace SettingsDockCore.Tests;

public sealed class SampleExportSettingsDockEntryTests
{
    [Fact]
    public async Task Sample_export_action_runs_in_background_and_reports_file_name()
    {
        var entry = new SampleExportSettingsDockEntry(
            () => true,
            () =>
                new SampleExportResult(
                    "/tmp/bpp-export-20261215-050607.zip",
                    Array.Empty<SampleExportFile>()
                )
        );
        var row = entry.Build(Settings());

        Assert.Equal("SampleExport", row.Key);
        Assert.Equal(BppSettingsControlKind.Action, row.ControlKind);
        Assert.False(row.CollapseAfterActivate);
        Assert.Equal("샘플 ZIP 내보내기", row.ResolveLabel("ko"));
        Assert.True(row.IsActive());

        row.Activate!();

        for (var attempt = 0; attempt < 100; attempt++)
        {
            if (row.ResolveLabel("ko").Contains("bpp-export-20261215-050607.zip"))
                break;
            await Task.Delay(10);
        }

        Assert.Contains("bpp-export-20261215-050607.zip", row.ResolveLabel("ko"));
        Assert.True(row.IsActive());
    }

    [Fact]
    public void Sample_export_action_is_inactive_without_database()
    {
        var entry = new SampleExportSettingsDockEntry(
            () => false,
            () => throw new InvalidOperationException("must not run")
        );

        Assert.False(entry.Build(Settings()).IsActive());
    }

    private static BppSettings Settings() => new(new MemoryStore());

    private sealed class MemoryStore : IBppSettingsStore
    {
        public ISetting<T> Bind<T>(
            string section,
            string key,
            T defaultValue,
            string description,
            SettingRange<T>? acceptableRange = null
        )
            where T : IComparable => new Setting<T> { Value = defaultValue };

        private sealed class Setting<T> : ISetting<T>
        {
            public T Value { get; set; } = default!;
        }
    }
}
