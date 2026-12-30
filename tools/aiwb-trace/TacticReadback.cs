using FM.UI;
using SI.Bindable;
using SI.Bindable.Reference.Core;
using SI.Core;
using UnityEngine;
using Node = SI.Bindable.Bindings.Node;
using Panel = SI.Bindable.Panel;
using Values = Il2CppSystem.Collections.Generic.List<SI.Core.TypedValue>;

namespace AiwbTrace;

// Issue reads only from the Unity thread, never from a Harmony callback.
public sealed class TacticReadback : MonoBehaviour
{
    private readonly ReadbackState state = new();
    public TacticReadback(IntPtr ptr) : base(ptr) { }

    private static Node Child(Node root, string name)
    {
        for (var n = root?.FirstChild; n != null; n = n.NextSibling)
            if (ReadbackState.MatchesNode(n.Name, name)) return n;
        return null;
    }

    private static Il2CppSystem.ReadOnlySpan<char> Span(string name) =>
        new(new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<char>(name.ToCharArray()));

    private static string Field(DynamicReference row, string name)
    {
        var it = row.GetEnumerator();
        var properties = PropertyIdentifierSet.Instance;
        while (it.MoveNext())
            if (properties.HasID(it.Current.Key) && properties.GetInfo(it.Current.Key).Name == name)
                return it.Current.Value?.AsString()?.Split((char)2)[^1].Trim((char)1, ' ');
        return null;
    }

    private void Update()
    {
        TracePlugin.TestRegistry();
        int serial = TracePlugin.Serial;
        if (serial == 0 || !state.Due(serial, Time.realtimeSinceStartup, out var request)) return;
        try
        {
            var manager = PanelManager.Instance;
            var panels = new Il2CppSystem.Collections.Generic.List<Panel>();
            manager.GetAllOpenPanels(panels);
            Panel title = null;
            bool visible = false;
            for (int i = 0; i < panels.Count; i++)
            {
                var panel = panels[i];
                if (panel.name == "OverviewTitleBar") title = panel;
                if (panel.name == "TacticalPlannerTool" && panel.IsVisible) visible = true;
            }
            if (title == null || !visible)
            {
                TracePlugin.Note(serial, "no active tactics planner");
                return;
            }
            var tree = manager.Build(title.PanelID, title.Key, null, null, default).Bindings;
            var cache = Child(tree.m_root, "GameStateCache");
            var club = Child(Child(cache, "Manager"), "Club");
            var source = Child(club, "MainTeam")?.Value;
            var team = source?.Get()?.TryCast<TeamReference>()?.Index ?? 0;
            if (team <= 0)
            {
                TracePlugin.Note(serial, cache == null ? "game state unavailable" :
                    club == null ? "manager club unavailable" : "team unavailable");
                return;
            }
            Action<Bindings.Key, TypedValue> receive = (_, value) =>
            {
                if (TracePlugin.Serial != serial) return;
                try
                {
                    var list = value?.Get()?.TryCast<Values>();
                    var rows = new (int, uint, ulong)[list?.Count == 11 ? 11 : 0];
                    for (int i = 0; i < rows.Length; i++)
                    {
                        var row = list[i]?.Get()?.TryCast<DynamicReference>();
                        if (row == null || !int.TryParse(Field(row, "TeamSelectionIndex"), out int index) ||
                            !uint.TryParse(Field(row, "IPPosition"), out uint slot) ||
                            !ulong.TryParse(Field(row, "IPRole"), out ulong role)) break;
                        rows[i] = (index, slot, role);
                    }
                    var note = state.Reply(TracePlugin.Serial, request, Time.realtimeSinceStartup, team, rows);
                    if (note != null) TracePlugin.Note(serial, note);
                }
                catch (Exception error) { TracePlugin.Failed(error); }
            };
            BindingUtils.BuildRequest(tree, source).AddContext(Span("Boolean"), TypedValue.Create(true))
                .BindOneShot(Span("Tactic.TacticalPositionsCombined"), manager, receive);
        }
        catch (Exception error) { TracePlugin.Failed(error); }
    }
}
