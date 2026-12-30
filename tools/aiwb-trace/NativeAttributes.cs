using System.Runtime.InteropServices;
using AdvancedInvertedWingBack;
using Slot = PlayingDataFlags.PositionMask;
using static System.Runtime.InteropServices.Marshal;

namespace AiwbTrace;

internal sealed partial class NativeTeam
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Highlight(int attribute, ulong role, IntPtr critical);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int AttributeRoute(int attribute, ulong role, IntPtr critical, IntPtr caller);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int AttributeQuery(int value);
    [DllImport(Bridge, EntryPoint = "aiwb_set_attributes", CallingConvention = CallingConvention.Cdecl)]
    private static extern void SetAttributes(IntPtr route);
    private const int TrainingReturn = 0x44692c;
    private AttributeRoute attributeRoute;
    private readonly HashSet<int> training = Role.Attributes.Where(a => a.Train).Select(a => (int)a.Fm27Id).ToHashSet();
    private int trainingCount;
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Priority(int attribute, ulong role);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int RawScore(IntPtr player, ulong role, int position, int familiarity);

    [DllImport(Bridge,
        EntryPoint = "aiwb_score", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ScoreWithTable(IntPtr player, ulong role, int position, int familiarity,
        IntPtr input, IntPtr scoreLoop);

    private readonly byte[] highlights = Fm27Attributes.CreateHighlightRecord();
    private IntPtr scoring;
    private Highlight highlightOriginal;
    private Priority priorityOriginal;
    private RawScore rawOriginal;
    private int highlightCount, scoreCount;

    private void HookAttributes()
    {
        var bytes = Fm27Attributes.CreateScoringInput();
        scoring = AllocHGlobal(bytes.Length);
        Copy(bytes, 0, scoring, bytes.Length);
        bridge = NativeLibrary.Load(CareerProfile.Library);
        var dispatch = NativeLibrary.GetExport(bridge, "aiwb_attribute");
        var target = GetDelegateForFunctionPointer<Highlight>(dispatch);
        Require(GetFunctionPointerForDelegate(target) == dispatch, "Invalid attribute route");
        attributeRoute = HighlightChoice;
        SetAttributes(GetFunctionPointerForDelegate(attributeRoute));
        Hook<Highlight>(0x4ab8c74, target, out highlightOriginal);
        Hook<Priority>(0x4ab8dec, PriorityChoice, out priorityOriginal);
        Hook<RawScore>(0x4ab9c2c, ScoreChoice, out rawOriginal);
    }

    private int HighlightChoice(int attribute, ulong role, IntPtr critical, IntPtr caller)
    {
        if (role != Key) return highlightOriginal(attribute, role, critical);
        if (caller == image + TrainingReturn)
        {
            if (active && Interlocked.Increment(ref trainingCount) == 1)
                TracePlugin.Menu("AIWB training selection");
            return training.Contains(attribute) ? 1 : 0;
        }
        if (active && Interlocked.Increment(ref highlightCount) == 1)
            TracePlugin.Menu("AIWB attribute highlight lookup");
        if ((uint)attribute >= 69 || highlights[attribute] > 1) return 0;
        if (highlights[attribute] == 0 && critical != IntPtr.Zero) WriteByte(critical, 1);
        return 1;
    }

    private int PriorityChoice(int attribute, ulong role)
    {
        if (role != Key) return priorityOriginal(attribute, role);
        if ((uint)attribute >= 69) return 0;
        return highlights[attribute] switch { 0 => 100, 1 => 50, _ => 0 };
    }

    private int ScoreChoice(IntPtr player, ulong role, int position, int familiarity)
    {
        if (role != Key || player == IntPtr.Zero || !Role.Available((Slot)position, true))
            return rawOriginal(player, role, position, familiarity);
        if (active && Interlocked.Increment(ref scoreCount) == 1)
            TracePlugin.Menu("AIWB raw attribute lookup");
        return ScoreWithTable(player, role, position, familiarity, scoring, image + 0x4ab9c68);
    }

    // Native calculation only. Never convert these raw points into stars here.
    private void CheckAttributes(Action<string> log)
    {
        var raw = GetDelegateForFunctionPointer<RawScore>(image + 0x4ab9c2c);
        var highlight = GetDelegateForFunctionPointer<Highlight>(image + 0x4ab8c74);
        var priority = GetDelegateForFunctionPointer<Priority>(image + 0x4ab8dec);
        var player = team + 0x1900;
        var flag = team + 0x1a00;
        Copy(Enumerable.Repeat((byte)50, 69).ToArray(), 0, player + 8, 69);
        ulong iwb = 1UL << 44;
        int baseline = raw(player, iwb, 8, 20);
        Require(baseline > 0 && raw(player, Key, 8, 20) == 0, "Unexpected IP attribute mapping");
        Require(ScoreWithTable(player, Key, 8, 20, image + 0x5536e21, image + 0x4ab9c68) == 0,
            "Empty input check failed");
        var controls = new (int Found, int KeyFlag, int Value)[69];
        for (int i = 0; i < 69; i++)
        {
            WriteByte(flag, 0);
            controls[i] = (highlight(i, iwb, flag), ReadByte(flag), priority(i, iwb));
        }
        HookAttributes();
        var attributeAt = GetDelegateForFunctionPointer<AttributeQuery>(image + 0x4ab9c08);
        var eligible = GetDelegateForFunctionPointer<AttributeQuery>(image + 0x2d4832c);
        var selectedTraining = new HashSet<int>();
        for (int index = 0; index < 47; index++)
        {
            var id = attributeAt(index);
            if (HighlightChoice(id, Key, flag, image + TrainingReturn) != 0 && eligible(id) != 0)
                selectedTraining.Add(id);
        }
        Require(selectedTraining.Count == 15 && selectedTraining.SetEquals(training), "Training selection changed");
        for (int i = 0; i < 69; i++)
        {
            WriteByte(flag, 0);
            Require(controls[i] == (highlight(i, iwb, flag), ReadByte(flag), priority(i, iwb)),
                "Inside Wing-Back highlights changed");
            int weight = Role.Attributes.FirstOrDefault(a => a.Fm27Id == i)?.Weight ?? 0;
            WriteByte(flag, 0);
            Require(highlight(i, Key, flag) == (weight >= 2 ? 1 : 0) &&
                ReadByte(flag) == (weight == 3 ? 1 : 0) &&
                priority(i, Key) == (weight == 3 ? 100 : weight == 2 ? 50 : 0), "Wrong highlight tier");
            WriteByte(player, 8 + i, 93);
            foreach (int slot in new[] { 4, 8, 32, 64 })
                Require(raw(player, Key, slot, 20) == 100 + 2 * weight, "Wrong AIWB attribute weight");
            WriteByte(player, 8 + i, 50);
        }
        Require(raw(player, iwb, 8, 20) == baseline && raw(player, Key, 8, 11) < raw(player, Key, 8, 20),
            "Raw role control or familiarity failed");
        log("Native attributes: 69 highlight checks, 15 eligible training attributes, 276 weighted scores and familiarity on separate inputs.");
    }
}
