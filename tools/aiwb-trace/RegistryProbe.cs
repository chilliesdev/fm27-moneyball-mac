using System.Globalization;
using AdvancedInvertedWingBack;
using FM.UI;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using SI.Translation;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AiwbTrace;

// Unity-thread checks. The guarded selector starts only after the detached checks.
internal static class RegistryProbe
{
    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    private static void VerifyBuiltins(RolesData data, Il2CppReferenceArray<RoleDataEntry> entries, bool ip)
    {
        for (int i = 0; i < entries.Length; ++i)
        {
            var entry = entries[i];
            ulong id = ip ? (ulong)entry.InPossessionRoleID : (ulong)entry.OutOfPossessionRoleID;
            Require(id != 0 && data.GetEntry(id, ip)?.Pointer == entry.Pointer,
                $"Changed built-in entry at index {i}, IP={ip}");
        }
    }

    private static RolesData active;
    private static RoleDataEntry role;
    private static Il2CppReferenceArray<RoleDataEntry> original, registered;

    private static Il2CppReferenceArray<RoleDataEntry> Append(Il2CppReferenceArray<RoleDataEntry> ip,
        RoleDataEntry entry)
    {
        var extended = new Il2CppReferenceArray<RoleDataEntry>(ip.Length + 1);
        for (int i = 0; i < ip.Length; i++) extended[i] = ip[i];
        extended[ip.Length] = entry;
        return extended;
    }

    internal static bool CheckRebuild(RolesData source)
    {
        if (active == null || source.Pointer != active.Pointer || registered == null) return false;
        var ip = source.m_storedInPossessionDataEntryList;
        Require(ip.Pointer == registered.Pointer && ip.Length == 41 && ip[40]?.Pointer == role.Pointer &&
            source.m_inPossessionRoleLookup.Count == 41 &&
            source.GetEntry(Fm27TrialRole.Key, true)?.Pointer == role.Pointer &&
            source.GetEntry(Fm27TrialRole.Key, false)?.Pointer != role.Pointer, "AIWB registry mismatch");
        var defence = source.m_storedOutOfPossessionEntryList;
        Require(defence.Length == 39 && source.m_outOfPossessionRoleLookup.Count == 39, "Defensive registry changed");
        VerifyBuiltins(source, original, true);
        VerifyBuiltins(source, defence, false);
        return true;
    }

    internal static void Register(RolesData source)
    {
        var id = (InPossessionRole)Fm27TrialRole.Key;
        var lookup = source.m_inPossessionRoleLookup;
        Require(active == null && lookup.Count == 40 && !lookup.ContainsKey(id), "IP key conflict");
        active = source;
        try
        {
            role = ScriptableObject.CreateInstance(Il2CppType.Of<RoleDataEntry>()).Cast<RoleDataEntry>();
            role.name = Role.Name;
            role.m_roleID = Fm27TrialRole.Key.ToString(CultureInfo.InvariantCulture);
            RoleText.Initialise(role, lookup[InPossessionRole.AdvancedWingBack],
                lookup[InPossessionRole.ChannelMidfielder]);
            // Setup rebuilds the lookup from the stored list. Keep the stock
            // list untouched and retain its exact instance for removal.
            original = source.m_storedInPossessionDataEntryList;
            Require(original.Length == 40, "IP source changed");
            registered = Append(original, role);
            source.m_storedInPossessionDataEntryList = registered;
            lookup.Add(id, role);
            Require(CheckRebuild(source), "Role unavailable");
            TracePlugin.Menu("Stored list and lookup IP=41 OOP=39. All 79 originals verified.");
        }
        catch { Remove(); throw; }
    }

    internal static void Remove()
    {
        RoleText.Clear();
        if (active != null && role != null)
        {
            var id = (InPossessionRole)Fm27TrialRole.Key;
            var lookup = active.m_inPossessionRoleLookup;
            if (registered != null && active.m_storedInPossessionDataEntryList?.Pointer == registered.Pointer)
                active.m_storedInPossessionDataEntryList = original;
            if (lookup.ContainsKey(id) && lookup[id]?.Pointer == role.Pointer) lookup.Remove(id);
            Object.Destroy(role);
        }
        active = null;
        role = null;
        original = registered = null;
    }

    internal static void CheckLive(RolesData source, Action<string> log)
    {
        const ulong key = Fm27TrialRole.Key;
        var ip = source.m_storedInPossessionDataEntryList;
        var oop = source.m_storedOutOfPossessionEntryList;
        var lookup = source.m_inPossessionRoleLookup;
        var id = (InPossessionRole)key;
        Require(lookup.Count == 40 && !lookup.ContainsKey(id), "Unexpected live IP lookup");
        using var native = new NativeTeam();
        var entry = ScriptableObject.CreateInstance(Il2CppType.Of<RoleDataEntry>()).Cast<RoleDataEntry>();
        var extended = Append(ip, entry);
        bool added = false;
        try
        {
            entry.name = Role.Name;
            entry.m_roleID = key.ToString(CultureInfo.InvariantCulture);
            Require(entry.InPossessionRoleID == id, "ID mismatch");
            source.m_storedInPossessionDataEntryList = extended;
            lookup.Add(id, entry);
            added = true;
            var loaded = source.GetEntry(key, true);
            Require(source.m_storedInPossessionDataEntryList[40]?.Pointer == entry.Pointer &&
                loaded?.Pointer == entry.Pointer && loaded.name == Role.Name &&
                source.GetEntry(key, false)?.Pointer != entry.Pointer &&
                lookup.Count == 41 && source.m_outOfPossessionRoleLookup.Count == 39, "Live lookup failed");
            VerifyBuiltins(source, ip, true);
            VerifyBuiltins(source, oop, false);
            log("Live registry: AIWB resolved IP only. IP=41 OOP=39. Original entries preserved.");
            native.Check((ulong)loaded.InPossessionRoleID, log);
        }
        finally
        {
            if (source.m_storedInPossessionDataEntryList?.Pointer == extended.Pointer)
                source.m_storedInPossessionDataEntryList = ip;
            if (added && lookup.ContainsKey(id) && lookup[id]?.Pointer == entry.Pointer)
                lookup.Remove(id);
            Object.Destroy(entry);
            Require(lookup.Count == 40 && !lookup.ContainsKey(id) &&
                source.m_storedInPossessionDataEntryList.Pointer == ip.Pointer, "Live cleanup failed");
            VerifyBuiltins(source, ip, true);
            VerifyBuiltins(source, oop, false);
            log("Live registry: restored IP=40 OOP=39. No tactic submitted.");
        }
    }

    internal static void Check(RolesData source, Action<string> log)
    {
        const ulong key = Fm27TrialRole.Key;
        var ip = source.m_storedInPossessionDataEntryList;
        var oop = source.m_storedOutOfPossessionEntryList;
        Require(ip.Length == 40 && oop.Length == 39 && !Enum.IsDefined((InPossessionRole)key)
            && !Enum.IsDefined((OutOfPossessionRole)key), "Unexpected role set");
        VerifyBuiltins(source, ip, true);
        VerifyBuiltins(source, oop, false);

        RolesData trial = null;
        RoleDataEntry entry = null;
        try
        {
            trial = ScriptableObject.CreateInstance(Il2CppType.Of<RolesData>()).Cast<RolesData>();
            Require(trial.Pointer != source.Pointer &&
                trial.m_inPossessionRoleLookup.Pointer != source.m_inPossessionRoleLookup.Pointer &&
                trial.m_outOfPossessionRoleLookup.Pointer != source.m_outOfPossessionRoleLookup.Pointer,
                "Shared role lookup");
            entry = ScriptableObject.CreateInstance(Il2CppType.Of<RoleDataEntry>()).Cast<RoleDataEntry>();
            entry.name = Role.Name;
            entry.m_roleID = key.ToString(CultureInfo.InvariantCulture);
            Require((ulong)entry.InPossessionRoleID == key, "FM rejected the numeric key");

            var extended = Append(ip, entry);
            var defence = new Il2CppReferenceArray<RoleDataEntry>(oop.Length);
            for (int i = 0; i < oop.Length; i++) defence[i] = oop[i];
            trial.m_storedInPossessionDataEntryList = extended;
            trial.m_storedOutOfPossessionEntryList = defence;
            for (int pass = 0; pass < 2; ++pass)
            {
                trial.Setup();
                var found = trial.GetEntry(key, true);
                Require(found?.Pointer == entry.Pointer && found.name == Role.Name &&
                    (ulong)found.InPossessionRoleID == key, "Wrong IP entry");
                Require(trial.GetEntry(key, false)?.Pointer != entry.Pointer, "Unexpected OOP entry");
                VerifyBuiltins(trial, ip, true);
                VerifyBuiltins(trial, oop, false);
            }
            log("Private registry: AIWB IP=41 OOP=39. Two rebuilds preserved all 79 originals.");
            trial.m_storedInPossessionDataEntryList = ip;
            trial.Setup();
            Require(trial.GetEntry(key, true)?.Pointer != entry.Pointer, "Stale AIWB entry");
            VerifyBuiltins(trial, ip, true);
            Require(source.m_storedInPossessionDataEntryList.Pointer == ip.Pointer &&
                source.m_storedOutOfPossessionEntryList.Pointer == oop.Pointer,
                "Unexpected source array change");
            VerifyBuiltins(source, ip, true);
            VerifyBuiltins(source, oop, false);
            log("Private registry: AIWB removed. Source IP=40 OOP=39 unchanged.");
            foreach (string text in new[] { Role.Name, Role.Code, Role.Description })
            {
                string formatted = TranslationManager.Format(text);
                Require(formatted == text, "FM formatter changed role text");
            }
            log("Private registry: FM formatter preserved AIWB name, code and description.");
        }
        finally
        {
            if (trial != null) Object.Destroy(trial);
            if (entry != null) Object.Destroy(entry);
        }
    }
}
