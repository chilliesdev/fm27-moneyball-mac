// Isolated QA only. Never compile into the Moneyball plugin.
using SI.Bindable.Reference.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FM.UI;
using FM.GamePlugin;
using SI.Bindable;
using SI.Core;
using UnityEngine;
using UnityEngine.UIElements;
using Panel = SI.Bindable.Panel;
using Node = SI.Bindable.Bindings.Node;
using Values = Il2CppSystem.Collections.Generic.List<SI.Core.TypedValue>;

namespace FM27MoneyballButton;
public static partial class BoardQA
{
    internal const string Dir = "/private/tmp/mb-prep-9e6f/auto44/";
    static Bindings tree;
    static Panel planner;
    static float dt;
    static bool running;
    static Node Child(Node node, string name)
    {
        for (var p = node?.FirstChild; p != null; p = p.NextSibling)
            if (p.Name.StartsWith(name, StringComparison.Ordinal))
                return p;
        return null;
    }

    static Il2CppSystem.ReadOnlySpan<char> Span(string text) => new(new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<char>(text.ToCharArray()));
    static TypedValue Get(DynamicReference r, string key)
    {
        if (r == null)
            return null;
        var e = r.GetEnumerator();
        while (e.MoveNext())
            if (PropertyIdentifierSet.Instance.HasID(e.Current.Key) && PropertyIdentifierSet.Instance.GetInfo(e.Current.Key).Name == key)
                return e.Current.Value;
        return null;
    }

    static string Field(DynamicReference r, string key) => Get(r, key)?.AsString();
    static List<VisualElement> Contents(VisualElement root)
    {
        var list = new List<VisualElement>();
        void Visit(VisualElement el)
        {
            list.Add(el);
            for (int i = 0; i < el.hierarchy.childCount; i++)
                Visit(el.hierarchy.ElementAt(i));
        }

        Visit(root);
        return list;
    }

    static void Print(string s) => File.AppendAllText(Dir + "results", s + "\n");
    internal static bool InSandbox() => Application.dataPath.StartsWith(Dir + "shadow/FMAuto44.app/", StringComparison.Ordinal) && Environment.GetEnvironmentVariable("CFFIXED_USER_HOME") == Dir + "home" && File.Exists(Dir + "guard.sb") && Application.version == BoardPitch.Version;
    public static void Start(BepInEx.Logging.ManualLogSource log)
    {
        Plugin.Logger = log;
        running = InSandbox();
        if (running)
            Application.runInBackground = true;
        Print("Host " + Application.version + " active=" + running + " location=" + Application.dataPath);
    }

    public static void End() => running = false;
    public static void Tick()
    {
        if (!running)
            return;
        if (LiveFeed.Sweeping())
        {
            return;
        }

        if (Time.realtimeSinceStartup < dt)
            return;
        dt = Time.realtimeSinceStartup + .018f;
        if (!File.Exists(Dir + "request"))
        {
            Step();
            return;
        }

        try
        {
            var m = PanelManager.Instance;
            if (m == null) return;
            var open = new Il2CppSystem.Collections.Generic.List<Panel>();
            m.GetAllOpenPanels(open);
            Panel title = null;
            planner = null;
            for (int i = 0; i < open.Count; i++)
            {
                var p = open[i];
                if (p.name == "OverviewTitleBar")
                    title = p;
                if (p.name == "TacticalPlannerTool" && p.IsVisible)
                    planner = p;
            }

            if (title == null || planner == null)
                return;
            tree = m.Build(title.PanelID, title.Key, null, null, default).Bindings;
            var b = File.ReadAllText(Dir + "request").Trim().Split(' ');
            File.Delete(Dir + "request");
            if (task != null || pending != 0)
                throw new InvalidOperationException("Busy");
            if (b[0] == "sweep")
                LiveFeed.Sweep(tree, File.ReadAllLines(Dir + "clubs").Select(int.Parse));
            else if (b[0] == "run")
                Handle(b);
            else if (b[0] == "snapshot")
                Read(snapshot: true);
            else if (b[0] == "exchange" && File.Exists(Dir+"experiment"))
            {
                Setup();
                int from=int.Parse(b[1]);
                target=int.Parse(b[2]);
                ip=true;
                queue=new Queue<string>();
                if(!Begin(true,from))throw new Exception("Cannot begin exchange");
                Wait("exchange",.05f);
            }
            else if (b[0] == "inspect")
                Fetch("TacticalPositionsCombined", v => Print(Describe(v)));
        }
        catch (Exception ex)
        {
            Print(ex.ToString());
        }
    }

    internal static string Describe(TypedValue v, int depth = 0)
    {
        if (depth > 5)
            return "...";
        if (v == null || v.IsNull)
            return "null";
        var obj = v.Get();
        if (obj == null)
            return "empty";
        if (obj.TryCast<TeamReference>()is { } t)
            return "team " + t.Index;
        if (obj.TryCast<PersonReference>()is { } p)
            return "person " + p.Index;
        if (obj.TryCast<DynamicReference>()is { } d)
        {
            var e = d.GetEnumerator();
            var a = new List<string>();
            while (e.MoveNext())
            {
                var k = e.Current.Key;
                if (!PropertyIdentifierSet.Instance.HasID(k))
                    continue;
                var name = PropertyIdentifierSet.Instance.GetInfo(k).Name;
                a.Add(name + "=" + Describe(e.Current.Value, depth + 1));
            }

            return string.Join(",", a);
        }

        if (obj.TryCast<Values>()is { } rows)
            return "rows " + rows.Count + " " + string.Join(" | ", Enumerable.Range(0, Math.Min(24, rows.Count)).Select(i => Describe(rows[i], depth + 1)));
        return obj.GetIl2CppType().Name + "=" + v.AsString();
    }
}

internal sealed partial class LiveFeed
{
    static readonly Queue<PreparationRead> Requests = new();
    internal static bool Sweeping()
    {
        if (Requests.Count == 0)
            return false;
        if (Requests.Peek().Tick())
            Requests.Dequeue();
        return true;
    }

    internal static void Sweep(Bindings tree, IEnumerable<int> ids)
    {
        foreach (int id in ids)
            Requests.Enqueue(new PreparationRead(tree, id, "visualiser-test", fixture =>
            {
                var output = new System.Text.StringBuilder();
                foreach (var view in fixture.Alternatives.Values.Prepend(fixture))
                {
                    var team = view.Opponent;
                    var players = team.Players;
                    string Values(Func<BoardPlayer, string> field) => string.Join(" ", players.Select(field));
                    string Roles(bool a) => Values(p => p.PitchSlot(a) + "/" + p.Badge(a));
                    string Flags(BoardPlayer p) => string.Concat(new[] { true, false }.Select(a => p.RoleConflict(a) == null ? "-" : "X"));
                    int N(BoardPlayer p, bool a) => p.Visualiser.Keys.Count(z => z.Attack == a && z.Zone >= 0);
                    output.AppendLine(string.Join("\t", id, fixture.Date, team.Index, team.Name, view.View, team.Source, team.Unavailable ?? "", team.Formation, players.Count, players.Sum(p => N(p, true) + N(p, false)), 0, 0, Roles(true), Roles(false), Values(p => p.Index.ToString()), string.Join(" ", Projection.Requests().Select(z => players.Count(p => p.Visualiser.ContainsKey(z)))), Values(p => p.Badge(true) + "/" + p.Badge(false)), Values(p => N(p, true) + "/" + N(p, false)), team.StarterSlotsOnly, fixture.ManagerTeam, Values(Flags), fixture.Pitch.Length, Values(p => string.Concat(Projection.Requests().Select(z => !p.Visualiser.ContainsKey(z) ? '-' : 'P')))));
                }

                File.AppendAllText(BoardQA.Dir + "sweep.tsv", output.ToString());
            }, BoardPitch.Standard));
    }
}
