using AdvancedInvertedWingBack;
using FM.UI;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using SI.Translation;

namespace AiwbTrace;

// FM stores only the numeric ID in TranslationID. Resolve the private
// English strings only while the trial role is registered in this process.
internal static class RoleText
{
    private const int First = 0x41495742;
    private static readonly string[] Text =
    {
        Role.Description, "Moves inside and underlaps into the attacking midfield pocket.",
        "Cut Inside With Ball", "Make More Runs", "Move Into Channels"
    };
    private static volatile bool enabled;
    private static TranslationID Id(int index) => new(First + index, Text[index]);

    internal static void Initialise(RoleDataEntry entry, RoleDataEntry advanced, RoleDataEntry channel)
    {
        // Use FM's own concepts for the two runs, in the same order as
        // the instructions. Never edit either source role or its array.
        var forward = advanced.m_roleLabelsArray[0];
        var inside = channel.m_roleLabelsArray[0];
        if (forward.RoleLabelIcon != "game-concepts-gets-further-forward" ||
            inside.RoleLabelIcon != "game-concepts-runs-into-channels")
            throw new InvalidOperationException("Unexpected role labels");
        var labels = new Il2CppReferenceArray<RoleLabel>(2);
        labels[0] = forward;
        labels[1] = inside;
        entry.m_roleLabelsArray = labels;
        entry.m_roleDescriptionTranslation = Id(0);
        entry.m_playerRoleMovementTooltip = Id(1);
        var instructions = new Il2CppStructArray<TranslationID>(3);
        for (int i = 0; i < instructions.Length; ++i) instructions[i] = Id(i + 2);
        entry.m_rolePlayerInstructions = instructions;
        enabled = true;
        for (int i = 0; i < Text.Length; ++i)
        {
            var id = i == 0 ? entry.RoleDescriptionTranslation : i == 1
                ? entry.PlayerRoleMovementTooltip : entry.RolePlayerInstructions[i - 2];
            if (id.GetTranslatedString() != Text[i])
                throw new InvalidOperationException("AIWB role text unavailable");
        }
        TracePlugin.Menu("Role description, movement tooltip and three instruction strings resolved.");
        TracePlugin.Menu("AIWB forward and channel role labels registered.");
    }

    internal static void Clear() => enabled = false;

    [HarmonyPatch(typeof(Translation), "op_Implicit", typeof(Translation))]
    private static class Resolve
    {
        [HarmonyPrepare]
        private static bool Prepare() => TracePlugin.MenuEnabled &&
            Environment.GetEnvironmentVariable("FM27_AIWB_ROLE") == "1";

        [HarmonyPrefix]
        private static bool Prefix(Translation __0, ref string __result)
        {
            if (!enabled || __0 is null) return true;
            int index = __0.m_translationID - First;
            if ((uint)index >= Text.Length) return true;
            __result = Text[index];
            return false;
        }
    }
}
