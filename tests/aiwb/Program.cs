using System.Reflection;
using System.Runtime.Loader;
using AdvancedInvertedWingBack;
using FM.UI;
using static FM.UI.PlayerInstruction;
using Slot = PlayingDataFlags.PositionMask;
using Action = AdvancedInvertedWingBack.Action;
using Phase = FM.UI.TeamInstructionPhaseID;

// Read only enum metadata. Do not load game code into a running client.
var interop = Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
    .Single(a => a.Key == "Interop").Value!;
AssemblyLoadContext.Default.Resolving += (context, name) => name.Name switch
{
    "FM.UI" or "Il2Cppmscorlib" => context.LoadFromAssemblyPath(Path.GetFullPath(Path.Combine(interop, name.Name + ".dll"))),
    "Il2CppInterop.Runtime" => context.LoadFromAssemblyPath(Path.GetFullPath(Path.Combine(interop, "../core/Il2CppInterop.Runtime.dll"))),
    _ => null
};
if (args is ["--bridge", var library]) BridgeTest.Run(interop, library);
else if (args is ["--progression"]) ProgressionChecks.NativeSweep();
else if (args is ["--fm27-attributes"])
{
    Console.WriteLine(Convert.ToHexString(Fm27Attributes.CreateHighlightRecord()));
    Console.WriteLine(Convert.ToHexString(Fm27Attributes.CreateScoringInput()));
}
else if (args is ["--fm27-training"])
{
    Console.WriteLine(string.Join(" ", Role.Attributes.Where(a => a.Train).Select(a => a.Fm27Id).OrderBy(id => id)));
}
else if (args is ["--fm27-instructions"])
{
    Checks.ExportInstructions();
}
else if (args is ["--fm27-trial"])
{
    Checks.ExportTrial();
}
else
    Checks.Run();

static class Checks
{
    static int count;
    public static void ExportTrial()
    {
        foreach (var slot in Enum.GetValues<Slot>().Where(s => Role.Available(s, true)))
        {
            ulong choices = 0;
            foreach (var pi in Enum.GetValues<PlayerInstruction>())
                if (Fm27TrialRole.AcceptsInstruction(slot, Fm27TrialRole.Key, pi)) choices |= 1UL << (int)pi;
            Console.WriteLine($"{(uint)slot} {choices}");
        }
        for (ushort i = 0; i < 64; ++i)
            if (Fm27TrialRole.TryEncode(Fm27TrialRole.Key, i, out ushort word) &&
                Fm27TrialRole.TryDecode(word, out ulong role))
                Console.WriteLine($"{i} {word} {role}");
    }

    public static void ExportInstructions()
    {
        foreach (var slot in new[] { Slot.DefenderLeft, Slot.DefenderRight, Slot.WingBackLeft, Slot.WingBackRight })
        foreach (var flags in InstructionSets())
        {
            var runner = Runner.FromTactic(slot, 105, 68, flags);
            int side = slot is Slot.DefenderLeft or Slot.WingBackLeft ? -1 : 1;
            var delivery = Sample(side) with { DeliveryReady = true, Ball = new(side * 29, 39) };
            var cutback = runner.InPossessionFor(runner.Step(delivery));
            var far = runner.InPossessionFor(runner.Step(delivery with { Seconds = 1, Ball = new(-side * 29, 39) }));
            var reset = runner.InPossessionFor(runner.Step(Sample(side) with { Seconds = 2 }));
            Console.WriteLine($"{(int)slot} {flags} {runner.InPossessionInstructions} " +
                $"{runner.OutOfPossessionFor(0)} {cutback} {far} {reset}");
        }
    }

    public static IEnumerable<ulong> InstructionSets()
    {
        var optional = Role.Instructions.Where(pair => pair.Value.State is
            InstructionState.OptionalOff or InstructionState.OptionalNeutral).Select(pair => pair.Key).ToArray();
        for (int n = 0; n < 1 << optional.Length; ++n)
        {
            var choices = optional.Where((_, i) => (n & (1 << i)) != 0).ToArray();
            yield return new Runner(Slot.DefenderLeft, 105, 68, choices).TacticInstructions;
        }
    }
    static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception(name);
        count++;
    }

    static void Reject(System.Action call)
    {
        try { call(); }
        catch (ArgumentException) { count++; return; }
        throw new Exception("Invalid input accepted");
    }

    public static void Run()
    {
        var slots = new[] { Slot.DefenderLeft, Slot.DefenderRight, Slot.WingBackLeft, Slot.WingBackRight };
        Check(Enum.GetValues<Slot>().Where(s => Role.Available(s, true)).ToHashSet().SetEquals(slots), "IP slots");
        Check(!Enum.GetValues<Slot>().Any(s => Role.Available(s, false)), "No OOP assignment");
        Reject(() => new Runner(Slot.DefenderRight | Slot.DefenderLeft, 105, 68));
        Reject(() => new Runner(Slot.MidfielderCentre, 105, 68));
        Check(Role.DefensiveRole(null) == OutOfPossessionRole.OPFullBack &&
              Role.DefensiveRole(OutOfPossessionRole.OPNoRole) == OutOfPossessionRole.OPFullBack &&
              Role.DefensiveRole(OutOfPossessionRole.OPHoldingWingBack) == OutOfPossessionRole.OPHoldingWingBack, "OOP");
        Check(Role.Code == "AIWB" && Role.Name == "Advanced Inverted Wing-Back", "Identity");
        Check(Role.Description.StartsWith("Starts in the defensive line") &&
              Role.Description.EndsWith("counter-pressing immediately on turnovers."), "Tooltip");
        Profile();
        TrialRole();
        MenuChecks.Run(Check);
        SpacingChecks.Run(Check);
        RotationChecks.Run(Check);
        PlayChecks.Run(Check);
        ProgressionChecks.Run(Check);
        Readback();
        foreach (Slot slot in slots)
        {
            int side = slot is Slot.DefenderLeft or Slot.WingBackLeft ? -1 : 1;
            Attack(slot, side);
            Turnover(slot, side);
        }
        Recordings();
        Console.WriteLine($"PASS {count} AIWB rule and mapping checks. No game launched.");
    }

    static void Readback()
    {
        Check(AiwbTrace.ReadbackState.MatchesNode("GameStateCache(1)", "GameStateCache") &&
              AiwbTrace.ReadbackState.MatchesNode("GameStateCache", "GameStateCache") &&
              !AiwbTrace.ReadbackState.MatchesNode("MainTeamOther", "MainTeam") &&
              !AiwbTrace.ReadbackState.MatchesNode(null, "GameStateCache"), "Scoped game state lookup");
        var state = new AiwbTrace.ReadbackState();
        var rows = new uint[] { 1, 4, 8, 16, 16 | (1 << 20), 128, 256, 512, 1024, 8192, 16384 }
            .Select((slot, i) => (Index: i, Slot: slot, Role: i == 1 ? 1UL << 55 : 4UL)).ToArray();
        Check(!state.Due(0, 0, out _), "Readback idle");
        Check(!state.Due(1, 0, out _), "Allow native tactic to settle");
        Check(state.Due(1, .3f, out int first), "First planner read");
        Check(!state.Due(1, .4f, out _), "No duplicate pending read");
        Check(state.Reply(1, first, .5f, 12, rows) == null, "One read insufficient");
        Check(!state.Due(1, .6f, out _), "Independent repeat");
        Check(state.Due(1, 1, out int second), "Repeat planner read");
        Check(state.Reply(1, first, 1, 12, rows) == null, "Stale first reply");
        Check(state.Reply(1, second, 1, 12, Enumerable.Reverse(rows).ToArray()) ==
              "slot=4 IP=36028797018963968, slot=8 IP=4", "Exact unsigned IP masks");
        Check(!state.Due(1, 2, out _), "Readback complete");
        state.Due(2, 3, out _);
        state.Due(2, 4, out int stale);
        Check(state.Reply(3, stale, 4, 12, rows) == null, "New selection invalidates old read");
        state.Due(3, 4, out _);
        state.Due(3, 5, out int pending);
        Check(state.Reply(3, pending, 5, 12, rows[..10]) == "incomplete tactic", "Missing row");
        state.Due(4, 6, out _);
        state.Due(4, 7, out pending);
        state.Reply(4, pending, 7, 12, rows);
        state.Due(4, 8, out pending);
        rows[1].Role = 1UL << 44;
        Check(state.Reply(4, pending, 8, 12, rows) == "tactic changed between reads", "Disputed role");
        state.Due(5, 9, out _);
        state.Due(5, 10, out pending);
        Check(state.Reply(5, pending, 15, 12, rows) == null, "Expired read");
        state.Due(6, 16, out _);
        state.Due(6, 17, out pending);
        rows[1] = rows[2];
        Check(state.Reply(6, pending, 17, 12, rows) == "incomplete tactic", "Duplicate slot");
        Check(!state.Due(129, 20, out _), "Readback cap");
    }

    static void TrialRole()
    {
        foreach (var slot in new[] { Slot.DefenderLeft, Slot.DefenderRight, Slot.WingBackLeft, Slot.WingBackRight })
        {
            var side = slot is Slot.DefenderLeft or Slot.WingBackLeft ? Slot.LeftSidedPosition : Slot.RightSidedPosition;
            var other = side == Slot.LeftSidedPosition ? Slot.RightSidedPosition : Slot.LeftSidedPosition;
            var pivot = side | Slot.DefensiveMidfielderCentre;
            Slot At(float depth, float length = 52.5f) => Fm27TrialRole.Advance(slot, pivot, depth, length);
            Check(At(-17.501f) == pivot && At(-17.5f) == At(0), "No early CM assignment");
            Check(At(0) == (side | Slot.MidfielderCentre) && At(17.49f) == At(0), "Inside progression");
            Check(At(17.5f) == (side | Slot.AttackingMidfielderCentre) && At(35) == At(17.5f), "Pocket");
            Check(At(19, 60) == At(0) && At(20, 60) == At(35), "Pitch length");
            Check(At(53) == pivot && At(float.NaN) == pivot && At(0, 0) == pivot, "Invalid geometry");
            foreach (var original in new[] { Slot.None, other | Slot.DefensiveMidfielderCentre, slot })
                Check(Fm27TrialRole.Advance(slot, original, 40, 52.5f) == original, "Respect native hold or rotation");
            Check(Fm27TrialRole.Advance(Slot.DefenderCentre, pivot, 40, 52.5f) == pivot, "Excluded position");
        }
        int recognized = 0;
        for (int i = 0; i <= ushort.MaxValue; i++)
        {
            var original = (ushort)i;
            bool eligible = (i & 8192) == 0 && (i & 63) is 51 or 55 or 56 or 60;
            bool changed = Fm27TrialRole.TryEncode(Fm27TrialRole.Key, original, out var encoded);
            if (eligible != changed || (!changed && original != encoded) ||
                (changed && ((encoded ^ original) & 0xe03f) != 0))
                throw new Exception($"Corrupt trial field {i}");
            if (changed && (!Fm27TrialRole.TryDecode(encoded, out ulong key) || key != Fm27TrialRole.Key))
                throw new Exception($"Trial key lost {i}");
            if (Fm27TrialRole.TryDecode(original, out _)) recognized++;
            if (Fm27TrialRole.TryEncode(Fm27TrialRole.Key | 4, original, out _))
                throw new Exception("Mixed role accepted");
        }
        Check(recognized == 16, "All 65536 compact records, four IP slots and four metadata combinations");
        Check(!Fm27TrialRole.AcceptsInstruction(Slot.DefenderLeft, 4, PI_MOVE_INTO_CHANNELS) &&
              !Fm27TrialRole.AcceptsInstruction(Slot.DefenderCentre, Fm27TrialRole.Key, PI_MOVE_INTO_CHANNELS),
              "Require exact trial key and eligible slot");
    }

    static void Profile()
    {
        var runner = new Runner(Slot.WingBackRight, 105, 68);
        var sets = InstructionSets().ToArray();
        Check(sets.Distinct().Count() == 64 && sets[0] == (1UL << 16 | 1UL << 22 | 1UL << 27),
            "64 combinations of optional instructions");
        foreach (ulong flags in sets)
        {
            var restored = Runner.FromTactic(Slot.WingBackRight, 105, 68, flags);
            Check(restored.TacticInstructions == flags, "Restore all AIWB options");
            const ulong defensive = 1UL << 29 | 1UL << 31;
            Check(restored.InPossessionInstructions == (flags & ~defensive) &&
                restored.OutOfPossessionFor(0) == (flags & defensive), "Separate IP and OOP");
            const ulong original = 1UL << 30 | 1UL << 32 | 1UL << 33;
            var expected = (flags & defensive) | (original & ~((flags & defensive) << 1));
            Check(restored.OutOfPossessionFor(original) == expected &&
                restored.OutOfPossessionFor(expected) == expected, "Preserve OOP marking and neutral groups");
        }
        foreach (int invalid in new[] { 0, 8, 16, 22, 25, 27, 37, 38, 40, 42, 63 })
            Reject(() => Runner.FromTactic(Slot.WingBackRight, 105, 68, sets[0] ^ (1UL << invalid)));
        Check(!runner.Enabled(PI_NONE) && !runner.Enabled(PI_PLAY_NARROW), "Unmapped instructions stay off");
        Reject(() => new Runner(Slot.WingBackRight, 105, 68, PI_PLAY_NARROW));
        Reject(() => new Runner(Slot.WingBackRight, 105, 68, PI_SHOOT_MORE, PI_SHOOT_MORE));
        var all = new Runner(Slot.WingBackRight, 105, 68, PI_TAKE_MORE_RISKS, PI_CROSS_FROM_DEEP,
            PI_HIGHER_PRESSING_INTENSITY, PI_GET_STUCK_IN, PI_ROAM_FROM_POSITION, PI_SHOOT_MORE);
        // Group and option pairs read from PlayerInstructionEntry on 27.2.1.2536568.
        var pairs = new (int group, int option)[] { (0,27), (1,16), (3,22), (4,24), (6,18), (8,3), (10,7), (11,29), (13,31) };
        Check(all.Selected.Select(p => ((int)p.Key, (int)p.Value)).ToHashSet().SetEquals(pairs), "Unique FM instruction groups");
        Check(runner.Selected.Count == 3 && runner.Selected[PlayerInstructionGrouping.AttackingWidth] == PI_MOVE_INTO_CHANNELS &&
              runner.Selected[PlayerInstructionGrouping.DribblingDirection] == PI_CUT_INSIDE_WITH_BALL, "Native defaults");
        void Instructions(InstructionState state, params PlayerInstruction[] group)
        {
            Check(Role.Instructions.Where(k => k.Value.State == state).Select(k => k.Key).ToHashSet().SetEquals(group), state.ToString());
            foreach (var instruction in group)
            {
                Check(Enum.IsDefined(instruction), instruction.ToString());
                Check(runner.Enabled(instruction) == (state == InstructionState.LockedOn), "Default");
                if (state is InstructionState.LockedOn or InstructionState.Disabled)
                    Reject(() => new Runner(Slot.WingBackRight, 105, 68, instruction));
                else Check(new Runner(Slot.WingBackRight, 105, 68, instruction).Enabled(instruction), "Toggle");
            }
        }
        Instructions(InstructionState.LockedOn, PI_GET_FORWARD_OFTEN, PI_CUT_INSIDE_WITH_BALL, PI_MOVE_INTO_CHANNELS);
        Instructions(InstructionState.Disabled, PI_STAY_WIDER, PI_CROSS_FROM_BYLINE);
        Instructions(InstructionState.OptionalNeutral, PI_TAKE_MORE_RISKS, PI_CROSS_FROM_DEEP, PI_HIGHER_PRESSING_INTENSITY, PI_GET_STUCK_IN);
        Instructions(InstructionState.OptionalOff, PI_ROAM_FROM_POSITION, PI_SHOOT_MORE);
        Check(Role.Attributes.Select(a => a.Name).Distinct().Count() == 21 && Role.Attributes.Count == 21, "Unique attributes");
        var record = Fm27Attributes.CreateHighlightRecord();
        Check(record.Length == 142 && record[139..].SequenceEqual(new byte[] { 7, 15, 15 }), "FM27 tier limits");
        Check(record[69..84].SequenceEqual(new byte[] {
            21, 32, 33, 44, 49, 52, 53, 16, 22, 24, 25, 35, 37, 43, 67
        }) && record[84..139].All(x => x == 0), "FM27 sorted attribute list");
        Check(record[..69].Count(x => x == 255) == 54 && Role.Attributes.All(a =>
            record[a.Fm27Id] == (a.Weight == 1 ? 255 : 3 - a.Weight)), "FM27 inverse index");
        var scoring = Fm27Attributes.CreateScoringInput();
        Check(scoring.Length == 142 && scoring[138..].SequenceEqual(new byte[] { 0, 43, 43, 43 }) &&
              scoring[112..138].All(x => x == 0), "FM27 single positive scoring group");
        Check(Role.Attributes.All(a => scoring[69..112].Count(id => id == a.Fm27Id) == a.Weight),
              "FM27 positive weights");
        Check(Role.Attributes.Where(a => a.Train).Select(a => a.Fm27Id).ToHashSet().SetEquals(
            new byte[] { 52, 49, 53, 61, 21, 33, 32, 44, 35, 25, 22, 37, 16, 15, 24 }), "FM27 training IDs");
        void Weights(int weight, string names) =>
            Check(Role.Attributes.Where(a => a.Weight == weight).Select(a => a.Name).ToHashSet().SetEquals(names.Split(',')), $"Weight {weight}");
        Weights(3, "Stamina,Work Rate,Off the Ball,Decisions,Anticipation,Acceleration,Pace");
        Weights(2, "Passing,First Touch,Composure,Positioning,Teamwork,Tackling,Dribbling,Vision");
        Weights(1, "Crossing,Technique,Finishing,Balance,Strength,Agility");
        Check(Role.Attributes.Where(a => a.Train).Select(a => a.Name).ToHashSet().SetEquals(
            "Stamina,Acceleration,Pace,Agility,Off the Ball,Decisions,Anticipation,Work Rate,Positioning,Vision,Passing,First Touch,Dribbling,Crossing,Tackling".Split(',')), "Individual training");
        Check(Role.ComplementaryTraits.ToHashSet().SetEquals(new[] { "Gets Forward Whenever Possible",
            "Arrives Late In Opposition Area", "Moves Into Channels", "Plays One-Twos", "Dictates Tempo" }), "Complementary traits");
        Check(Role.ConflictingTraits.ToHashSet().SetEquals(new[] { "Stays Back At All Times", "Hugs Line" }), "Conflicts");
    }

    static Frame Sample(int side) => new(0, true, new(side * 14, 34), new(0, 0), new(side * 27, -26), new(side * 23, -27), 3)
        { Winger = new(side * 29, 24) };

    static void Attack(Slot slot, int side)
    {
        var runner = new Runner(slot, 105, 68);
        var f = Sample(side);
        var own = f with { Ball = new(0, -17.501), Passes = 12, PastFirstPress = true };
        var phased = new Runner(slot, 105, 68);
        Reject(() => phased.Step(f with { Seconds = 10 }, Phase.Invalid));
        Reject(() => phased.Step(f, Phase.LowBlock));
        Reject(() => phased.Step(f with { InPossession = false }, Phase.BuildUp));
        Check(phased.Step(f, Phase.BuildUp).Movement == Movement.HoldWidth &&
              phased.Step(f, Phase.Progression).Movement == Movement.Underlap &&
              phased.Step(f, Phase.FinalThird).Movement == Movement.OfferInPocket &&
              phased.Step(f, Phase.BuildUp).Movement == Movement.HoldWidth, "Explicit phases at fixed ball depth");
        phased.Step(f with { InPossession = false }, Phase.MidBlock);
        Check(phased.Step(f, Phase.Progression).Movement == Movement.HoldWidth &&
              phased.Step(f with { Passes = 1, PastFirstPress = true }, Phase.Progression).Movement == Movement.Underlap,
              "Explicit phase respects regain hold");
        var build = runner.Step(own);
        Check(build.Movement == Movement.HoldWidth && build.Target == own.BuildUp &&
            build.Options == (Action.SafePass | Action.Carry), "No early inversion");
        Check(runner.Step(own with { Pressured = true }).Options == Action.SafePass, "Safe outlet");
        var underlap = runner.Step(f with { Ball = new(0, -17.5) });
        Check(underlap.Movement == Movement.Underlap && underlap.Target.Depth > f.PivotDepth &&
            underlap.Target.Across * side is > 6.8 and < 20.4, "Invert at boundary");
        Check(underlap.Options == (Action.ReceiveHalfTurn | Action.ThirdManPass | Action.WallPass | Action.Carry | Action.CutInside), "Link play");
        Check(runner.Step(f with { Ball = new(0, 17.499) }).Movement == Movement.Underlap, "Middle third");
        var final = f with { Ball = new(0, 17.5) };
        var pocket = runner.Step(final);
        var preview = runner.Preview(f.BuildUp, f.PivotDepth);
        Check(preview == new PhaseTargets(build.Target, underlap.Target, pocket.Target), "Three phase preview");
        Reject(() => runner.Preview(new(-side * 25, -30), 0));
        Reject(() => runner.Preview(f.BuildUp, double.NaN));
        Check(pocket.Movement == Movement.OfferInPocket && pocket.Target.Depth > underlap.Target.Depth &&
            pocket.Target.Across == underlap.Target.Across && pocket.Target.Depth <= 36, "Pocket");
        Check(pocket.Options == (Action.EarlyCross | Action.LowCross | Action.WallPass | Action.Cutback | Action.ThroughBall), "Creator");
        var wide = final with { DeliveryReady = true, Ball = new(side * 29, 39) };
        Check(runner.Step(wide with { Player = f.BuildUp }).Movement == Movement.OfferInPocket, "Arrive from deep");
        Check(runner.Step(wide with { DeliveryReady = false }).Movement == Movement.OfferInPocket, "Wait for delivery");
        Check(runner.Step(wide with { OnBall = true }).Movement == Movement.OfferInPocket, "No run while carrying");
        var cutback = runner.Step(wide);
        Check(runner.InPossessionFor(cutback) == (runner.TacticInstructions | 1UL << 42 |
            1UL << (side < 0 ? 37 : 38)), "Transient cutback flags");
        Check(pocket.BoxSide == PI_NONE && pocket.BoxDepth == PI_NONE, "No permanent run instruction");
        Check(cutback.BoxDepth == PI_ATTACK_BACK_ZONE &&
              cutback.BoxSide == (side < 0 ? PI_ATTACK_BOX_SIDE_LEFT : PI_ATTACK_BOX_SIDE_RIGHT), "Late cutback choice");
        Check(cutback.Movement == Movement.CutbackRun && cutback.Target.Depth > 36 && cutback.Target.Across * side > 0, "Cutback lane");
        Check(runner.Step(wide with { Player = cutback.Target }).Movement == Movement.OfferInPocket, "Leave box");
        Check(runner.Step(wide).Movement == Movement.OfferInPocket, "No repeat run from one delivery");
        runner.Step(f);
        var far = wide with { Ball = new(-side * 27, 36), OppositeBackHigh = true };
        Check(runner.Step(far).Movement == Movement.OfferInPocket, "Delay");
        Check(runner.Step(far with { Seconds = .99 }).Movement == Movement.OfferInPocket, "Maintain delay");
        var late = runner.Step(far with { Seconds = 1 });
        Check(runner.InPossessionFor(late) == (runner.TacticInstructions | 1UL << 42 | 1UL << 40) &&
            runner.InPossessionFor(pocket) == runner.TacticInstructions &&
            runner.TacticInstructions == (1UL << 16 | 1UL << 22 | 1UL << 27), "Clear transient box flags");
        Check(late.BoxDepth == PI_ATTACK_BACK_ZONE && late.BoxSide == PI_ATTACK_BOX_SIDE_FAR_POST, "Late far post choice");
        Check(late.Movement == Movement.FarPostRun && late.Target == new Point(3.66 * side, 47), "Back post");
        Check(new Runner(slot, 105, 68).Step(far with { Mentality = TacticMentalities.Attacking }).Movement == Movement.FarPostRun, "Attacking mentality");
        Check(new Runner(slot, 105, 68).Step(far with { Mentality = TacticMentalities.Positive }).Movement == Movement.OfferInPocket, "Positive mentality");
        Check(new Runner(slot, 105, 68).Step(far with { BackThree = true }).Movement == Movement.FarPostRun, "Cover");
        runner = new Runner(slot, 105, 68);
        var inside = wide with { Winger = new(side * 12, 26), WingerRole = InPossessionRole.InsideForward };
        Check(runner.Step(inside).Movement == Movement.WaitBehindWinger, "Yield");
        Check(runner.Step(inside with { WideSupportNeeded = true }).Movement == Movement.SupportWide, "Width exception");
        Check(runner.Step(inside with { WideSupportNeeded = true, WingerRole = InPossessionRole.InsideWinger }).Movement == Movement.SupportWide, "Inside winger");
        Check(runner.Step(inside with { WideSupportNeeded = true, WingerRole = InPossessionRole.Winger }).Movement == Movement.WaitBehindWinger, "No overlap for winger");
        Check(runner.Step(inside with { WideSupportNeeded = true, Winger = new(side * 28, 23) }).Movement == Movement.CutbackRun, "Exit wide support");
        Check(runner.Step(f with { WideSupportNeeded = true }).Movement == Movement.Underlap, "No default overlap");
        Check(runner.Step(f with { LaneBlocked = true }).Movement == Movement.WaitBehindWinger, "Blocked lane");
        Check(runner.Step(wide with { Midfielder = new(side * 12, 35) }).Movement == Movement.Recycle, "Stagger");
        Check(runner.Step(final with { Midfielder = new(side * 12, 3) }).Movement == Movement.OfferInPocket, "Vacated pocket");
        var custom = new Runner(slot, 105, 68, PI_ROAM_FROM_POSITION, PI_SHOOT_MORE, PI_TAKE_MORE_RISKS, PI_CROSS_FROM_DEEP);
        Check(custom.Step(f).Options.HasFlag(Action.EarlyCross | Action.ThroughBall), "Progressive options");
        var roaming = custom.Step(final);
        Check(roaming.Options.HasFlag(Action.ShootMore) && roaming.Target.Across != pocket.Target.Across, "Shoot and roam");
        Reject(() => runner.Step(f with { Seconds = double.NaN }));
        Reject(() => runner.Step(f with { Ball = new(0, double.NaN) }));
        Reject(() => new Runner(slot, 0, 68));
    }

    static void Turnover(Slot slot, int side)
    {
        var f = Sample(side);
        var loss = f with { Seconds = 1, InPossession = false, Ball = new(side * 14, 21.5) };
        var runner = new Runner(slot, 105, 68);
        runner.Step(f);
        var press = runner.Step(loss);
        runner.Preview(f.BuildUp, f.PivotDepth);
        Check(press.Movement == Movement.CounterPress && Math.Abs(press.Target.Across) < Math.Abs(loss.Ball.Across), "Press within 12.5m");
        Check(runner.Step(loss with { Seconds = 3.99 }).Movement == Movement.CounterPress, "Press for 3s");
        var recover = runner.Step(loss with { Seconds = 4 });
        Check(recover.Movement == Movement.RecoverDiagonally && recover.Target == f.DefensiveSlot, "Recover to OOP");
        Check(runner.Step(loss with { Seconds = 5, Player = f.DefensiveSlot }).Movement == Movement.FollowDefensiveShape, "Settle");
        var regain = f with { Seconds = 6, Ball = new(0, 34) };
        Check(runner.Step(regain).Movement == Movement.HoldWidth, "Hold on regain");
        Check(runner.Step(regain with { Passes = 1 }).Movement == Movement.HoldWidth, "Unstable pass");
        Check(runner.Step(regain with { Passes = 2, PastFirstPress = true }).Movement == Movement.OfferInPocket, "Stable regain");
        Reject(() => runner.Step(loss));
        runner = new Runner(slot, 105, 68);
        Check(runner.Step(loss).Movement == Movement.FollowDefensiveShape, "No loss on first OOP frame");
        Check(runner.Step(f with { Seconds = 2, Passes = 1, PastFirstPress = true }).Movement == Movement.Underlap, "One stable pass");
        runner.Step(loss with { Seconds = 3 });
        Check(runner.Step(loss with { Seconds = 3.1, PressBypassedOrSwitched = true }).Movement == Movement.RecoverDiagonally, "Bypass");
        Check(runner.Step(loss with { Seconds = 3.2 }).Movement == Movement.RecoverDiagonally, "Press cannot restart");
        runner = new Runner(slot, 105, 68);
        runner.Step(f);
        Check(runner.Step(loss with { Ball = new(side * 14, 21.49) }).Movement == Movement.RecoverDiagonally, "Outside radius");
        var aggressive = new Runner(slot, 105, 68, PI_HIGHER_PRESSING_INTENSITY, PI_GET_STUCK_IN);
        aggressive.Step(f);
        var first = aggressive.Step(loss);
        Check(first.Movement == Movement.CounterPress && first.Options == (Action.CloseDownMore | Action.TackleHarder), "Press and tackle instructions");
        Check(aggressive.Step(loss with { Seconds = 1.1, Ball = new(-side * 30, 30) }).Movement == Movement.RecoverDiagonally, "Switch of play");
        Check(aggressive.Step(f with { Seconds = 1.2, PastFirstPress = true }).Movement == Movement.HoldWidth, "Second-ball regain");
        Check(aggressive.Step(loss with { Seconds = 1.3 }).Movement == Movement.CounterPress, "Fresh loss");
    }

    static void Recordings()
    {
        var tracks = new List<Point[]>();
        int samples = 0;
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("PreparationZones.tsv")!;
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is string line)
        {
            var row = line.Split('\t');
            if (row[0] == "XY")
            {
                tracks.Add(row.Skip(1).Select(p => p.Split(',')).Select(pair => new Point(
                    double.Parse(pair[0], System.Globalization.CultureInfo.InvariantCulture),
                    double.Parse(pair[1], System.Globalization.CultureInfo.InvariantCulture))).ToArray());
                continue;
            }
            if (row[0] != "IP") continue;
            var labels = row[1].Split(' ');
            ProgressionChecks.Board(Check, tracks, labels, row);
            for (int i = 0; i < 11; i++)
            {
                if (!labels[i].EndsWith("/IWB")) continue;
                var slot = labels[i].Split('/')[0] switch
                {
                    "DL" => Slot.DefenderLeft, "DR" => Slot.DefenderRight,
                    "WBL" => Slot.WingBackLeft, "WBR" => Slot.WingBackRight,
                    _ => throw new Exception(labels[i])
                };
                var track = tracks[int.Parse(row[i + 2])];
                var runner = new Runner(slot, 100.58, 75);
                for (int lane = 0; lane < 3; lane++)
                {
                    double across = (lane - 1) * 75 * .33;
                    var anchor = track[lane];
                    var frame = new Frame(0, true, anchor, new(across, -33.1914), anchor, anchor, 0);
                    var preview = runner.Preview(anchor, 0);
                    var build = runner.Step(frame);
                    var middle = runner.Step(frame with { Ball = new(across, 0) });
                    var high = runner.Step(frame with { Ball = new(across, 33.1914) });
                    Check(build.Target == anchor, "Recorded wide anchor");
                    var settled = runner.Step(frame with { Player = preview.Progression, Ball = new(across, 0) });
                    Check(preview == new PhaseTargets(build.Target, settled.Target, high.Target), "All nine visualiser zones");
                    Check(middle.Target.Depth == settled.Target.Depth && Math.Abs(middle.Target.Across) >= 11.25 &&
                        Math.Abs(middle.Target.Across) <= Math.Abs(settled.Target.Across), "Initial diagonal stays inside");
                    const ulong key = Fm27TrialRole.Key;
                    Check(!AiwbTrace.PreviewTarget.TryGet(key, slot, false, 75, 100.58, -33.1914,
                        anchor, null, out var deep) && deep == build.Target, "Keep FM build-up dot");
                    Check(AiwbTrace.PreviewTarget.TryGet(key, slot, false, 75, 100.58, 0,
                        track[lane + 3], 0, out var progress) && progress == settled.Target, "Progression dot");
                    Check(AiwbTrace.PreviewTarget.TryGet(key, slot, false, 75, 100.58, 33.1914,
                        track[lane + 6], null, out var final) && final == high.Target, "Final third dot");
                    Check(Math.Sign(middle.Target.Across) == Math.Sign(anchor.Across) &&
                        Math.Abs(middle.Target.Across) < Math.Abs(anchor.Across) &&
                        high.Target.Depth > track[lane + 6].Depth, "Inside, beyond recorded IWB");
                }
                samples++;
            }
        }
        ProgressionChecks.Report(Check);
        Check(samples == 10, "FM27 27.2.1 IWB recordings");
        var original = new Point(-25, -16);
        void Unchanged(ulong role = Fm27TrialRole.Key, Slot slot = Slot.DefenderLeft,
            bool opponent = false, double width = 68, double length = 105, double ball = 0, double? pivot = 0)
        {
            Check(!AiwbTrace.PreviewTarget.TryGet(role, slot, opponent, width, length, ball, original,
                pivot, out var result) && result == original, "Leave unrelated or invalid projection intact");
        }
        Unchanged(role: 1UL << 44);
        Unchanged(role: Fm27TrialRole.Key | 4);
        Unchanged(slot: Slot.DefenderCentre);
        Unchanged(opponent: true);
        Unchanged(width: double.NaN);
        Unchanged(length: 89);
        Unchanged(ball: -17.501);
        Unchanged(ball: 52.501);
        Unchanged(pivot: double.PositiveInfinity);
        Unchanged(width: 45);
        foreach (var (ball, depth) in new[] { (-17.5, 14.0), (17.499, 23.499), (17.5, 34.5) })
            Check(AiwbTrace.PreviewTarget.TryGet(Fm27TrialRole.Key, Slot.DefenderLeft, false,
                68, 105, ball, original, 4, out var result) && result.Distance(new Point(-13.6, depth)) < .001,
                "Visualiser boundaries and pivot");
    }
}
