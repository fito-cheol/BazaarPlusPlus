#nullable enable
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace BazaarPlusPlus.PersonalGuard;

/// <summary>
/// Puts the four personal BazaarPlusPlus DLLs back when another installer replaced them with the
/// same or an older BPP version. A newer one is left alone ("personal update needed"): an old
/// personal build may not work with the newer game. No network; other mods' files are not touched.
/// </summary>
public static class GuardRun
{
    public static readonly string[] DllNames =
    {
        "BazaarPlusPlus.dll",
        "BazaarPlusPlus.Core.dll",
        "BazaarPlusPlus.ModApi.dll",
        "BazaarPlusPlus.Storage.dll",
    };

    public sealed class Outcome
    {
        public Outcome(string action, string reason) => (Action, Reason) = (action, reason);

        public string Action { get; }
        public string Reason { get; }
    }

    /// <summary>Test hook: runs before each file is moved into place (throw to simulate a failure).</summary>
    public static Action<string>? BeforeReplace { get; set; }

    public static string DataRoot(string gameRoot)
    {
        var build = new DirectoryInfo(gameRoot);
        var library = build.Parent;
        return build.Name.Equals("buildx64", StringComparison.OrdinalIgnoreCase)
            && library?.Name.Equals("game", StringComparison.OrdinalIgnoreCase) == true
            ? Path.Combine(library.FullName, "BazaarPlusPlusV6")
            : Path.Combine(gameRoot, "BazaarPlusPlusV6");
    }

    public static Outcome Run(string gameRoot, Action<string> info, Action<string> warn, Func<DateTime>? now = null)
    {
        var dataRoot = DataRoot(gameRoot);
        var overlay = Path.Combine(dataRoot, "PersonalOverlay");
        Outcome outcome;
        try
        {
            outcome = Decide(gameRoot, dataRoot, overlay, now ?? (() => DateTime.UtcNow));
        }
        catch (Exception error)
        {
            outcome = new Outcome("error", error.GetType().Name + ": " + error.Message);
        }
        if (outcome.Action is "restored" or "intact" or "disabled" or "not_installed" or "removed")
            info($"PersonalGuard {outcome.Action}: {outcome.Reason}");
        else
            warn($"PersonalGuard {outcome.Action}: {outcome.Reason}");
        if (outcome.Action != "not_installed")
            TryWriteState(overlay, outcome, now ?? (() => DateTime.UtcNow));
        return outcome;
    }

    private static Outcome Decide(string gameRoot, string dataRoot, string overlay, Func<DateTime> now)
    {
        var current = Path.Combine(overlay, "current");
        var recordPath = Path.Combine(current, "record.txt");
        if (!File.Exists(recordPath))
            return new Outcome("not_installed", "no personal copy (" + recordPath + ")");
        if (!Enabled(Path.Combine(overlay, "guard.ini")))
            return new Outcome("disabled", "guard.ini enabled = false");

        // record.txt (install-overlay.ps1): "version 6.6.7", "commit <sha>", "sha256 <name> <hex>".
        Version? personalVersion = null;
        var expected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in File.ReadAllLines(recordPath))
        {
            var parts = raw.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && parts[0] == "version")
                personalVersion = ParseVersion(parts[1]);
            else if (parts.Length == 3 && parts[0] == "sha256")
                expected[parts[1]] = parts[2].ToLowerInvariant();
        }
        if (personalVersion == null)
            return new Outcome("skipped", "record version unreadable");
        foreach (var name in DllNames)
        {
            var copy = Path.Combine(current, name);
            if (!expected.TryGetValue(name, out var hash) || !File.Exists(copy) || Sha256(copy) != hash)
                return new Outcome("copy_corrupt", name + " copy does not match record.txt; nothing changed");
        }

        var plugins = Path.Combine(gameRoot, "BepInEx", "plugins");
        // All four gone: BPP was removed on purpose (an installer's uninstall), so it stays removed.
        // One to three missing is a swap cut short, and is put back below.
        if (DllNames.All(name => !File.Exists(Path.Combine(plugins, name))))
            return new Outcome("removed", "no BazaarPlusPlus DLL in BepInEx/plugins; left removed");
        var changed = DllNames.Where(name => !File.Exists(Path.Combine(plugins, name)) || Sha256(Path.Combine(plugins, name)) != expected[name]).ToArray();
        if (changed.Length == 0)
            return new Outcome("intact", "personal " + personalVersion);

        // The version of what was installed over it, from the DLLs themselves (the .version file and
        // the managed manifest are not changed by the personal install).
        Version? installed = null;
        foreach (var name in changed)
        {
            var path = Path.Combine(plugins, name);
            if (!File.Exists(path))
                continue;
            Version? version;
            try
            {
                version = Normalize(AssemblyName.GetAssemblyName(path).Version);
            }
            catch (Exception)
            {
                return new Outcome("skipped", name + " version unreadable; nothing changed");
            }
            if (version == null)
                return new Outcome("skipped", name + " version unreadable; nothing changed");
            if (installed == null || version > installed)
                installed = version;
        }
        if (installed != null && installed > personalVersion)
            return new Outcome("personal_update_needed", $"installed BPP {installed} is newer than personal {personalVersion}; left as it is");

        Backup(dataRoot, plugins, now());
        Replace(current, plugins, now());
        return new Outcome("restored", $"{string.Join(", ", changed)} (installed BPP {installed?.ToString() ?? "missing"}, personal {personalVersion})");
    }

    // All four or none: the new files go next to the targets first, then each target is swapped,
    // and on any failure the swapped ones get their previous file back.
    private static void Replace(string current, string plugins, DateTime now)
    {
        var done = new List<(string Target, string Old)>();
        var staged = new List<string>();
        try
        {
            foreach (var name in DllNames)
            {
                var temp = Path.Combine(plugins, name + ".guardnew");
                File.Copy(Path.Combine(current, name), temp, true);
                staged.Add(temp);
            }
            foreach (var name in DllNames)
            {
                var target = Path.Combine(plugins, name);
                BeforeReplace?.Invoke(name);
                var old = target + ".guardold";
                if (File.Exists(old))
                    File.Delete(old);
                if (File.Exists(target))
                    File.Move(target, old);
                done.Add((target, old));
                File.Move(target + ".guardnew", target);
                // The chainloader caches by modified time: mark the file as new.
                File.SetLastWriteTimeUtc(target, now);
            }
        }
        catch
        {
            for (var i = done.Count - 1; i >= 0; i--)
            {
                var (target, old) = done[i];
                if (File.Exists(target) && File.Exists(old))
                    File.Delete(target);
                if (File.Exists(old))
                    File.Move(old, target);
            }
            foreach (var temp in staged.Where(File.Exists))
                File.Delete(temp);
            throw;
        }
        // Only the guard's own temporary files; the replaced DLLs are in the backup folder.
        foreach (var (_, old) in done)
            if (File.Exists(old))
                File.Delete(old);
    }

    // The files about to be replaced, unless a guard backup with the same hashes already exists.
    private static void Backup(string dataRoot, string plugins, DateTime now)
    {
        var root = Path.Combine(dataRoot, "PersonalOverlayBackup");
        var lines = DllNames.Select(name => Path.Combine(plugins, name)).Select(path => Path.GetFileName(path) + " " + (File.Exists(path) ? Sha256(path) : "missing")).ToArray();
        var key = string.Join("\n", lines);
        if (Directory.Exists(root))
            foreach (var dir in Directory.GetDirectories(root, "guard-*"))
            {
                var hashes = Path.Combine(dir, "hashes.txt");
                if (File.Exists(hashes) && File.ReadAllText(hashes).Replace("\r", "") == key)
                    return;
            }
        var target = Path.Combine(root, "guard-" + now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture));
        for (var n = 1; Directory.Exists(target); n++)
            target = Path.Combine(root, "guard-" + now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + "-" + n);
        Directory.CreateDirectory(target);
        foreach (var name in DllNames)
            if (File.Exists(Path.Combine(plugins, name)))
                File.Copy(Path.Combine(plugins, name), Path.Combine(target, name));
        File.WriteAllText(Path.Combine(target, "hashes.txt"), key);
    }

    private static bool Enabled(string ini)
    {
        if (!File.Exists(ini))
            return true;
        foreach (var raw in File.ReadAllLines(ini))
        {
            var line = raw.Trim();
            if (line.StartsWith("#") || !line.Contains('='))
                continue;
            var parts = line.Split(new[] { '=' }, 2);
            if (parts[0].Trim().Equals("enabled", StringComparison.OrdinalIgnoreCase))
                return !parts[1].Trim().Equals("false", StringComparison.OrdinalIgnoreCase);
        }
        return true;
    }

    private static void TryWriteState(string overlay, Outcome outcome, Func<DateTime> now)
    {
        try
        {
            // guard-state.txt: "key = value" lines, read by update-from-github.ps1 -Check.
            Directory.CreateDirectory(overlay);
            var statePath = Path.Combine(overlay, "guard-state.txt");
            var state = new Dictionary<string, string>();
            if (File.Exists(statePath))
                foreach (var line in File.ReadAllLines(statePath))
                    if (line.IndexOf(" = ", StringComparison.Ordinal) is var at and > 0)
                        state[line.Substring(0, at)] = line.Substring(at + 3);
            var stamp = now().ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
            state["last_run_at"] = stamp;
            state["last_action"] = outcome.Action;
            state["last_reason"] = outcome.Reason.Replace("\r", " ").Replace("\n", " ");
            if (outcome.Action == "restored")
            {
                state["last_restored_at"] = stamp;
                state["last_restored_reason"] = state["last_reason"];
            }
            File.WriteAllLines(statePath, state.Select(p => p.Key + " = " + p.Value));
        }
        catch (Exception)
        {
            // State is for -Check only.
        }
    }

    public static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var core = text!.Split('+', '-')[0];
        return Version.TryParse(core, out var v) ? Normalize(v) : null;
    }

    private static Version? Normalize(Version? v) => v == null ? null : new Version(v.Major, v.Minor, Math.Max(0, v.Build));

    public static string Sha256(string path)
    {
        using var sha = SHA256.Create();
        using var stream = File.OpenRead(path);
        var bytes = sha.ComputeHash(stream);
        var text = new StringBuilder(bytes.Length * 2);
        foreach (var b in bytes)
            text.Append(b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
        return text.ToString();
    }
}
