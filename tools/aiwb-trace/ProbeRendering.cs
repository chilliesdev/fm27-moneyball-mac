using FM.Graphics.Lighting;
using HarmonyLib;

namespace AiwbTrace;

// Both post-match crashes reached WaitForProbeRender.MoveNext through
// CancellationTokenSource.ExecuteCallbackHandlers. Prevent this optional
// reflection pass from starting. Leave exception and cancellation handling
// unchanged. TracePlugin.Load restricts this to the verified Mac test copy.
[HarmonyPatch(typeof(PresetLightingSystem), "TryRenderProbes")]
internal static class ProbeRendering
{
    private static int skipped;

    [HarmonyPrepare]
    private static bool Prepare() => TracePlugin.MenuEnabled &&
        Environment.GetEnvironmentVariable("FM27_AIWB_ROLE") == "1";

    [HarmonyPrefix]
    private static bool Prefix()
    {
        if (Interlocked.Exchange(ref skipped, 1) == 0)
            TracePlugin.Menu("Skipped dynamic reflection probe rendering in the isolated client.");
        return false;
    }
}
