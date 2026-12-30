using System.Numerics;
using static System.Runtime.InteropServices.Marshal;

namespace AiwbTrace;

internal static class RoleMenu
{
    internal const ulong FullBack = 0x9010000000000c, WingBack = 0x80104000000008;

    // FM excludes bit 58 from the profile iteration. Bit 57 never occurs
    // in a stock back list. Consume it before any packing or scoring.
    internal const ulong IterationBit = 1UL << 57;

    internal static ulong Choices(ulong index, ulong stock, int caller)
    {
        if (!(index is 2 or 3 && stock == FullBack || index is 5 or 6 && stock == WingBack))
            return stock;
        return caller switch
        {
            0x15508e8 => stock | IterationBit,
            0x268db4 or 0x659914 => stock | AdvancedInvertedWingBack.Fm27TrialRole.Key,
            _ => stock
        };
    }

    internal static bool ProfileEntry(uint slot, ulong role, int caller) =>
        caller == 0x15509e4 && slot is 4 or 8 or 32 or 64 && role == IterationBit;

    internal static bool IncludeInSearch(int filter, ulong role) =>
        filter == 0x70526f49 && role == 1UL << 55;

    internal static uint PackedSlot(ushort word) =>
        (word & 63) switch { 51 => 4, 55 => 8, 56 => 32, 60 => 64, _ => 0 };

    // FM compares only the first max(requested ranks, tied ranks) rows.
    // The caller handles inversion of the "Is Not" comparison.
    internal static bool InResults(nint rows, uint position, ulong requested, ulong tied)
    {
        if (rows == 0 || position is not (0 or 4 or 8 or 32 or 64)) return false;
        nint start = ReadIntPtr(rows);
        long size = ReadIntPtr(rows, 8) - start;
        if (start == 0 || size <= 0 || size > 1024 * 8 || size % 8 != 0) return false;
        int count = (int)Math.Min((ulong)size / 8, Math.Max(requested, tied));
        for (int i = 0; i < count; i++)
        {
            nint row = ReadIntPtr(start, i * 8);
            if (row == 0) continue;
            ushort packed = (ushort)ReadInt16(row, 16);
            if (!AdvancedInvertedWingBack.Fm27TrialRole.TryDecode(packed, out _)) continue;
            uint slot = PackedSlot(packed);
            if (position == 0 || slot == position) return true;
        }
        return false;
    }

    // Both vectors belong to FM. Use only the spare element reserved by FM.
    internal static bool CanAppend(ulong mask, nint names, nint keys, out nint name, out nint key)
    {
        name = key = 0;
        if (mask is not (FullBack or WingBack) || names == 0 || keys == 0) return false;
        int bytes = BitOperations.PopCount(mask) * 8;
        static bool Room(nint vector, int used, out nint end)
        {
            nint start = ReadIntPtr(vector);
            end = ReadIntPtr(vector, 8);
            return start != 0 && end == start + used && ReadIntPtr(vector, 16) >= end + 8;
        }
        if (!Room(names, bytes, out name) || !Room(keys, bytes, out key) ||
            Math.Abs((long)name - (long)key) <= bytes) return false;
        for (int i = -bytes; i < 0; i += 8)
        {
            ulong role = (ulong)ReadInt64(key, i);
            if (!BitOperations.IsPow2(role) || (mask & role) == 0 || ReadIntPtr(name, i) == IntPtr.Zero) return false;
            mask ^= role;
        }
        return mask == 0;
    }
}
