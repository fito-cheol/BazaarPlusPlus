#nullable enable
using BepInEx;
using BepInEx.Logging;
using Mono.Cecil;

namespace BazaarPlusPlus.PersonalGuard;

// BepInEx 5.4.23 (BepInEx.Preloader AssemblyPatcher): patchers are sorted by "<assembly name>/<type>",
// every Initialize runs, then the patching, then every Finalizer in the same order, then the
// chainloader loads the plugins. This assembly's name starts with "zz." so its Finalizer runs after
// those of other patchers, whichever of the two another updater uses to swap files.
public static class BepInExPatcher
{
    public static IEnumerable<string> TargetDLLs { get; } = Array.Empty<string>();

    public static void Patch(AssemblyDefinition assembly) { }

    public static void Finish()
    {
        ManualLogSource? source = null;
        try
        {
            source = Logger.CreateLogSource("BazaarPlusPlus.PersonalGuard");
            var log = source;
            GuardRun.Run(Paths.GameRootPath, message => log.LogInfo(message), message => log.LogWarning(message));
        }
        catch (Exception error)
        {
            // Never stop the game from starting.
            source?.LogWarning("PersonalGuard failed: " + error.Message);
        }
        finally
        {
            if (source != null)
                Logger.Sources.Remove(source);
        }
    }
}
