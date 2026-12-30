using AdvancedInvertedWingBack;
using Slot = PlayingDataFlags.PositionMask;
using static System.Runtime.InteropServices.Marshal;

namespace AiwbTrace;

internal static class TacticValidation
{
    // Change Formation rebuilds the IP rows and can reorder them. Carry
    // only a back position that occurs exactly once on each side of the edit.
    internal static Slot SelectedBacks(nint lineup)
    {
        Slot seen = Slot.None, backs = Slot.None, repeated = Slot.None;
        for (int i = 0; i < 11; i++)
        {
            var slot = (Slot)ReadInt32(lineup, i * 72);
            if (!Role.Available(slot, true)) continue;
            repeated |= seen & slot;
            seen |= slot;
            if (Selected(lineup, i)) backs |= slot;
        }
        return backs & ~repeated;
    }

    internal static nint DefaultBack(nint lineup, Slot slot)
    {
        if (!Role.Available(slot, true)) return 0;
        nint match = 0;
        for (int i = 0; i < 11; i++)
        {
            var row = lineup + i * 72;
            if ((Slot)ReadInt32(row) != slot) continue;
            ulong role = (ulong)ReadInt64(row, 64) & ~Fm27TrialRole.DutyMask;
            ulong fallback = slot is Slot.DefenderLeft or Slot.DefenderRight ? 4UL : 8UL;
            if (match != 0 || (role != 0 && role != fallback)) return 0;
            match = row;
        }
        return match;
    }

    internal static void RestorePacked(nint lineup, nint records)
    {
        for (int i = 0; i < 11; i++)
        {
            ushort word = (ushort)ReadInt16(records, i * 2);
            if (!Fm27TrialRole.TryDecode(word, out var role)) continue;
            var row = lineup + i * 72;
            // Index 51 leaves only FM's default duty. Never replace a real
            // selection, a different position or an out-of-possession row.
            if (ReadInt32(row) == (int)RoleMenu.PackedSlot(word) && ReadInt64(row, 64) == 0x200000)
                WriteInt64(row, 64, (long)role);
        }
    }

    internal static bool Selected(nint lineup, int index)
    {
        var row = lineup + index * 72;
        return Fm27TrialRole.KeepSelection((Slot)ReadInt32(row), (ulong)ReadInt64(row, 64));
    }

    internal static void Capture(nint lineup, Span<ulong> before)
    {
        for (int i = 0; i < before.Length; i++)
            before[i] = (ulong)ReadInt64(lineup, i * 72 + 64);
    }

    internal static void RestoreNeighbours(nint lineup, ReadOnlySpan<ulong> before)
    {
        for (int i = 0; i < before.Length; i++)
        {
            if (!Fm27TrialRole.IsMatchRole(before[i])) continue;
            var row = lineup + i * 72;
            var slot = (Slot)ReadInt32(row);
            if (!Role.Available(slot, true)) continue;
            ulong fallback = slot is Slot.DefenderLeft or Slot.DefenderRight ? 4UL : 8UL;
            if ((ulong)ReadInt64(row, 64) == (before[i] | fallback))
                WriteInt64(row, 64, (long)before[i]);
        }
    }
}
