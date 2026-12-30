using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using FM.GamePlugin;
using FM.UI;
using HarmonyLib;
using UnityEngine;

namespace AiwbTrace;

[BepInDependency("com.fm27.moneyball.button", BepInDependency.DependencyFlags.SoftDependency)]
[BepInPlugin(Id, "AIWB role trace", "0.2.0")]
public sealed class TracePlugin : BasePlugin
{
    private const string Id = "com.fm27.moneyball.aiwb.trace";
    private static ManualLogSource logger;
    private static NativeTeam observer;
    private readonly Harmony hooks = new(Id);
    private TacticReadback readback;
    private static int eventCount;
    internal static bool MenuEnabled => logger != null && Environment.GetEnvironmentVariable("FM27_AIWB_NATIVE") == "1";
    internal static void Menu(string message) => logger?.LogInfo("Role menu " + message);
    internal static int Serial => logger == null ? 0 : Volatile.Read(ref eventCount);
    internal static void Note(int serial, string result)
    {
        if (serial == Serial) logger?.LogInfo($"Planner after event {serial}: {result}");
    }
    private static int lookups;
    private static int errors;
    private static RolesData pending;
    private static int scheduled;
    [ThreadStatic] private static bool probing;

    internal static void TestRegistry()
    {
        if (ReferenceEquals(Volatile.Read(ref pending), null)) return;
        var source = Interlocked.Exchange(ref pending, null);
        if (source == null || logger == null) return;
        try
        {
            probing = true;
            RegistryProbe.Check(source, message => logger.LogInfo(message));
            if (MenuEnabled)
            {
                RegistryProbe.CheckLive(source, message => logger.LogInfo(message));
                observer = new NativeTeam();
                if (Environment.GetEnvironmentVariable("FM27_AIWB_ROLE") == "1")
                {
                    if (CareerProfile.Integrated &&
                        (!IL2CPPChainloader.Instance.Plugins.TryGetValue("com.fm27.moneyball.button", out var moneyball)
                        || moneyball.Instance == null))
                        throw new InvalidOperationException("Moneyball was not loaded");
                    observer.EnableSelector();
                    RegistryProbe.Register(source);
                    observer.Activate();
                    if (CareerProfile.Integrated)
                    {
                        CareerProfile.Publish(CareerProfile.Data);
                        logger.LogInfo("AIWB and Moneyball active. Local AIWB careers unlocked.");
                    }
                    else logger.LogInfo("AIWB selector active in isolated client.");
                }
                else observer.ObserveSelection();
                logger.LogInfo("Native role menu observer ready.");
            }
        }
        catch (Exception error)
        {
            if (CareerProfile.Integrated)
            {
                logger?.LogError("AIWB startup failed. Careers remain locked. " + error.Message);
                Application.Quit();
            }
            RegistryProbe.Remove();
            observer?.Dispose();
            observer = null;
            logger.LogWarning($"Registry probe failed: {error.GetType().Name} {error.Message}");
        }
        finally { probing = false; }
    }

    public override void Load()
    {
        if (!CareerProfile.Configure(Application.version, Application.dataPath))
        {
            Log.LogWarning("AIWB inactive. Check the FM27 version, launcher and career profile.");
            return;
        }

        logger = Log;
        try
        {
            readback = AddComponent<TacticReadback>();
            hooks.PatchAll(typeof(TracePlugin).Assembly);
            Log.LogInfo("AIWB trace active. Observing role setup, lookups and tactic events.");
        }
        catch
        {
            Unload();
            throw;
        }
    }

    public override bool Unload()
    {
        logger = null;
        pending = null;
        RegistryProbe.Remove();
        observer?.Dispose();
        observer = null;
        if (readback != null) UnityEngine.Object.Destroy(readback);
        hooks.UnpatchSelf();
        return true;
    }

    internal static void Failed(Exception error)
    {
        if (Interlocked.Increment(ref errors) == 1)
            logger?.LogWarning("Trace read failed: " + error.GetType().Name);
    }

    [HarmonyPatch(typeof(RolesData), nameof(RolesData.Setup))]
    private static class Setup
    {
        [HarmonyPostfix]
        private static void Postfix(RolesData __instance)
        {
            if (probing) return;
            try
            {
                if (RegistryProbe.CheckRebuild(__instance))
                {
                    Menu("AIWB retained after role setup.");
                    return;
                }
                var ip = __instance.m_storedInPossessionDataEntryList;
                var oop = __instance.m_storedOutOfPossessionEntryList;
                logger?.LogInfo($"Setup IP={ip.Length} OOP={oop.Length}");
                for (int i = 0; i < ip.Length; i++)
                {
                    var role = ip[i];
                    logger?.LogInfo($"IP asset {i} {role.m_roleID} mask={(ulong)role.InPossessionRoleID}");
                }
                if (ip.Length == 40 && oop.Length == 39 && Interlocked.Exchange(ref scheduled, 1) == 0)
                    Interlocked.Exchange(ref pending, __instance);
            }
            catch (Exception error) { Failed(error); }
        }
    }

    [HarmonyPatch(typeof(RolesData), nameof(RolesData.GetEntry), typeof(ulong), typeof(bool))]
    private static class Lookup
    {
        [HarmonyPostfix]
        private static void Postfix(ulong __0, bool __1, RoleDataEntry __result)
        {
            if (probing || !__1 || Volatile.Read(ref lookups) >= 128) return;
            try
            {
                ulong? actual = __result == null ? null : (ulong)__result.InPossessionRoleID;
                if (actual == __0 && (InPossessionRole)__0 is not
                    (InPossessionRole.InsideWingBack or InPossessionRole.AdvancedWingBack or
                     InPossessionRole.ChannelMidfielder or InPossessionRole.PlaymakingWingBack)) return;
                int index = Interlocked.Increment(ref lookups);
                if (index <= 128) logger?.LogInfo($"IP lookup {index} requested={__0} returned={actual}");
            }
            catch (Exception error) { Failed(error); }
        }
    }

    // Observe the last managed send before native dispatch. A send is not
    // evidence that the simulation accepted a selection.
    [HarmonyPatch(typeof(GamePlugin), "SendEvent")]
    private static class Send
    {
        [HarmonyPostfix]
        private static void Postfix(uint __0)
        {
            var id = (InteropEventIDs)__0;
            if (id is not (InteropEventIDs.EventFmxSelectRole or InteropEventIDs.EventFmxTacticQuickChangeRole
                or InteropEventIDs.EventFmxConfirmTactic or InteropEventIDs.EventFmxApplyTactic
                or InteropEventIDs.EventFmxConfirmTacticalChanges)) return;
            int index = Interlocked.Increment(ref eventCount);
            if (index <= 128) logger?.LogInfo($"Tactic event {index} {id}");
        }
    }
}
