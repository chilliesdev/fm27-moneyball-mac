using System.Runtime.InteropServices;
using AdvancedInvertedWingBack;
using Slot = PlayingDataFlags.PositionMask;
using static System.Runtime.InteropServices.Marshal;

namespace AiwbTrace;

// Only for the cloned career. Use the game's IP list, text allocator,
// instruction storage and tactic notification. No injected menu widgets.
internal sealed partial class NativeTeam
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate ulong Available(IntPtr position, int count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void ListRoles(ulong mask, nint names, nint keys, nint context, int abbreviated);
    private ListRoles listOriginal;
    private Decode positionOriginal;
    private int listLogs;
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int FormatRole(ulong mask, IntPtr output, IntPtr context, int abbreviated);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SetText(IntPtr output, [MarshalAs(UnmanagedType.LPUTF8Str)] string text, int length);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Edit(IntPtr tactic, IntPtr row, int pi, IntPtr alternatives, long count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SetInstruction(IntPtr row, int pi, IntPtr version, IntPtr context, ulong role);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void RemoveInstruction(IntPtr row, int pi, ulong role);
    [ThreadStatic] private static IntPtr editing;
    private Edit editOriginal;
    private SetInstruction setOriginal;
    private RemoveInstruction removeOriginal;
    private volatile bool active;
    private Available availableOriginal;
    private FormatRole formatOriginal;
    private SetText setText;
    private Compute changed;
    private int labels, options;

    public void EnableSelector()
    {
        setText = GetDelegateForFunctionPointer<SetText>(image + 0x4419b7c);
        changed = GetDelegateForFunctionPointer<Compute>(image + 0x2eaaa44);
        WriteInt32(team, 0x7b0, 0x1b020001);
        ObserveSelection();
        Hook<Encode>(0x4ac71e8, WriteRole, out encodeOriginal);
        Hook<Decode>(0x4ac77d8, ReadRole, out decodeOriginal);
        Hook<Validate>(0x4b220c8, ValidateChoice, out validateOriginal);
        Hook<Compute>(0x4991e84, CompileChoices, out computeOriginal);
        HookTactics();
        HookEditor();
        HookAttributes();
        HookMatch();
        HookTargets();
        Hook<FormatRole>(0x4b00984, Name, out formatOriginal);
        Hook<ListRoles>(0x4b024f4, ListBackRoles, out listOriginal);
        Hook<Decode>(0x4aae94c, PositionRoles, out positionOriginal);
        Hook<Available>(0x4ab88ec, Choices, out availableOriginal);
        HookProfile();
    }

    public void Activate() => active = true;

    private void HookEditor()
    {
        Hook<SetInstruction>(0x4b260d4, SetChoice, out setOriginal);
        Hook<RemoveInstruction>(0x4b27160, RemoveChoice, out removeOriginal);
        Hook<Edit>(0x2ead628, EditChoice, out editOriginal);
    }

    // FM fans a zero role argument out to a fixed table of stock roles.
    // Supply the explicit key only within the active AIWB edit.
    private void SetChoice(IntPtr row, int pi, IntPtr version, IntPtr context, ulong role) =>
        setOriginal(row, pi, version, context, row == editing && role == 0 && row != IntPtr.Zero ? Key : role);

    private void RemoveChoice(IntPtr row, int pi, ulong role) =>
        removeOriginal(row, pi, row == editing && role == 0 && row != IntPtr.Zero ? Key : role);

    private void CheckEditor(int[] slots)
    {
        var edit = GetDelegateForFunctionPointer<Edit>(image + 0x2ead628);
        var group = team + 0x1700;
        foreach (var slot in slots)
        {
            Prepare(slot, 4, 128, 0);
            long expected = (long)new Runner((Slot)slot, 105, 68).InPossessionInstructions;
            Select(Key, (ulong)expected);
            foreach (int pi in new[] { 24, 18, 7, 3 })
            {
                WriteInt32(group, pi);
                foreach (int value in new[] { pi, 0 })
                {
                    expected ^= 1L << pi;
                    Require(edit(team, team + Position, value, group, 1) == 1 &&
                        ReadInt64(team, Options + 32) == expected && ReadInt64(team, Options + 8) == 128,
                        $"Unexpected player instruction edit {slot}/{pi}/{value}");
                }
            }
        }
    }

    private int EditChoice(IntPtr tactic, IntPtr row, int pi, IntPtr alternatives, long count)
    {
        if ((!active && row != team + Position) || !ReadTrialFlags(row, out long before))
            return editOriginal(tactic, row, pi, alternatives, count);
        if (count < 0 || count > 43 || (count > 0 && alternatives == IntPtr.Zero)) return 0;
        if (pi is 8 or 15 or 16 or 22 or 23 or 25 or 26 or 27) return 0;
        for (int i = 0; i < count; i++)
            if (ReadInt32(alternatives, i * 4) is 16 or 22 or 27) return 0;
        var previous = editing;
        editing = row;
        int result;
        try { result = editOriginal(tactic, row, pi, alternatives, count); }
        finally { editing = previous; }
        if (active && ReadTrialFlags(row, out long after))
            TracePlugin.Menu($"instruction slot={ReadInt32(row)} id={pi} result={result} before={before} after={after}");
        return result;
    }

    private ulong Choices(IntPtr position, int count)
    {
        var stock = availableOriginal(position, count);
        if (!active) return stock;
        var slot = (Slot)ReadInt32(position);
        if (!Role.Available(slot, true)) return stock;
        if (Interlocked.Increment(ref options) <= 6)
            TracePlugin.Menu($"options slot={(uint)slot} original={stock} added={Key}");
        return stock | Key;
    }

    // The position queries at 0x382880 and 0x3a424c enumerate all 64
    // bits directly, independently of the shorter training name list.
    private ulong PositionRoles(IntPtr position)
    {
        ulong stock = positionOriginal(position);
        return active && Role.Available((Slot)ReadInt32(position), true) &&
            stock is RoleMenu.FullBack or RoleMenu.WingBack ? stock | Key : stock;
    }

    private void ListBackRoles(ulong mask, nint names, nint keys, nint context, int abbreviated)
    {
        listOriginal(mask, names, keys, context, abbreviated);
        if (!active) return;
        try
        {
            if (!RoleMenu.CanAppend(mask & ~Key, names, keys, out var name, out var key)) return;
            WriteIntPtr(name, IntPtr.Zero);
            if (Name(Key, name, context, abbreviated) != 1 || ReadIntPtr(name) == IntPtr.Zero) return;
            WriteInt64(key, (long)Key);
            WriteIntPtr(names, 8, name + 8);
            WriteIntPtr(keys, 8, key + 8);
            if (Interlocked.Increment(ref listLogs) <= 16)
                TracePlugin.Menu($"list mask={mask:X} count={(key + 8 - ReadIntPtr(keys))/8} short={abbreviated & 1}");
        }
        catch (Exception error) { TracePlugin.Failed(error); }
    }

    private int Name(ulong mask, IntPtr output, IntPtr context, int abbreviated)
    {
        if (!active || mask != Key || output == IntPtr.Zero)
            return formatOriginal(mask, output, context, abbreviated);
        string name = (abbreviated & 1) == 0 ? Role.Name : Role.Code;
        setText(output, name, -1);
        if (Interlocked.Increment(ref labels) <= 6) TracePlugin.Menu($"native label {name}");
        return 1;
    }

    private int SelectTrial(IntPtr tactic, IntPtr player)
    {
        var row = lookupOriginal(tactic, player);
        if (row == IntPtr.Zero) return 0;
        var slot = (Slot)ReadInt32(row);
        var old = selected(row);
        if (!Role.Available(slot, true) || old == 0 || (old & AvailableRoles) != old ||
            (old & (old - 1)) != 0) return 0;
        if (!AssignTrial(row, slot, team + 0x7b0, out var desired)) return 0;
        changed(tactic);
        TracePlugin.Menu($"native selection slot={(uint)slot} previous={old} requested={Key} flags={desired}");
        return 1;
    }

    private bool AssignTrial(nint row, Slot slot, nint version, out ulong desired)
    {
        desired = 0;
        var before = ReadInt64(row, 64);
        var flags = instructions(row + 8, Key);
        if (flags == IntPtr.Zero) return false;
        long prior = ReadInt64(flags);
        var locked = new Runner(slot, 105, 68).InPossessionInstructions;
        ulong allowed = locked;
        foreach (var pi in Role.Instructions.Keys)
            if (Fm27TrialRole.AcceptsInstruction(slot, Key, pi)) allowed |= 1UL << (int)pi;
        desired = ((ulong)prior & allowed) | locked;
        clear(row, AvailableRoles | Key);
        add(row, Key);
        setDuty(row, 1);
        WriteInt64(flags, (long)desired);
        checkRow(row, version);
        if (selected(row) != Key || (ulong)ReadInt64(flags) != desired)
        {
            WriteInt64(row, 64, before);
            WriteInt64(flags, prior);
            TracePlugin.Menu("AIWB validation failed");
            return false;
        }
        return true;
    }
}
