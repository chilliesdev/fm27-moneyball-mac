using System.Runtime.InteropServices;
using System.Security.Cryptography;
using AdvancedInvertedWingBack;
using Slot = PlayingDataFlags.PositionMask;
using static System.Runtime.InteropServices.Marshal;

namespace AiwbTrace;

internal sealed partial class NativeTeam
{
    private const int CurrentSlot = 0x1268, CurrentRole = 0x12a8, MatchRole = 0x22c8;
    private const int AssignEntry = 0x4662260, InvertEntry = 0x48029d8, InvertBody = 0x48029ec;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr Assign(IntPtr player, IntPtr ip, IntPtr oop);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ResolveId(ulong key);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint Invert(IntPtr player, IntPtr state, IntPtr source, IntPtr point, IntPtr context);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint Route(IntPtr player, IntPtr state, IntPtr source, IntPtr point, IntPtr context, IntPtr caller);
    private const string Bridge = "/private/tmp/mb-prep-9e6f/auto44/staging/libAiwbScore.dylib";
    [DllImport(Bridge, EntryPoint = "aiwb_set_route", CallingConvention = CallingConvention.Cdecl)]
    private static extern void SetRoute(IntPtr route);
    [DllImport(Bridge, EntryPoint = "aiwb_timing", CallingConvention = CallingConvention.Cdecl)]
    private static extern uint Timing(nint player, nint side, nint match, nint point, nint context, uint slot, nint entry);
    private Route route;
    private IntPtr bridge;
    private Assign assignOriginal;
    private Invert invertOriginal, invertBody;
    private IntPtr trialPlayer;
    private int assignments;
    private readonly int[] movementSamples = new int[4 * 6];

    // Bound each path separately so early probes cannot exhaust the budget
    // before the ball reaches the final third. Never log a player identifier.
    private bool Sample(Slot slot, int path)
    {
        int index = slot switch
        {
            Slot.DefenderRight => 0, Slot.DefenderLeft => 1,
            Slot.WingBackRight => 2, Slot.WingBackLeft => 3, _ => -1
        };
        if (!active || index < 0) return false;
        ref int count = ref movementSamples[index * 6 + path];
        return Volatile.Read(ref count) < 4 && Interlocked.Increment(ref count) <= 4;
    }

    private void HookMatch()
    {
        var resolve = GetDelegateForFunctionPointer<ResolveId>(image + 0x485d1a8);
        var defend = GetDelegateForFunctionPointer<ResolveId>(image + 0x485d698);
        for (int i = 0; i < 64; i++)
            Require(resolve(1UL << i) != Fm27TrialRole.MatchId &&
                    defend(1UL << i) != Fm27TrialRole.MatchId, "Match ID collision");
        Require(resolve(Key) == 0 && resolve(1UL << 44) == 44 && resolve(1UL << 55) == 51,
            "Native match role IDs changed");
        Hook<Assign>(AssignEntry, AssignPlayer, out assignOriginal);
        var dispatch = NativeLibrary.GetExport(bridge, "aiwb_invert");
        var target = GetDelegateForFunctionPointer<Invert>(dispatch);
        Require(GetFunctionPointerForDelegate(target) == dispatch, "Invalid native route");
        route = InvertPlayer;
        SetRoute(GetFunctionPointerForDelegate(route));
        Hook<Invert>(InvertEntry, target, out invertOriginal);
        // Only the stock ID comparisons precede this independent prologue.
        // Verify the detour did not extend into the shared calculation.
        var head = new byte[32];
        Copy(image + InvertBody, head, 0, head.Length);
        Require(Convert.ToHexString(SHA256.HashData(head)).StartsWith("0FA4B62AF3530075", StringComparison.Ordinal),
            "Unexpected inversion detour length");
        invertBody = GetDelegateForFunctionPointer<Invert>(image + InvertBody);
    }

    private IntPtr AssignPlayer(IntPtr player, IntPtr ip, IntPtr oop)
    {
        var result = assignOriginal(player, ip, oop);
        if ((!active && player != trialPlayer) || player == IntPtr.Zero ||
            !Fm27TrialRole.IsMatchRole((ulong)ReadInt64(player, CurrentRole)) || ReadInt32(player, MatchRole) != 0 ||
            !Role.Available((Slot)ReadInt32(player, CurrentSlot), true)) return result;
        WriteInt32(player, MatchRole, Fm27TrialRole.MatchId);
        if (active && Interlocked.Increment(ref assignments) <= 64)
            TracePlugin.Menu($"match assignment slot={ReadInt32(player, CurrentSlot)} id={Fm27TrialRole.MatchId}");
        return result;
    }

    private static float Number(IntPtr data, int offset) => BitConverter.Int32BitsToSingle(ReadInt32(data, offset));

    private uint InvertPlayer(IntPtr player, IntPtr state, IntPtr source, IntPtr point, IntPtr context, IntPtr caller)
    {
        if ((!active && player != trialPlayer) || ReadInt32(player, MatchRole) != Fm27TrialRole.MatchId ||
            !Fm27TrialRole.IsMatchRole((ulong)ReadInt64(player, CurrentRole)))
            return invertOriginal(player, state, source, point, context);
        var slot = (Slot)ReadInt32(player, CurrentSlot);
        if (!Role.Available(slot, true) || state == IntPtr.Zero || point == IntPtr.Zero || context == IntPtr.Zero)
            return 0;
        var native = (Slot)invertBody(player, state, source, point, context);
        if (caller == image + 0x483fb8c && Sample(slot, native == Slot.None ? 0 : 1))
            TracePlugin.Menu($"match probe slot={(uint)slot} native={(uint)native}");
        // The first call in the attacking routine checks the DM bit.
        // Cache updates and teammate counts need that bit too. Only the
        // second call consumes a tactical position for the player.
        if (native == Slot.None || caller != image + 0x4840970) return (uint)native;
        var match = ReadIntPtr(player, 0x280);
        var side = ReadIntPtr(player, 0x288);
        if (match == IntPtr.Zero || side == IntPtr.Zero) return (uint)native;
        var pitch = ReadIntPtr(match, 0x153f8);
        var forward = ReadIntPtr(match, 0x15428);
        if (pitch == IntPtr.Zero || forward == IntPtr.Zero || ReadByte(match, 0x1556a) == 4) return (uint)native;
        int direction = side == forward ? 1 : -1;
        float depth = Number(point, 4) * direction;
        float halfLength = Number(pitch, 0x27c);
        var open = Fm27TrialRole.Advance(slot, native, depth, halfLength);
        var target = MatchSpacing.Resolve(player, side, slot, native, open, direction, Number(pitch, 0x278), halfLength);
        int path = ((open & Slot.AttackingMidfielderCentre) != 0 ? 4 : 2) + (open == target ? 0 : 1);
        if (Sample(slot, path))
            TracePlugin.Menu(FormattableString.Invariant($"match inversion slot={(uint)slot} native={(uint)native} open={(uint)open} target={(uint)target} depth={depth:F2} halfLength={halfLength:F2} playerX={Number(player, 0x140):F2} playerDepth={Number(player, 0x144) * direction:F2}"));
        return (uint)target;
    }

    // No live player or match pointers. Empty instruction vectors avoid
    // allocation. Exercise the same assignment and inversion entries as FM.
    private void CheckMatch(Action<string> log)
    {
        var assign = GetDelegateForFunctionPointer<Assign>(image + AssignEntry);
        var invert = GetDelegateForFunctionPointer<Invert>(image + InvertEntry);
        var empty = new byte[0x40000];
        var p = AllocHGlobal(empty.Length);
        try
        {
            var club = p + 0x4000;
            var side = p + 0x8000;
            var match = p + 0x12000;
            var pitch = p + 0x2b000;
            var state = p + 0x30000;
            var point = p + 0x32000;
            var context = p + 0x34000;
            trialPlayer = p;
            HookMatch();
            foreach (var slot in new[] { 4, 8, 32, 64 })
            foreach (int direction in new[] { 1, -1 })
            foreach (var bit in new[] { 2, 44, 55, 58 })
            {
                Copy(empty, 0, p, empty.Length);
                bool left = slot is 8 or 64;
                WriteIntPtr(p, 0x280, match);
                WriteIntPtr(p, 0x288, side);
                WriteIntPtr(p, 0x298, club);
                WriteInt32(p, 0x12b0, slot);
                WriteInt64(p, 0x12f0, 1L << bit);
                WriteInt32(p, 0x1388, left ? 8 : 4);
                WriteInt64(p, 0x13c8, 512);
                WriteIntPtr(side, 0x630, match);
                WriteIntPtr(side, 0x648, club);
                WriteIntPtr(match, 0x153f8, pitch);
                WriteIntPtr(match, 0x15428, direction > 0 ? side : side + 0x1000);
                WriteInt32(match, 0x154ec, 100);
                WriteInt32(pitch, 0x278, BitConverter.SingleToInt32Bits(34));
                WriteInt32(pitch, 0x27c, BitConverter.SingleToInt32Bits(52.5f));
                WriteInt32(side, 0x6b8, BitConverter.SingleToInt32Bits(-34 * direction));
                assign(p, p + 0x12b0, p + 0x1388);
                int id = bit switch { 58 => Fm27TrialRole.MatchId, 55 => 51, _ => bit };
                Require(ReadInt32(p, MatchRole) == id && ReadInt64(p, CurrentRole) == 1L << bit &&
                    ReadInt32(p, 0x22d0) == 61 && ReadInt64(p, 0x1380) == 512, "Match assignment failed");
                foreach (float depth in new[] { -35f, -19.5f, -19f, 0f, 17.5f, 35f })
                {
                    WriteInt32(point, 4, BitConverter.SingleToInt32Bits(depth * direction));
                    uint probe = invert(p, state, point - 0x170, point, context);
                    uint pivot = bit == 2 || depth <= -19.5f ? 0 : (left ? 1u << 20 : 1u << 21) | 128u;
                    Require(probe == pivot, "Inversion test lost the DM bit");
                    if (bit == 58)
                        Require(Timing(p, side, match, point, context, (uint)slot, image + 0x4802b24) == pivot,
                            "IWB phase test disagreed with the full calculation");
                    uint target = InvertPlayer(p, state, point - 0x170, point, context, image + 0x4840970);
                    uint expected = bit == 2 || depth <= -19.5f ? 0 :
                        (left ? 1u << 20 : 1u << 21) | (bit != 58 || depth < -17.5f ? 128u : depth < 17.5f ? 1024u : 8192u);
                    Require(target == expected, $"Inversion failed at {slot}/{bit}/{direction}/{depth}");
                }
                WriteInt32(side, 0x730, 1);
                Require(invert(p, state, point - 0x170, point, context) == 0, "Defensive inversion");
                // Give the target reader an active XI containing this back
                // and a second player. Keep the assignment test above intact.
                var teammate = p + 0x38000;
                WriteIntPtr(teammate, 0x288, side);
                WriteIntPtr(side, 0x140, p);
                WriteIntPtr(side, 0x148, teammate);
                WriteByte(side, 0x746, 2);
                WriteInt32(side, 0x730, 0);
                int sign = (left ? -1 : 1) * direction;
                var stock = new MatchVector { Tail = 1234567 }.With(24 * sign, -5 * direction);
                // Use separate ticks to test a fresh possession in each case.
                WriteInt32(match, 0x154ec, 1000 + slot * 100 + bit);
                var aimed = ResolveTarget(p, state, point - 0x170, point, context, stock, true);
                var expectedAim = bit == 58 ? stock.With(13.6f * sign, 34.5f * direction) : stock;
                Require(aimed.Coordinates == expectedAim.Coordinates && aimed.Tail == stock.Tail,
                    $"Attacking target changed incorrectly at {slot}/{bit}/{direction}");
                WriteInt32(side, 0x730, 1);
                var defensive = ResolveTarget(p, state, point - 0x170, point, context, stock, false);
                Require(defensive.Coordinates == stock.Coordinates && defensive.Tail == stock.Tail,
                    $"Defensive recovery changed at {slot}/{bit}/{direction}");
            }
            log("Native targets: 48 stock controls, 8 AIWB pocket targets and 8 unchanged recovery targets.");
            log("Native match: 32 detached assignments, 192 inversion probes and 224 position checks in both directions.");
        }
        finally
        {
            trialPlayer = IntPtr.Zero;
            FreeHGlobal(p);
        }
    }
}
