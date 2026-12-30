using FM.UI;
using HarmonyLib;
using SI.Bindable;
using SI.Bindable.Reference.Core;
using SI.Core;
using Values = Il2CppSystem.Collections.Generic.List<SI.Core.TypedValue>;

namespace AiwbTrace;

// Only inspect role menu schemas and option IDs. Never dump the player,
// tactic or other references from the menu or an event.
internal static class MenuProbe
{
    private static int samples;
    private static string Describe(TypedValue value, int depth = 0)
    {
        if (value == null) return "null";
        var obj = value.Get();
        var row = obj?.TryCast<DynamicReference>();
        if (row == null || depth >= 3) return value.DataType?.Name ?? "?";
        var fields = new List<string>();
        var it = row.GetEnumerator();
        var props = PropertyIdentifierSet.Instance;
        while (it.MoveNext() && fields.Count < 24)
        {
            var pair = it.Current;
            string name = props.HasID(pair.Key) ? props.GetInfo(pair.Key).Name : "-";
            string field = $"{pair.Key:x8}/{name}=" + Describe(pair.Value, depth + 1);
            if (name is "Role" or "RoleID" or "IPRole" or "Position" or "PositionMask" or "PropertyValue"
                or "InPossession" or "TeamSelectionIndex" or "OptionValue" or "Value" or "RoleValue")
            {
                string text = pair.Value?.AsString();
                if (ulong.TryParse(text, out ulong n)) field += $"({n})";
            }
            fields.Add(field);
        }
        return "{" + string.Join(",", fields) + "}";
    }

    internal static void Observe(string source, TypedValue options)
    {
        if (!TracePlugin.MenuEnabled || Interlocked.Increment(ref samples) > 12) return;
        try
        {
            var list = options?.Get()?.TryCast<Values>();
            if (list == null) TracePlugin.Menu(source + " " + Describe(options));
            else
            {
                TracePlugin.Menu($"{source} count={list.Count}");
                for (int i = 0; i < Math.Min(12, list.Count); i++)
                    TracePlugin.Menu($"{source} {i} {Describe(list[i])}");
            }
        }
        catch (Exception e) { TracePlugin.Failed(e); }
    }

    [HarmonyPatch(typeof(FMPitchIndicator), "OnPlayerRoleOptionsChanged")]
    private static class Indicator
    {
        [HarmonyPrepare] private static bool Prepare() => TracePlugin.MenuEnabled;
        [HarmonyPostfix] private static void Postfix(TypedValue __1) => Observe("Pitch", __1);
    }

    [HarmonyPatch(typeof(TacticRoleMenuModule), "_Init_b__8_1")]
    private static class Menu
    {
        [HarmonyPrepare] private static bool Prepare() => TracePlugin.MenuEnabled;
        [HarmonyPostfix] private static void Postfix(TacticRoleMenuShowEvent __0)
        {
            try { Observe("Menu", __0.AvailableRolesData); }
            catch (Exception e) { TracePlugin.Failed(e); }
        }
    }

    [HarmonyPatch(typeof(TacticRoleHandlerModule), "_Init_b__3_0")]
    private static class Handler
    {
        [HarmonyPrepare] private static bool Prepare() => TracePlugin.MenuEnabled;
        [HarmonyPostfix] private static void Postfix(RoleOptionEvent __0)
        {
            try { Observe("Choice", __0.Data); }
            catch (Exception e) { TracePlugin.Failed(e); }
        }
    }
}
