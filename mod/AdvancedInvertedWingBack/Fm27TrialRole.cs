using Slot = PlayingDataFlags.PositionMask;

namespace AdvancedInvertedWingBack;

// Local QA client only. FM does not reserve either identifier for a mod.
// Never decode an arbitrary save with this trial mapping.
public static class Fm27TrialRole
{
    public const ulong Key = 1UL << 58;
    public const int Index = 51;
    // The match player has a different index from the compact tactic.
    // 17 is absent from both native match converters on this exact build.
    public const int MatchId = 17;

    // Match assignment stores the complete IP word and reads duty separately.
    // Use the native role getter mask only for this full-width word.
    public const ulong DutyMask = 0x400000000UL | 0x6e00000UL;
    public static bool IsMatchRole(ulong word) => (word & ~DutyMask) == Key;

    public static bool KeepSelection(Slot slot, ulong word) =>
        Role.Available(slot, true) && IsMatchRole(word);

    // FM decides whether to move inside. Never advance a non-inverting player,
    // an opposite-side result, or a nonstandard pitch we cannot interpret.
    public static Slot Advance(Slot position, Slot native, float depth, float halfLength)
    {
        if (!Role.Available(position, true) || !float.IsFinite(depth) ||
            !float.IsFinite(halfLength) || halfLength is < 45 or > 60 ||
            depth < -halfLength / 3 || depth > halfLength) return native;
        var side = position is Slot.DefenderLeft or Slot.WingBackLeft
            ? Slot.LeftSidedPosition : Slot.RightSidedPosition;
        if (native != (side | Slot.DefensiveMidfielderCentre)) return native;
        return side | (depth >= halfLength / 3 ? Slot.AttackingMidfielderCentre : Slot.MidfielderCentre);
    }

    private const ushort RoleBits = (Index - 31) << 6;
    private const ushort PhaseBit = 1 << 13;
    private const ushort Field = 0x1fc0;

    // Bits 0..5 are a signed position index with bias 15. Bits 14..15
    // belong to the caller. Only the seven-bit IP field may change.
    private static bool Eligible(ushort word) => (word & PhaseBit) == 0 &&
        (word & 63) is 51 or 55 or 56 or 60;

    public static bool TryEncode(ulong requested, ushort position, out ushort word)
    {
        word = position;
        if (requested != Key || !Eligible(position)) return false;
        word = (ushort)((position & ~Field) | RoleBits);
        return true;
    }

    public static bool TryDecode(ushort word, out ulong role)
    {
        role = 0;
        if (!Eligible(word) || (word & Field) != RoleBits) return false;
        role = Key;
        return true;
    }

    public static bool AcceptsInstruction(Slot slot, ulong role, FM.UI.PlayerInstruction choice)
    {
        if (role != Key || !Role.Available(slot, true) ||
            !Role.Instructions.TryGetValue(choice, out var rule)) return false;
        return rule.State != InstructionState.Disabled &&
            rule.Group is not (FM.UI.PlayerInstructionGrouping.TriggerPress or FM.UI.PlayerInstructionGrouping.Tackling);
    }
}
