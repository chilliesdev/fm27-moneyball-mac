using AdvancedInvertedWingBack;
using Slot = PlayingDataFlags.PositionMask;
using static System.Runtime.InteropServices.Marshal;

namespace AiwbTrace;

internal sealed partial class NativeTeam
{
    private PositionTarget attackOriginal;
    private DefensiveTarget defendOriginal;
    private readonly int[] targetSamples = new int[16 * 40];

    // First off-ball middle-third observation per four seconds and flank.
    // A repeated simulation of the same interval must not exhaust the log.
    private readonly int[] progression = new int[8 * 2048];
    private readonly int[] underlaps = new int[8 * 4096];

    private bool FollowSample(int flank, MovementSample prior)
    {
        // The opening minutes can consume the entire per-action quota.
        // Keep one underlap per two-second bin for the rest of the match.
        if (prior.Action == Movement.Underlap && prior.Tick is >= 1080 and < 32768)
            return active && Interlocked.Exchange(ref underlaps[(flank % 8) * 4096 + prior.Tick / 8], 1) == 0;
        return TargetSample(flank, 16 + (int)prior.Action);
    }

    private void HookTargets()
    {
        Hook<PositionTarget>(0x483e358, Attack, out attackOriginal);
        // 0x48322fc is a shared intermediate calculation on both branches.
        // Only intercept the result returned to the formation dispatcher.
        Hook<DefensiveTarget>(0x484743c, Defend, out defendOriginal);
    }

    private MatchVector Attack(nint p, nint state, nint source, nint detail, nint point, nint start, nint context)
    {
        var stock = attackOriginal(p, state, source, detail, point, start, context);
        return Target(p, state, source, point, context, stock, true);
    }

    private MatchVector Defend(nint p, nint state, nint source, nint detail, nint point, nint start, int mode, nint context)
    {
        var stock = defendOriginal(p, state, source, detail, point, start, mode, context);
        return Target(p, state, source, point, context, stock, false);
    }

    private bool TargetSample(int flank, int action)
    {
        if (!active) return false;
        ref int counter = ref targetSamples[flank * 40 + action];
        int cap = action is 5 or 6 or 10 or 11 or 17 or 18 or 22 or 23 ? 32 : 5;
        return Volatile.Read(ref counter) < cap && Interlocked.Increment(ref counter) <= cap;
    }

    private MatchVector Target(nint p, nint state, nint source, nint point, nint context, MatchVector stock, bool attack)
    {
        if (!active || p == 0) return stock;
        try { return ResolveTarget(p, state, source, point, context, stock, attack); }
        catch (Exception error)
        {
            TracePlugin.Failed(error);
            return stock;
        }
    }

    private MatchVector ResolveTarget(nint p, nint state, nint source, nint point, nint context, MatchVector stock, bool attack)
    {
        var slot = (Slot)ReadInt32(p, CurrentSlot);
        if (attack && MidfieldRotation.CanRotate(slot) && point != 0 && state != 0 && source != 0 && context != 0)
            return RotateMidfield(p, state, source, context, stock);
        int flank = slot switch
        {
            Slot.DefenderRight => 0, Slot.DefenderLeft => 1,
            Slot.WingBackRight => 2, Slot.WingBackLeft => 3, _ => -1
        };
        ulong role = (ulong)ReadInt64(p, CurrentRole);
        int id = ReadInt32(p, MatchRole);
        if (flank < 0)
        {
            if ((role & Key) != 0 && TargetSample(0, 30))
                TracePlugin.Menu($"other slot={(uint)slot} id={id} role={role} attack={attack}");
            return stock;
        }
        var match = ReadIntPtr(p, 0x280);
        if (match == IntPtr.Zero) return stock;
        var tick = ReadInt32(match, 0x154ec);
        // Reserve separate samples for play beyond the opening preview.
        if (tick >= 120) flank += 8;
        if (!Fm27TrialRole.IsMatchRole(role) || id != Fm27TrialRole.MatchId)
        {
            ulong ip = (ulong)ReadInt64(p, 0x12f0);
            if (TargetSample(flank, ((role | ip) & Key) != 0 ? 1 : id is 0 or 1 ? 31 : 0))
                TracePlugin.Menu($"stock vector slot={(uint)slot} tick={tick} id={id} role={role} ip={ip} attack={attack}");
            return stock;
        }
        var team = ReadIntPtr(p, 0x288);
        if (team == IntPtr.Zero || state == 0 || source == 0 || context == 0) return stock;
        var pitch = ReadIntPtr(match, 0x153f8);
        var forward = ReadIntPtr(match, 0x15428);
        if (TargetSample(flank, 27))
            TracePlugin.Menu($"request slot={(uint)slot} tick={tick} id={id} role={role} state={ReadByte(match, 0x1556a)} count={ReadByte(team, 0x746)} mode={ReadInt32(team, 0x730)} attack={attack} point={point != 0}");
        if (pitch == IntPtr.Zero || forward == IntPtr.Zero || ReadByte(match, 0x1556a) == 4) return stock;
        int direction = team == forward ? 1 : -1;
        if (direction < 0) flank += 4;
        float w = Number(pitch, 0x278), h = Number(pitch, 0x27c);
        float x = Number(p, 0x140) * direction, y = Number(p, 0x144) * direction;
        float bx = Number(source, 0x170) * direction, by = Number(source, 0x174) * direction;
        if (TargetSample(flank, attack ? 2 : 3))
            TracePlugin.Menu(FormattableString.Invariant($"vector slot={(uint)slot} attack={attack} tick={ReadInt32(match, 0x154ec)} dir={direction} mode={ReadInt32(team, 0x730)} halfPitch={w:F1},{h:F1} player={x:F2},{y:F2} ball={bx:F2},{by:F2} stock={stock.Across*direction:F2},{stock.Depth*direction:F2}"));
        if (attack && (point == 0 || ReadInt32(team, 0x730) != 0)) return stock;
        if (!attack && ReadInt32(team, 0x730) != 1) return stock;
        var ball = new Point(bx, by);
        var player = new Point(x, y);
        var holder = ReadIntPtr(context, 0x158);
        bool roam = ReadTrialFlags(p + CurrentSlot, out var choices) && (choices & (1L << 24)) != 0;
        var input = new PlayInput(tick, slot, direction, w, h, attack, Slot.None, player, ball, stock,
            -1, holder == p, 0, null, default, null, false, false, roam);
        bool valid = MatchPlay.Valid(input);
        Span<Point> teammates = stackalloc Point[10];
        if (!valid || !MatchSpacing.ReadShape(p, team, holder, ref input, teammates, out int count))
        {
            if (TargetSample(flank, valid ? 28 : 29))
                TracePlugin.Menu($"skip slot={(uint)slot} tick={tick} valid={valid} count={ReadByte(team, 0x746)} index={ReadByte(p, 0x23dd)}");
            return stock;
        }

        // Some callers skip the inversion query. Check FM's normal timing
        // before requesting any advanced position. Use only this call's data.
        if (attack)
        {
            var pivot = (Slot)invertBody(p, state, source, point, context);
            // A cached zero means that no DM rotation was allocated. AIWB
            // occupies a different line. Ask the same native timing question
            // separately, without touching the team's rotation cache.
            var timing = pivot;
            bool blocked = (ReadByte(state, 0x50) & 4) != 0 || ReadIntPtr(p, 0x20b0) != IntPtr.Zero;
            if (timing == Slot.None && !blocked && by >= -h/3 &&
                ReadIntPtr(team, 0x630) == match && ReadIntPtr(p, 0x298) != IntPtr.Zero)
                timing = (Slot)Timing(p, team, match, point, context, (uint)slot, image + 0x4802b24);
            input = input with { Native = timing, Blocked = blocked };
            if (tick > 1200 && TargetSample(flank, 32 + (by >= h/3 ? 2 : by >= -h/3 ? 1 : 0) + (pivot == Slot.None ? 0 : 3)))
                TracePlugin.Menu(FormattableString.Invariant($"phase slot={(uint)slot} tick={tick} dir={direction} native={(uint)pivot} timing={(uint)timing} ball={by:F1} point={Number(point,4)*direction:F1} carrier={input.Carrier} blocked={blocked}"));

        }
        int identity = HashCode.Combine(match, team, p, slot);
        var result = decisions.Apply(identity, input, out var movement, out var sample, teammates[..count]);
        if (active && attack && !input.OnBall && tick is >= 1080 and < 32768 &&
            by >= -h / 3 && by < h / 3 &&
            Interlocked.Exchange(ref progression[(flank % 8) * 2048 + tick / 16], 1) == 0)
        {
            // Record measured and requested positions separately, including
            // holds and blocked calls. No player IDs or native addresses.
            TracePlugin.Menu(FormattableString.Invariant($"progress slot={(uint)slot} dir={direction} tick={tick} movement={movement} blocked={input.Blocked} ball={by:F2} halfWidth={w:F2} actual={x:F2},{y:F2} requested={result.Across*direction:F2},{result.Depth*direction:F2} pivot={(input.HasPivot ? input.Pivot : (double?)null):F2}"));
        }
        if (TargetSample(flank, 4 + (int)movement))
        {
            bool changed = result.Coordinates != stock.Coordinates;
            TracePlugin.Menu(FormattableString.Invariant($"aim slot={(uint)slot} tick={tick} dir={direction} native={(uint)input.Native} movement={movement} changed={changed} onBall={input.OnBall} ball={bx:F2},{by:F2} player={x:F2},{y:F2} stock={stock.Across*direction:F2},{stock.Depth*direction:F2} result={result.Across*direction:F2},{result.Depth*direction:F2} pivot={(input.HasPivot ? input.Pivot : (double?)null):F2}"));
        }
        if (sample is { } prior && FollowSample(flank, prior))
            TracePlugin.Menu(FormattableString.Invariant($"follow slot={(uint)slot} dir={direction} ticks={prior.Tick},{tick} movement={prior.Action} start={prior.Start.Across:F2},{prior.Start.Depth:F2} requested={prior.Requested.Across:F2},{prior.Requested.Depth:F2} actual={x:F2},{y:F2} pivot={(input.HasPivot ? input.Pivot : (double?)null):F2} attack={attack}"));
        return result;
    }

    private MatchVector RotateMidfield(nint p, nint state, nint source, nint context, MatchVector stock)
    {
        var match = ReadIntPtr(p, 0x280);
        var team = ReadIntPtr(p, 0x288);
        if (match == IntPtr.Zero || team == IntPtr.Zero || ReadIntPtr(team, 0x630) != match || ReadByte(match, 0x1556a) == 4 ||
            (ReadByte(state, 0x50) & 4) != 0 || ReadIntPtr(p, 0x20b0) != IntPtr.Zero) return stock;
        var pitch = ReadIntPtr(match, 0x153f8);
        var forward = ReadIntPtr(match, 0x15428);
        if (pitch == IntPtr.Zero || forward == IntPtr.Zero) return stock;
        int dir = team == forward ? 1 : -1;
        var ball = new Point(Number(source, 0x170) * dir, Number(source, 0x174) * dir);
        var result = MidfieldRotation.Match(p, team, ReadIntPtr(context, 0x158), dir,
            Number(pitch, 0x278), Number(pitch, 0x27c), ball, stock);
        if (result.Coordinates != stock.Coordinates && TargetSample(dir > 0 ? 0 : 4, 39))
            TracePlugin.Menu(FormattableString.Invariant($"Midfield rotation slot={ReadInt32(p, CurrentSlot)} tick={ReadInt32(match, 0x154ec)} original={stock.Across*dir:F2} target={result.Across*dir:F2}"));
        return result;
    }

    private readonly MatchDecisions decisions = new();
}
