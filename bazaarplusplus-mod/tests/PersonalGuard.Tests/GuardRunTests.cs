using System.Reflection;
using System.Reflection.Emit;
using BazaarPlusPlus.PersonalGuard;
using Xunit;

namespace PersonalGuard.Tests;

// A fake Tempo layout: <tmp>/game/buildx64/BepInEx/plugins and <tmp>/game/BazaarPlusPlusV6.
[Collection("guard")]
public sealed class GuardRunTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bpp-guard-" + Guid.NewGuid().ToString("N"));
    private readonly string _game;
    private readonly string _plugins;
    private readonly string _overlay;
    private readonly List<string> _log = new();
    private static readonly DateTime Now = new(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc);

    public GuardRunTests()
    {
        _game = Path.Combine(_root, "game", "buildx64");
        _plugins = Path.Combine(_game, "BepInEx", "plugins");
        _overlay = Path.Combine(_root, "game", "BazaarPlusPlusV6", "PersonalOverlay");
        Directory.CreateDirectory(_plugins);
        GuardRun.BeforeReplace = null;
    }

    public void Dispose()
    {
        GuardRun.BeforeReplace = null;
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    // A real assembly file with the given version and a marker, so hashes differ per build.
    private static void WriteDll(string path, string version, string marker)
    {
        var name = new AssemblyName(Path.GetFileNameWithoutExtension(path)) { Version = Version.Parse(version) };
        var builder = new PersistedAssemblyBuilder(name, typeof(object).Assembly);
        var module = builder.DefineDynamicModule(name.Name!);
        module.DefineType("Marker_" + marker.Replace('.', '_').Replace('-', '_'), TypeAttributes.Public).CreateType();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = File.Create(path);
        builder.Save(stream);
    }

    private void Install(string version = "6.6.7")
    {
        var current = Path.Combine(_overlay, "current");
        var lines = new List<string> { "version " + version, "commit test" };
        foreach (var name in GuardRun.DllNames)
        {
            WriteDll(Path.Combine(current, name), version, "personal" + version);
            File.Copy(Path.Combine(current, name), Path.Combine(_plugins, name), true);
            lines.Add($"sha256 {name} {GuardRun.Sha256(Path.Combine(current, name))}");
        }
        File.WriteAllLines(Path.Combine(current, "record.txt"), lines);
    }

    private void Korean(string version, string marker = "ko")
    {
        foreach (var name in GuardRun.DllNames)
            WriteDll(Path.Combine(_plugins, name), version, marker + version);
    }

    private GuardRun.Outcome Run() => GuardRun.Run(_game, _log.Add, _log.Add, () => Now);

    private bool PersonalInPlace() =>
        GuardRun.DllNames.All(n => GuardRun.Sha256(Path.Combine(_plugins, n)) == GuardRun.Sha256(Path.Combine(_overlay, "current", n)));

    private string[] Backups() =>
        Directory.Exists(Path.Combine(_root, "game", "BazaarPlusPlusV6", "PersonalOverlayBackup"))
            ? Directory.GetDirectories(Path.Combine(_root, "game", "BazaarPlusPlusV6", "PersonalOverlayBackup"), "guard-*")
            : Array.Empty<string>();

    [Fact]
    public void UnchangedDoesNothing()
    {
        Install();
        var stamp = File.GetLastWriteTimeUtc(Path.Combine(_plugins, "BazaarPlusPlus.dll"));
        Assert.Equal("intact", Run().Action);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(Path.Combine(_plugins, "BazaarPlusPlus.dll")));
        Assert.Empty(Backups());
    }

    [Theory]
    [InlineData("6.6.7")]
    [InlineData("6.6.1")]
    public void SameOrOlderVersionIsRestored(string koVersion)
    {
        Install();
        Korean(koVersion);
        var outcome = Run();
        Assert.Equal("restored", outcome.Action);
        Assert.True(PersonalInPlace());
        Assert.Equal(Now, File.GetLastWriteTimeUtc(Path.Combine(_plugins, "BazaarPlusPlus.Core.dll")));
        var backup = Assert.Single(Backups());
        Assert.Equal(4, Directory.GetFiles(backup, "*.dll").Length);
        Assert.Empty(Directory.GetFiles(_plugins, "*.guard*"));
        Assert.Contains("last_action = restored", BazaarPlusPlus.TestSupport.TestInputs.Scratch(Path.Combine(_overlay, "guard-state.txt")));
    }

    [Fact]
    public void NewerVersionIsLeftAndLogged()
    {
        Install();
        Korean("6.6.8");
        var before = GuardRun.Sha256(Path.Combine(_plugins, "BazaarPlusPlus.dll"));
        Assert.Equal("personal_update_needed", Run().Action);
        Assert.Equal(before, GuardRun.Sha256(Path.Combine(_plugins, "BazaarPlusPlus.dll")));
        Assert.Contains(_log, line => line.Contains("newer than personal 6.6.7"));
        Assert.Empty(Backups());
    }

    [Fact]
    public void ACorruptCopyChangesNothing()
    {
        Install();
        Korean("6.6.1");
        File.AppendAllText(Path.Combine(_overlay, "current", "BazaarPlusPlus.Storage.dll"), "x");
        var before = GuardRun.Sha256(Path.Combine(_plugins, "BazaarPlusPlus.dll"));
        Assert.Equal("copy_corrupt", Run().Action);
        Assert.Equal(before, GuardRun.Sha256(Path.Combine(_plugins, "BazaarPlusPlus.dll")));
    }

    [Fact]
    public void AFailureHalfWayPutsEverythingBack()
    {
        Install();
        Korean("6.6.1");
        var before = GuardRun.DllNames.ToDictionary(n => n, n => GuardRun.Sha256(Path.Combine(_plugins, n)));
        GuardRun.BeforeReplace = name => { if (name == "BazaarPlusPlus.ModApi.dll") throw new IOException("locked"); };
        Assert.Equal("error", Run().Action);
        foreach (var n in GuardRun.DllNames)
            Assert.Equal(before[n], GuardRun.Sha256(Path.Combine(_plugins, n)));
        Assert.Empty(Directory.GetFiles(_plugins, "*.guard*"));
    }

    [Fact]
    public void DisabledDoesNothing()
    {
        Install();
        Korean("6.6.1");
        File.WriteAllText(Path.Combine(_overlay, "guard.ini"), "# PersonalGuard\nenabled = false\n");
        Assert.Equal("disabled", Run().Action);
        Assert.False(PersonalInPlace());
    }

    [Fact]
    public void RunningTwiceGivesTheSameResultAndOneBackup()
    {
        Install();
        Korean("6.6.1");
        var koSet = Path.Combine(_root, "ko-set");
        Directory.CreateDirectory(koSet);
        foreach (var n in GuardRun.DllNames)
            File.Copy(Path.Combine(_plugins, n), Path.Combine(koSet, n));
        Assert.Equal("restored", Run().Action);
        Assert.Equal("intact", Run().Action);
        // The Korean updater puts the same files in again (emitted assemblies differ per build, so copy).
        foreach (var n in GuardRun.DllNames)
            File.Copy(Path.Combine(koSet, n), Path.Combine(_plugins, n), true);
        Assert.Equal("restored", Run().Action);
        Assert.True(PersonalInPlace());
        Assert.Single(Backups()); // the same Korean files: no second backup
    }

    [Fact]
    public void AfterUninstallNothingIsRestored()
    {
        Install();
        // uninstall-overlay.ps1 moves current away (it does not delete it).
        Directory.Move(Path.Combine(_overlay, "current"), Path.Combine(_overlay, "retired-test"));
        Korean("6.6.1");
        Assert.Equal("not_installed", Run().Action);
        Assert.False(PersonalInPlace(Path.Combine(_overlay, "retired-test")));
    }

    private bool PersonalInPlace(string copies) =>
        GuardRun.DllNames.All(n => GuardRun.Sha256(Path.Combine(_plugins, n)) == GuardRun.Sha256(Path.Combine(copies, n)));

    [Fact]
    public void AllFourRemovedStaysRemoved()
    {
        Install();
        foreach (var n in GuardRun.DllNames)
            File.Delete(Path.Combine(_plugins, n));
        Assert.Equal("removed", Run().Action);
        Assert.Empty(Directory.GetFiles(_plugins, "*.dll"));
        Assert.Contains("last_action = removed", BazaarPlusPlus.TestSupport.TestInputs.Scratch(Path.Combine(_overlay, "guard-state.txt")));
    }

    [Fact]
    public void OneMissingIsPutBack()
    {
        Install();
        File.Delete(Path.Combine(_plugins, "BazaarPlusPlus.Storage.dll"));
        Assert.Equal("restored", Run().Action);
        Assert.True(PersonalInPlace());
    }

    [Fact]
    public void NoPersonalInstallDoesNothing() => Assert.Equal("not_installed", Run().Action);

    // Patcher order, as BepInEx 5.4.23's AssemblyPatcher runs it (read from BepInEx.Preloader.dll IL):
    // patchers sorted by "<assembly name>/<type>" in a SortedDictionary<string, …> (default comparer),
    // every Initialize in that order, then patching, then every Finalizer in that order, then plugins.
    [Theory]
    [InlineData("Initialize")]
    [InlineData("Finish")]
    public void TheGuardRunsAfterAnUpdaterThatSwapsInEitherStep(string koStep)
    {
        Install();
        var patchers = new SortedDictionary<string, (Action Initialize, Action Finish)>
        {
            ["BazaarKoUpdate.Patcher/BazaarKoUpdate.Patcher.Preloader"] = (
                () => { if (koStep == "Initialize") Korean("6.6.1"); },
                () => { if (koStep == "Finish") Korean("6.6.1"); }),
            ["BazaarPlusPlus.Updater/BazaarPlusPlus.Updater.BepInExPatcher"] = (() => { }, () => { }),
            ["zz.BazaarPlusPlus.PersonalGuard/BazaarPlusPlus.PersonalGuard.BepInExPatcher"] = (() => { }, () => Run()),
        };
        Assert.Equal("zz.BazaarPlusPlus.PersonalGuard/BazaarPlusPlus.PersonalGuard.BepInExPatcher", patchers.Keys.Last());
        foreach (var p in patchers.Values)
            p.Initialize();
        foreach (var p in patchers.Values)
            p.Finish();
        Assert.True(PersonalInPlace());
    }

    [Fact]
    public void LowercaseOrDigitNamesStillSortBeforeTheGuard()
    {
        // Names another patcher could plausibly use; "zz." stays after them with the default comparer.
        var names = new SortedSet<string> { "zz.BazaarPlusPlus.PersonalGuard/T", "bazaarkoupdate.patcher/T", "BazaarKoUpdate.Patcher/T", "0Harmony/T", "z.Other/T" };
        Assert.Equal("zz.BazaarPlusPlus.PersonalGuard/T", names.Last());
    }
}
