using System.Globalization;
using AdvancedInvertedWingBack;
using FM.UI;
using HarmonyLib;
using SI.Bindable;
using SI.Bindable.Reference.Core;
using SI.Core;
using Slot = PlayingDataFlags.PositionMask;
using Values = Il2CppSystem.Collections.Generic.List<SI.Core.TypedValue>;

namespace AiwbTrace;

internal static class Visualiser
{
    private static int samples;
    private static TypedValue Read(DynamicReference row, string name, out uint key)
    {
        var it = row.GetEnumerator();
        var properties = PropertyIdentifierSet.Instance;
        while (it.MoveNext())
        {
            var pair = it.Current;
            if (!properties.HasID(pair.Key) || properties.GetInfo(pair.Key).Name != name) continue;
            key = pair.Key;
            return pair.Value;
        }
        key = 0;
        return null;
    }

    private static string Plain(TypedValue value) =>
        value?.AsString()?.Split((char)2)[^1].Trim((char)1, ' ');

    private static bool Number(DynamicReference row, string name, out uint key, out double value) =>
        double.TryParse(Plain(Read(row, name, out key)), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
        && double.IsFinite(value);

    private static DynamicReference Copy(DynamicReference original)
    {
        var copy = new DynamicReference();
        var it = original.GetEnumerator();
        while (it.MoveNext()) copy[it.Current.Key] = it.Current.Value;
        return copy;
    }

    [HarmonyPatch(typeof(FMTacticsWithPhases), "ReadProjectionResult")]
    private static class Preview
    {
        [HarmonyPrepare] private static bool Prepare() => TracePlugin.MenuEnabled &&
            Environment.GetEnvironmentVariable("FM27_AIWB_ROLE") == "1";

        // Supply FM's existing pitch renderer with a private projection.
        // Never edit the binding result, tactic, opposition or game state.
        [HarmonyPrefix] private static void Prefix(FMTacticsWithPhases __instance, ref TypedValue __0)
        {
            try
            {
                var result = __0?.Get()?.TryCast<DynamicReference>();
                if (result == null || !Number(result, "BallPositionY", out _, out double depth)) return;
                var rows = Read(result, "ProjectedPlayerPositions", out var listKey)?.Get()?.TryCast<Values>();
                if (rows == null || rows.Count is < 1 or > 22) return;
                double? pivot = null;
                Span<Point> teammates = stackalloc Point[rows.Count];
                int count = 0, midfielders = 0, cm = -1;
                DynamicReference centre = null;
                var selected = new List<(int Index, Slot Slot, DynamicReference Row)>();
                for (int i = 0; i < rows.Count; i++)
                {
                    var row = rows[i]?.Get()?.TryCast<DynamicReference>();
                    if (row == null || !bool.TryParse(Plain(Read(row, "IsOpponent", out _)), out bool opponent) ||
                        opponent || !uint.TryParse(Plain(Read(row, "Position", out _)), out uint mask)) continue;
                    if (ulong.TryParse(Plain(Read(row, "Role", out _)), out ulong role) &&
                        role == Fm27TrialRole.Key && Role.Available((Slot)mask, true))
                    {
                        selected.Add((i, (Slot)mask, row));
                        continue;
                    }
                    if (MidfieldRotation.InCentralGroup((Slot)mask)) midfielders++;
                    if (MidfieldRotation.CanRotate((Slot)mask))
                    {
                        cm = i;
                        centre = row;
                        continue;
                    }
                    if (!Number(row, "GraphPointY", out _, out double py)) continue;
                    if ((mask & ~0x300000U) == (uint)Slot.DefensiveMidfielderCentre)
                        pivot = Math.Max(pivot ?? py, py);
                    if (Number(row, "GraphPointX", out _, out double px))
                        teammates[count++] = new Point(px, py);
                }
                if (selected.Count == 0) return;
                Values updated = null;
                void Replace(int index, DynamicReference row, uint kx, uint ky, Point target)
                {
                    if (updated == null)
                    {
                        updated = new Values();
                        for (int j = 0; j < rows.Count; j++) updated.Add(rows[j]);
                    }
                    var replacement = Copy(row);
                    replacement[kx] = TypedValue.Create((float)target.Across);
                    replacement[ky] = TypedValue.Create((float)target.Depth);
                    updated[index] = TypedValue.CreateFromBoxed(replacement);
                }
                if (centre != null)
                {
                    if (Number(centre, "GraphPointX", out uint cx, out double x) &&
                        Number(centre, "GraphPointY", out uint cy, out double y))
                    {
                        var position = new Point(x, y);
                        if (midfielders == 1 && selected.Count == 1 &&
                            MidfieldRotation.TryGet(selected[0].Slot, __instance.PitchWidth, __instance.PitchLength,
                                depth, position, teammates[..count], true, out var shifted))
                        {
                            position = shifted;
                            Replace(cm, centre, cx, cy, shifted);
                        }
                        teammates[count++] = position;
                    }
                }
                foreach (var (i, slot, row) in selected)
                {
                    if (!Number(row, "GraphPointX", out uint kx, out double x) ||
                        !Number(row, "GraphPointY", out uint ky, out double y)) return;
                    bool change = PreviewTarget.TryGet(Fm27TrialRole.Key, slot, false, __instance.PitchWidth,
                        __instance.PitchLength, depth, new Point(x, y), pivot, out var target, teammates[..count]);
                    teammates[count++] = target;
                    if (Interlocked.Increment(ref samples) <= 36)
                        TracePlugin.Menu(FormattableString.Invariant($"preview slot={(uint)slot} depth={depth:F2} original={x:F2},{y:F2} target={target.Across:F2},{target.Depth:F2}"));
                    if (change) Replace(i, row, kx, ky, target);
                }
                if (updated == null) return;
                var projection = Copy(result);
                projection[listKey] = TypedValue.CreateFromBoxed(updated);
                __0 = TypedValue.CreateFromBoxed(projection);
            }
            catch (Exception error) { TracePlugin.Failed(error); }
        }
    }
}
