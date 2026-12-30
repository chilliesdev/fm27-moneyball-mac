using System.Runtime.InteropServices;
using AdvancedInvertedWingBack;
using static System.Runtime.InteropServices.Marshal;

namespace AiwbTrace;

internal sealed partial class NativeTeam
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate ulong MenuMask(ulong index);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate ulong MenuRoute(ulong index, nint caller);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint ProfileRow(nint row, nint context, nint player, uint slot, ulong role,
        nint staff, nint other, uint mode);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint ProfileRoute(nint row, nint context, nint player, uint slot, ulong role,
        nint staff, nint other, uint mode, nint caller);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ProfileProperty(nint row, uint id, nint output);
    [StructLayout(LayoutKind.Sequential)]
    private struct SearchItem
    {
        internal nint Type;
        internal ulong Key;
    }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint AddSearchItem(nint builder, ref SearchItem item);
    private AddSearchItem addSearchOriginal;
    private int databaseLogs;
    [DllImport(Bridge, EntryPoint = "aiwb_set_menus", CallingConvention = CallingConvention.Cdecl)]
    private static extern void SetMenus(nint menu, nint row);

    private MenuMask menuOriginal;
    private MenuRoute menuRoute;
    private ProfileRow profileOriginal;
    private ProfileRoute profileRoute;
    private ProfileProperty propertyOriginal;
    private int profileLogs, propertyLogs, searchLogs;
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Concept(nint role);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ConceptRoute(nint role, nint caller);
    [DllImport(Bridge, EntryPoint = "aiwb_set_concept", CallingConvention = CallingConvention.Cdecl)]
    private static extern void SetConcept(nint callback);
    private Concept conceptOriginal;
    private ConceptRoute conceptRoute;
    private int titleLogs;
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int CachedSearch(nint filter, nint result, nint player, int refresh, ulong limit);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int RankedSearch(nint filter, nint rows, uint slot, ulong limit, ulong tied);
    private CachedSearch cachedOriginal;
    private RankedSearch rankedOriginal;
    private Decode filterValue;
    private int cacheLogs, rankLogs, matchLogs;

    private bool SearchForTrial(nint filter)
    {
        if (!active || filter == 0) return false;
        nint item = ReadIntPtr(filter, 16);
        long bytes = ReadIntPtr(filter, 24) - item;
        if (item == 0 || bytes <= 0 || bytes > 4096 || bytes % 16 != 0) return false;
        for (int offset = 0; offset < bytes; offset += 16)
        {
            if (ReadInt32(item, offset) != 0x666c766c) continue;
            nint value = ReadIntPtr(item, offset + 8);
            return value != 0 && filterValue(value) == Key;
        }
        return false;
    }

    private int CachedRoles(nint filter, nint result, nint player, int refresh, ulong limit)
    {
        if (!SearchForTrial(filter)) return cachedOriginal(filter, result, player, refresh, limit);
        // Stock caches cannot contain the trial role. Ask FM to use its
        // normal report lookup. Never replace a player's saved best roles.
        if (Interlocked.Increment(ref cacheLogs) == 1) TracePlugin.Menu("AIWB search requested report rows");
        return 0;
    }

    private int RankedRoles(nint filter, nint rows, uint slot, ulong limit, ulong tied)
    {
        int stock = rankedOriginal(filter, rows, slot, limit, tied);
        if (stock != 0 || !SearchForTrial(filter)) return stock;
        bool found = RoleMenu.InResults(rows, slot, limit, tied);
        if (Interlocked.Increment(ref rankLogs) <= 4 || found && Interlocked.Increment(ref matchLogs) <= 4)
            TracePlugin.Menu($"AIWB search slot={slot} limit={limit} tied={tied} matched={found}");
        return found ? 1 : 0;
    }

    // The full title renderer asks for a concept first. ID 15 gives the
    // generic Player title. A miss falls through to FM's mask formatter.
    // Never change the concept ID for storage, scoring or other consumers.
    private int TitleConcept(nint role, nint caller)
    {
        int stock = conceptOriginal(role);
        if (!active || caller != image + 0x2ee2494 || stock != 15 || (ulong)ReadInt64(role) != Key)
            return stock;
        if (Interlocked.Increment(ref titleLogs) <= 8) TracePlugin.Menu("AIWB title via native formatter");
        return int.MinValue;
    }

    private void HookProfile()
    {
        filterValue = GetDelegateForFunctionPointer<Decode>(image + 0x4496654);
        Hook<CachedSearch>(0x12814c0, CachedRoles, out cachedOriginal);
        Hook<RankedSearch>(0x1281608, RankedRoles, out rankedOriginal);
        conceptRoute = TitleConcept;
        SetConcept(GetFunctionPointerForDelegate(conceptRoute));
        Hook(0x4ab59a8, GetDelegateForFunctionPointer<Concept>(NativeLibrary.GetExport(bridge, "aiwb_concept")),
            out conceptOriginal);
        menuRoute = MenuChoices;
        profileRoute = BuildProfile;
        SetMenus(GetFunctionPointerForDelegate(menuRoute), GetFunctionPointerForDelegate(profileRoute));
        Hook<ProfileProperty>(0x1551ef0, ReadProfile, out propertyOriginal);
        Hook<AddSearchItem>(0x124fe50, AddDatabaseRole, out addSearchOriginal);
        Hook(0x1550c60, GetDelegateForFunctionPointer<ProfileRow>(NativeLibrary.GetExport(bridge, "aiwb_profile")),
            out profileOriginal);
        Hook(0x4ab4898, GetDelegateForFunctionPointer<MenuMask>(NativeLibrary.GetExport(bridge, "aiwb_menu")),
            out menuOriginal);
    }

    // Player Database inlines the masks. Only the four wide back slots
    // include PWB. FM checks for duplicate keys before adding the label.
    private nint AddDatabaseRole(nint builder, ref SearchItem item)
    {
        var candidate = item;
        var result = addSearchOriginal(builder, ref item);
        if (!active || candidate.Type == 0 || builder == 0) return result;
        nint filter = ReadIntPtr(builder, 16);
        if (filter != 0 && RoleMenu.IncludeInSearch(ReadInt32(filter), candidate.Key))
        {
            candidate.Key = Key;
            addSearchOriginal(builder, ref candidate);
            if (Interlocked.Increment(ref databaseLogs) <= 6) TracePlugin.Menu("Player Database AIWB option");
        }
        return result;
    }

    private ulong MenuChoices(ulong index, nint caller)
    {
        ulong stock = menuOriginal(index);
        if (!active) return stock;
        int offset = (int)(caller - image);
        ulong choices = RoleMenu.Choices(index, stock, offset);
        if (choices != stock && (choices & Key) != 0 && Interlocked.Increment(ref searchLogs) <= 12)
            TracePlugin.Menu($"search roles caller={offset:X} index={index} mask={choices:X}");
        return choices;
    }

    private nint BuildProfile(nint row, nint context, nint player, uint slot, ulong role,
        nint staff, nint other, uint mode, nint caller)
    {
        bool extra = active && RoleMenu.ProfileEntry(slot, role, (int)(caller - image));
        var result = profileOriginal(row, context, player, slot, extra ? Key : role, staff, other, mode);
        if (extra && Interlocked.Increment(ref profileLogs) <= 12)
            TracePlugin.Menu($"profile slot={slot} packed={(ushort)ReadInt16(row, 16):X4} stars={(ushort)ReadInt16(row, 20):X4}");
        return result;
    }

    // The property getter inlines the stock compact reader. Let FM create
    // the typed UInt64 and release any prior value before filling the payload.
    private int ReadProfile(nint row, uint id, nint output)
    {
        int result = propertyOriginal(row, id, output);
        if (active && id == 0x7061726f && result == 1 && output != 0 && ReadInt64(output, 8) == 0 &&
            Fm27TrialRole.TryDecode((ushort)ReadInt16(row, 16), out ulong key))
        {
            WriteInt64(output, 8, (long)key);
            if (Interlocked.Increment(ref propertyLogs) <= 4) TracePlugin.Menu("profile AIWB key resolved");
        }
        return result;
    }
}
