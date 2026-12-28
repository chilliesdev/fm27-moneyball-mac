using SI.Bindable.Reference.Core;
using System;
using System.Linq;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;
using SI.Bindable;
using SI.Core;
using System.IO;
using UnityEngine.UIElements;
using Panel = SI.Bindable.Panel;
using FM.UI;
using FM.GamePlugin;
using Values = Il2CppSystem.Collections.Generic.List<SI.Core.TypedValue>;
using Node = SI.Bindable.Bindings.Node;

namespace FM27MoneyballButton;
public static partial class BoardQA
{
    static SI.UI.DragAndDropSubsystem Drag => GameSubsystems.Get<SI.UI.DragAndDropSubsystem>();

    static FMTacticsPanel[] panels;
    static void Setup()
    {
        if (!Application.dataPath.Contains("/auto44/shadow/FMAuto44.app/") || Application.version != BoardPitch.Version || planner == null || tree == null)
            throw new Exception("Disposable test only " + Application.dataPath);
        panels = Contents(planner).Select(x => x.TryCast<FMTacticsPanel>()).Where(x => x != null && x.m_positions?.Length == 24 && x.worldBound.width > 0 && x.UseDragDrop).ToArray();
        Print("Pitch " + string.Join(" ", panels.Select(x => x.name + "/" + x.m_inPossession)));
    }

    static IEnumerable<VisualElement> Cell(bool ip, int mask)
    {
        var pitch = panels.Single(p => p.m_inPossession == ip);
        for (int i = 0; i < 24; i++)
        {
            if ((int)FMPositionHelper.PosIDToPosMask((FMPositionHelper.PositionID)(i + 1)) != mask)
                continue;
            var c = pitch.m_positions[i];
            var els = Contents(c.ContentTarget);
            if (c.Content.Root != null)
                els.AddRange(Contents(c.Content.Root));
            return els.DistinctBy(v => v.Pointer);
        }

        throw new Exception("Slot " + mask);
    }

    static bool Begin(bool ip, int mask)
    {
        var from = Cell(ip, mask).Select(v => v.TryCast<FMDraggableObject>()).FirstOrDefault(d => d != null && d.DragData?.AsString() == mask.ToString() && d.m_canHandleDragDrop && d.IsInteractable());
        if (from == null || Drag.IsDragging)
            return false;
        from.Interact();
        return Drag.IsDragging;
    }

    static bool Finish(bool ip, int mask)
    {
        if (!Drag.IsDragging)
            return false;
        foreach (var d in Cell(ip, mask).Select(v => v.TryCast<FMDropTarget>()).Where(d => d != null && d.Droppable && d.DropData?.AsString() == mask.ToString()))
            if (d.CanDrop(Drag.State))
            {
                Drag.Drop(d.Cast<SI.UI.IDropTarget>());
                return true;
            }

        Drag.CancelDrag();
        return false;
    }

    static bool Open(bool ip, int mask)
    {
        var btn = Cell(ip, mask).Select(v => v.TryCast<SIButton>()).FirstOrDefault(d => d != null && d.name == "RoleButton" && d.worldBound.width > 1);
        if (btn == null)
            return false;
        btn.SimulateButtonClick(false);
        return true;
    }

    static void Handle(string[] b)
    {
        Setup();
        if (b[0] == "run")
        {
            queue = new Queue<string>(File.ReadAllLines(Dir + "batch"));
            Next();
        }
    }

    static int pending;
    static void Fetch(string field, Action<TypedValue> accept, bool? ip = null, int? index = null, int? x = null, int? y = null, bool optional = false)
    {
        var node = Child(Child(Child(Child(tree.m_root, "GameStateCache"), "Manager"), "Club"), "MainTeam");
        var r = BindingUtils.BuildRequest(tree, node.Value).AddContext(Span("Boolean"), TypedValue.Create(true));
        if (ip.HasValue)
            r = r.AddContext(Span("InPossession"), TypedValue.Create(ip.Value));
        if (index.HasValue)
            r = r.AddContext(Span("TeamSelectionIndex"), TypedValue.Create(index.Value));
        if (x.HasValue)
            r = r.AddContext(Span("PitchLength"), TypedValue.Create(length)).AddContext(Span("PitchWidth"), TypedValue.Create(75f)).AddContext(Span("PitchPositionX"), TypedValue.Create(x.Value)).AddContext(Span("PitchPositionY"), TypedValue.Create(y.Value));
        if (!optional) pending++;
        Action<Bindings.Key, TypedValue> cb = (_, v) =>
        {
            if (!optional) pending--;
            try
            {
                accept(v);
            }
            catch (Exception ex)
            {
                Print("Read error " + ex);
            }
        };
        r.BindOneShot(Span("Tactic." + field), PanelManager.Instance, cb);
    }

    static Queue<string> queue;
    static string tag, task;
    static ulong[][] goal, current;
    static int[] ids;
    static int actions, round, failed, slot, target;
    static bool ip, linked, full;
    static int mask;
    static ulong role;
    static ulong[] available;
    static string state;
    static void Wait(string s, float seconds = .018f)
    {
        task = s;
        dt = Time.realtimeSinceStartup + seconds;
    }

    static void Next()
    {
        if (!queue.TryDequeue(out var line))
        {
            Print("DONE");
            task = null;
            return;
        }

        var fields = line.Split('\t');
        tag = fields[0];
        actions = round = failed = 0;
        goal = fields[1].Split(' ').Select(s => s.Split('/').Select(ulong.Parse).ToArray()).ToArray();
        linked = goal[0][2] > 0;
        full = goal.All(r => r[3] != 0);
        length = fields.Length == 3 ? float.Parse(fields[2], System.Globalization.CultureInfo.InvariantCulture) : 100.58f;
        if (length != 100.58f && length != 105f)
            throw new Exception("Pitch size");
        Print("START " + tag);
        Wait("read");
    }

    static Panel Card()
    {
        var ps = new Il2CppSystem.Collections.Generic.List<Panel>();
        PanelManager.Instance.GetAllOpenPanels(ps);
        for (int i = 0; i < ps.Count; i++)
            if (ps[i].name == "PlayerInstructionRoleEditCard" && ps[i].IsVisible)
                return ps[i];
        return null;
    }

    static void Close(Panel card)
    {
        Contents(card).Select(x => x.TryCast<SIButton>()).First(x => x != null && x.name == "buttons-controls-pc-default").SimulateButtonClick(false);
    }

    static void Read(bool snapshot = false)
    {
        current = null;
        Fetch("TacticalPositionsCombined", v =>
        {
            var rows = v.Get().TryCast<Values>();
            var positions = new ulong[11][];
            ids = new int[11];
            for (int j = 0; j < rows.Count; j++)
            {
                var d = rows[j].Get().TryCast<DynamicReference>();
                int i = int.Parse(Field(d, "TeamSelectionIndex"));
                ids[i] = Get(d, "Player").Get().TryCast<PersonReference>().Index;
                positions[i] = new[]
                {
                    "IPPosition",
                    "IPRole",
                    "OOPPosition",
                    "OOPRole"
                }.Select(k => ulong.Parse(Field(d, k))).ToArray();
            }

            if (positions.All(a => a != null) && ids.Distinct().Count() == 11 && ids.All(i => i > 0))
                current = positions;
            if (snapshot && current != null)
            {
                using var file = new StreamWriter(new FileStream(Dir + "original", FileMode.CreateNew, FileAccess.Write));
                file.WriteLine("restore\t" + string.Join(" ", current.Select(v => string.Join("/", v))));
                Print("Original selection " + string.Join(" ", ids));
            }
        });
        if (!snapshot)
            Wait("plan");
    }

    static void Move(int s, ulong from, ulong to)
    {
        ip = s == 0;
        target = (int)to;
        Print($"MOVE {s} {from} {to}");
        if (!Begin(ip, (int)from))
            throw new Exception("Drag source");
        Wait("drop", .035f);
    }

    static void Plan()
    {
        if (current == null)
            throw new Exception("Missing tactic");
        if (++actions > 56)
            throw new Exception("No convergence");
        state = string.Join(" ", current.Select((a, i) => ids[i] + "/" + string.Join("/", a)));
        // IP drops on occupied slots swap players, not selection indices.
        // Move through an empty slot when resolving a permutation. No intermediate
        // tactic is measured. OOP occupied drops exchange the links directly.
        for (int i = 1; i < 11; i++)
            if (current[i][0] != goal[i][0] && !current.Any(a => a[0] == goal[i][0]))
            {
                Move(0, current[i][0], goal[i][0]);
                return;
            }

        for (int i = 1; i < 11; i++)
            if (current[i][0] != goal[i][0])
            {
                var free = Enumerable.Range(2, 23).Select(k => (ulong)FMPositionHelper.PosIDToPosMask((FMPositionHelper.PositionID)k)).First(p => !current.Any(a => a[0] == p));
                var other = current.Single(r => r[0] == goal[i][0]);
                Move(0, other[0], free);
                return;
            }

        if (linked)
        {
            foreach (var v in goal)
            {
                var row = current.Single(a => a[0] == v[0]);
                if (row[2] != v[2] && !current.Any(a => a[2] == v[2]))
                {
                    Move(2, row[2], v[2]);
                    return;
                }
            }
        }

        if (linked)
            foreach (var v in goal)
            {
                var row = current.Single(a => a[0] == v[0]);
                if (row[2] != v[2])
                {
                    Move(2, row[2], v[2]);
                    return;
                }
            }

        foreach (int s in linked ? new[]
        {
            0,
            2
        }

        : new[]
        {
            0
        }

        )
            foreach (var v in goal)
            {
                slot = Array.FindIndex(current, a => a[s] == v[s]);
                if (v[s + 1] == 0 || current[slot][s + 1] == v[s + 1])
                    continue;
                ip = s == 0;
                mask = (int)v[s];
                role = v[s + 1];
                available = null;
                Fetch("PositionAvailableRoles", value =>
                {
                    var options = value.Get().TryCast<Values>();
                    available = Enumerable.Range(0, options.Count).Select(i => ulong.Parse(options[i].AsString())).ToArray();
                }, ip, slot);
                Wait("open");
                return;
            }

        Print("BOUND " + tag + " " + round + " " + state);
        bool diagnostics = File.Exists(Dir + "diagnose");
        if (diagnostics)
            LogContext();
        Capture();
        Wait("verify", diagnostics ? 3f : .18f);
    }

    // Optional context trace. Compare an immediate projection to a delayed
    // one. The offline validator still requires agreement for every reading.
    static void LogContext()
    {
        string label = tag + "\t" + round + "\t";
        void Trace(string field, string value) =>
            File.AppendAllText(Dir + "context.tsv", label + field + "\t" + value + "\n");
        Trace("Clock", Time.realtimeSinceStartup.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Trace("Size", Screen.width + "x" + Screen.height + " " + length + "x75");
        foreach (var key in new[] { "Mentality", "MentalityString", "TacticalStyle", "TacticWidth",
                     "TacticalIntensity", "TacticalPositionsCombined" })
            Fetch(key, value => Trace(key, Describe(value)));
        // Some builds return no callback at all for a UI-only binding.
        // Label the optional traces with their request round before dispatch.
        foreach (var key in new[] { "InPossessionInstructionList", "OutOfPossessionInstructionList",
                     "BaselineTeamInstructions", "TacticActiveTweaks" })
            Fetch(key, value => Trace(key, Describe(value)), optional: true);
        foreach (var attack in new[] { true, false })
            Fetch("TacticTeamInstructionsForPossession",
                value => Trace("Instructions-" + attack, Describe(value)), attack, optional: true);
        if (!File.Exists(Dir+"experiment")) return;
        foreach (int id in ids)
        {
            Action<Bindings.Key,TypedValue> callback = (_,value) =>
                File.AppendAllText(Dir+"traits.tsv",label+id+"\t"+Describe(value)+"\n");
            BindingUtils.BuildRequest(tree,TypedValue.CreateFromBoxed(new PersonReference(id)))
                .BindOneShot(Span("PlayerTraits"),PanelManager.Instance,callback);
        }
    }

    static float length = 100.58f;
    static void Capture()
    {
        var stamp = tag + "\t" + round + "\t" + state;
        bool reverse = round == 1 && File.Exists(Dir+"experiment");
        var axis = reverse ? new[] {66,0,-66} : new[] {-66,0,66};
        foreach (bool a in full ? new[] { !reverse, reverse } : new[] { true })
            foreach (int x in axis)
                foreach (int y in axis)
                {
                    Fetch("ProjectedTacticalPositions", v =>
                    {
                        var d = v.Get().TryCast<DynamicReference>();
                        var list = Get(d, "ProjectedPlayerPositions").Get().TryCast<Values>();
                        var line = stamp + "\t" + a + "\t" + x + "\t" + y + "\t" + Field(d, "BallPositionX") + "\t" + Field(d, "BallPositionY");
                        for (int j = 0; j < list.Count; j++)
                        {
                            var r = list[j].Get().TryCast<DynamicReference>();
                            line += "\t" + string.Join("/", Field(r, "TeamSelectionIndex"), Get(r, "Player").Get().TryCast<PersonReference>().Index, Field(r, "IsOpponent"), Field(r, "Position"), Field(r, "Role"), Field(r, "GraphPointX"), Field(r, "GraphPointY"));
                        }

                        File.AppendAllText(Dir + "samples", line + "\n");
                    }, a, null, x, y);
                }
    }

    static void Step()
    {
        if (task == null || pending > 0)
            return;
        try
        {
            if (planner == null || !planner.IsVisible || File.Exists(Dir + "pause"))
                return;
            switch (task)
            {
                case "read":
                    Read();
                    break;
                case "plan":
                    Plan();
                    break;
                case "drop":
                    if (!Finish(ip, target))
                        throw new Exception("Drag target " + target);
                    Wait("read", .040f);
                    break;
                case "exchange":
                    if (!Finish(true,target))throw new Exception("Cannot finish exchange");
                    Wait("recover",.35f);
                    break;
                case "open":
                    if (available == null || !available.Contains(role))
                        throw new Exception("Unavailable role " + mask + " " + role);
                    if (!Open(ip, mask))
                        throw new Exception("Missing role control");
                    failed = 0;
                    Wait("choose", .06f);
                    break;
                case "choose":
                {
                    var panel = Card();
                    var opts = panel == null ? Array.Empty<SIRadioButton>() : Contents(panel).Select(x => x.TryCast<SIRadioButton>()).Where(x => x != null).ToArray();
                    if (opts.Length != available.Length)
                    {
                        if (++failed < 10)
                            break;
                        throw new Exception("Role count " + opts.Length + " vs " + available.Length);
                    }

                    var selected = Array.FindIndex(opts, x => x.value);
                    var index = Array.IndexOf(available, role);
                    string Label(SIRadioButton o) => Contents(o).Select(x => x.TryCast<TextElement>()?.text).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
                    var expected = PreparationRole.Find(ip, role.ToString()).Name;
                    int exact = Array.FindIndex(opts, x => Label(x) == expected);
                    if (exact >= 0)
                        index = exact;
                    else if (selected < 0 || available[selected] != current[slot][ip ? 1 : 3])
                        throw new Exception("Role order " + expected + " " + string.Join(",", opts.Select(Label)));
                    Print($"PICK {ip} {mask} {role} {expected} {Label(opts[index])}");
                    opts[index].OnClickedOrSubmitted();
                    Wait("close", .035f);
                    break;
                }

                case "close":
                    if (Card()is { } c)
                        Close(c);
                    Wait("read", .040f);
                    break;
                case "verify":
                    if (++round < 2)
                        Read();
                    else
                    {
                        Print("CAPTURED " + tag);
                        Next();
                    }

                    break;
                case "recover":
                    Next();
                    break;
            }
        }
        catch (Exception ex)
        {
            Print("REJECT " + tag + " " + ex.Message);
            if (Drag.IsDragging)
                Drag.CancelDrag();
            if (Card()is { } c)
                Close(c);
            Wait("recover", .35f);
        }
    }
}
