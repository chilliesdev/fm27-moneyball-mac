using System.Runtime.InteropServices;
using AdvancedInvertedWingBack;
using AiwbTrace;
using static System.Runtime.InteropServices.Marshal;

// Exercise the installed detour library on our own stand-ins in a separate
// process. No game image, process, save or user settings are involved.
internal static class BridgeTest
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Attach(nint entry, nint target, out nint original);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Detach(nint entry);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Install(nint callback);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Concept(nint role);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ConceptRoute(nint role, nint caller);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void InstallMenus(nint menu, nint row);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate ulong Menu(ulong index);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate ulong MenuRoute(ulong index, nint caller);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint Row(nint row, nint context, nint player, uint slot, ulong role, nint staff, nint other, uint mode);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint RowRoute(nint row, nint context, nint player, uint slot, ulong role, nint staff,
        nint other, uint mode, nint caller);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Attribute(int id, ulong role, nint flag);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int AttributeRoute(int id, ulong role, nint flag, nint caller);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint Invert(nint player, nint state, nint source, nint point, nint context);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint Route(nint player, nint state, nint source, nint point, nint context, nint caller);

    public static void Run(string interop, string library)
    {
        var dobby = NativeLibrary.Load(Path.GetFullPath(Path.Combine(interop, "../core/libdobby.dylib")));
        var test = NativeLibrary.Load(library);
        T Symbol<T>(nint handle, string name) where T : Delegate =>
            GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(handle, name));
        var attach = Symbol<Attach>(dobby, "DobbyHook");
        var detach = Symbol<Detach>(dobby, "DobbyDestroy");
        var setAttribute = Symbol<Install>(test, "aiwb_set_attributes");
        var setRoute = Symbol<Install>(test, "aiwb_set_route");
        var query = Symbol<Attribute>(test, "sample_attribute");
        var invert = Symbol<Invert>(test, "sample_invert");
        var target = Symbol<PositionTarget>(test, "sample_target");
        var entry = GetFunctionPointerForDelegate(target);
        PositionTarget? previous = null;
        PositionTarget aim = (p, s, a, b, c, d, e) =>
        {
            var vector = previous!(p, s, a, b, c, d, e);
            return ReadInt32(p) == Fm27TrialRole.MatchId ? vector.With(-13.6f, 34.5f) : vector;
        };
        var attr = GetFunctionPointerForDelegate(query);
        var movement = GetFunctionPointerForDelegate(invert);
        var defence = Symbol<DefensiveTarget>(test, "sample_defence");
        var defendEntry = GetFunctionPointerForDelegate(defence);
        DefensiveTarget? previousDefence = null;
        DefensiveTarget defend = (p, s, a, b, c, d, mode, context) =>
        {
            var vector = previousDefence!(p, s, a, b, c, d, mode, context);
            return ReadInt32(p) == Fm27TrialRole.MatchId ? vector.With(12, 8) : vector;
        };
        var player = AllocHGlobal(16);
        var state = player + 4;
        var flag = player + 8;
        WriteInt32(state, 128);
        Attribute? original = null;
        Invert? originalInvert = null;
        AttributeRoute training = (id, role, f, caller) => caller == 0 ? -1 :
            role == Fm27TrialRole.Key ? (id == 61 ? 1 : 0) : original!(id, role, f);
        Route route = (p, s, a, b, c, caller) => caller == 0 || a != 1 || b != 2 || c != 3 ? uint.MaxValue :
            ReadInt32(p) == Fm27TrialRole.MatchId ? 8192 : originalInvert!(p, s, a, b, c);
        static void Require(bool valid, string message)
        {
            if (!valid) throw new InvalidOperationException(message);
        }
        var setMenus = Symbol<InstallMenus>(test, "aiwb_set_menus");
        var menu = Symbol<Menu>(test, "aiwb_menu");
        var row = Symbol<Row>(test, "aiwb_profile");
        MenuRoute choices = (index, caller) => caller != 0 && index == 6 ? RoleMenu.IterationBit : 0;
        RowRoute build = (r, context, p, slot, role, staff, other, mode, caller) =>
            r == 1 && context == 2 && p == player && slot == 64 && role == RoleMenu.IterationBit &&
            staff == state && other == 0 && mode == 3 && caller != 0 ? r : 0;
        setMenus(GetFunctionPointerForDelegate(choices), GetFunctionPointerForDelegate(build));
        Require(row(1, 2, player, 64, menu(6), state, 0, 3) == 1, "Profile route and stack argument");
        Require(row(1, 2, player, 64, menu(3), state, 0, 3) == 0, "Profile control");
        setMenus(0, 0);
        GC.KeepAlive(choices);
        GC.KeepAlive(build);
        var setConcept = Symbol<Install>(test, "aiwb_set_concept");
        var title = Symbol<Concept>(test, "aiwb_concept");
        ConceptRoute titleLookup = (role, caller) => caller == 0 ? 0 :
            (ulong)ReadInt64(role) == Fm27TrialRole.Key ? int.MinValue : 0x70b;
        setConcept(GetFunctionPointerForDelegate(titleLookup));
        WriteInt64(flag, (long)Fm27TrialRole.Key);
        Require(title(flag) == int.MinValue, "Concept miss and return address");
        WriteInt64(flag, 8);
        Require(title(flag) == 0x70b, "Stock wing-back concept");
        setConcept(0);
        GC.KeepAlive(titleLookup);
        for (int cycle = 0; cycle < 2; cycle++)
        {
            setAttribute(GetFunctionPointerForDelegate(training));
            setRoute(GetFunctionPointerForDelegate(route));
            var destination = Symbol<Attribute>(test, "aiwb_attribute");
            var advance = Symbol<Invert>(test, "aiwb_invert");
            Require(attach(attr, GetFunctionPointerForDelegate(destination), out var prev) == 0, "Attribute hook");
            original = GetDelegateForFunctionPointer<Attribute>(prev);
            Require(attach(movement, GetFunctionPointerForDelegate(advance), out var prevMove) == 0, "Movement hook");
            originalInvert = GetDelegateForFunctionPointer<Invert>(prevMove);
            Require(attach(entry, GetFunctionPointerForDelegate(aim), out var prevTarget) == 0, "Target hook");
            previous = GetDelegateForFunctionPointer<PositionTarget>(prevTarget);
            Require(attach(defendEntry, GetFunctionPointerForDelegate(defend), out var prevDefence) == 0, "Defence hook");
            previousDefence = GetDelegateForFunctionPointer<DefensiveTarget>(prevDefence);
            GC.Collect();
            for (int i = 0; i < 10000; i++)
            {
                WriteByte(flag, 0);
                Require(query(61, Fm27TrialRole.Key, flag) == 1 && ReadByte(flag) == 0, "Training dispatch");
                Require(query(22, 1UL << 44, flag) == 1 && ReadByte(flag) == 1, "Original attribute dispatch");
                WriteInt32(player, Fm27TrialRole.MatchId);
                Require(invert(player, state, 1, 2, 3) == 8192, "Inversion dispatch");
                var press = defence(player, state, 1, 2, 3, 4, 5, 6);
                Require(press.Across == 12 && press.Depth == 8 && press.Tail == 654321, "Press ABI");
                var changed = target(player, state, 1, 2, 3, 4, 5);
                Require(changed.Across == -13.6f && changed.Depth == 34.5f && changed.Tail == 54321, "AIWB target ABI");
                WriteInt32(player, 44);
                var recovery = defence(player, state, 1, 2, 3, 4, 5, 6);
                Require(recovery.Coordinates == (128UL << 32 | 44) && recovery.Tail == 654321, "Recovery ABI");
                var retained = target(player, state, 1, 2, 3, 4, 5);
                Require(retained.Coordinates == (128UL << 32 | 44) && retained.Tail == 54321, "Stock target ABI");
                Require(invert(player, state, 1, 2, 3) == 128, "Original movement dispatch");
            }
            Require(detach(defendEntry) == 0 && detach(entry) == 0 && detach(movement) == 0 && detach(attr) == 0, "Detach");
            setAttribute(0);
            setRoute(0);
            WriteInt32(player, Fm27TrialRole.MatchId);
            Require(defence(player, state, 1, 2, 3, 4, 5, 6).Coordinates == (128UL << 32 | 17), "Defence restoration");
            Require(target(player, state, 1, 2, 3, 4, 5).Coordinates == (128UL << 32 | 17), "Target restoration");
            Require(invert(player, state, 1, 2, 3) == 0 && query(61, Fm27TrialRole.Key, flag) == 0, "Restoration");
        }
        GC.KeepAlive(training);
        GC.KeepAlive(aim);
        GC.KeepAlive(defend);
        GC.KeepAlive(route);
        FreeHGlobal(player);
        NativeLibrary.Free(test);
        NativeLibrary.Free(dobby);
        Console.WriteLine("PASS 160,000 calls through native test functions, Dobby and C# across two attach/detach cycles");
    }
}
