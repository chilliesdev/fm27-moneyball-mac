using FM.UI;
using Slot = PlayingDataFlags.PositionMask;
using Phase = FM.UI.TeamInstructionPhaseID;
using static FM.UI.PlayerInstruction;

namespace AdvancedInvertedWingBack;

// Metres from the centre, in the team's attacking direction, as in FM's
// projected positions. Negative across is the team's left.
public readonly record struct Point(double Across, double Depth)
{
    public double Distance(Point other) => Math.Sqrt(
        Math.Pow(Across - other.Across, 2) + Math.Pow(Depth - other.Depth, 2));
}

public enum Movement
{
    HoldWidth, Underlap, OfferInPocket, WaitBehindWinger, SupportWide, Recycle,
    FarPostRun, CutbackRun, CounterPress, RecoverDiagonally, FollowDefensiveShape
}

[Flags]
public enum Action
{
    None = 0, SafePass = 1, Carry = 2, ReceiveHalfTurn = 4, ThirdManPass = 8,
    EarlyCross = 16, Cutback = 32, ThroughBall = 64, WallPass = 128, ShootMore = 256,
    LowCross = 512, CloseDownMore = 1024, TackleHarder = 2048, CutInside = 4096
}

public readonly record struct Decision(Movement Movement, Point Target, Action Options)
{
    // These two choices are transient. Do not persist them on the tactic.
    public PlayerInstruction BoxDepth => Movement is Movement.FarPostRun or Movement.CutbackRun
        ? PI_ATTACK_BACK_ZONE : PI_NONE;
    public PlayerInstruction BoxSide => Movement switch
    {
        Movement.FarPostRun => PI_ATTACK_BOX_SIDE_FAR_POST,
        Movement.CutbackRun => Target.Across < 0 ? PI_ATTACK_BOX_SIDE_LEFT : PI_ATTACK_BOX_SIDE_RIGHT,
        _ => PI_NONE
    };
}
public readonly record struct PhaseTargets(Point BuildUp, Point Progression, Point FinalThird);

// One observation per simulation tick. Passes count completed team passes
// since the last regain. OOP and build-up anchors belong to the tactic.
public sealed record Frame(double Seconds, bool InPossession, Point Player, Point Ball,
    Point BuildUp, Point DefensiveSlot, double PivotDepth)
{
    public int Passes { get; init; }
    public bool PastFirstPress { get; init; }
    public bool PressBypassedOrSwitched { get; init; }
    public bool Pressured { get; init; }
    public bool LaneBlocked { get; init; }
    public Point? Winger { get; init; }
    public InPossessionRole WingerRole { get; init; }
    public Point? Midfielder { get; init; }
    public bool WideSupportNeeded { get; init; }
    public bool OppositeBackHigh { get; init; }
    public bool BackThree { get; init; }
    public TacticMentalities Mentality { get; init; }
    public bool DeliveryReady { get; init; }
    public bool OnBall { get; init; }
}

// One instance per player and continuous spell of play. Discard on replay,
// restart, substitution or a change of side. Never step on wall-clock time.
public sealed class Runner
{
    private const double PressRadius = 12.5, PressDuration = 3, RiskDelay = 1;
    private const double BoxDepth = 16.5;
    private readonly double side, width, goal;
    public IReadOnlyDictionary<PlayerInstructionGrouping, PlayerInstruction> Selected { get; }
    // The combined set describes the user's choices. FM27 reads two different rows.
    public ulong TacticInstructions { get; }
    public ulong InPossessionInstructions => TacticInstructions & ~DefensiveChoices;
    public ulong OutOfPossessionInstructions => TacticInstructions & DefensiveChoices;
    private const ulong DefensiveChoices = (1UL << (int)PI_HIGHER_PRESSING_INTENSITY) |
                                           (1UL << (int)PI_GET_STUCK_IN);
    private bool? hadBall;
    private bool regaining, recovering;
    private double lastTime = -1;
    private double? pressUntil, deliverySince;
    private Movement? run;
    private bool arrived;

    public Runner(Slot slot, double length, double width, params PlayerInstruction[] enabled)
    {
        if (!Role.Available(slot, true)) throw new ArgumentOutOfRangeException(nameof(slot));
        if (length is not (>= 90 and <= 120)) throw new ArgumentOutOfRangeException(nameof(length));
        if (width is not (>= 45 and <= 90)) throw new ArgumentOutOfRangeException(nameof(width));
        side = slot is Slot.DefenderLeft or Slot.WingBackLeft ? -1 : 1;
        this.width = width;
        goal = length / 2;
        Selected = Role.Select(enabled);
        foreach (var instruction in Selected.Values)
            TacticInstructions |= Flag(instruction);
    }

    private static ulong Flag(PlayerInstruction choice) => choice == PI_NONE ? 0 : 1UL << (int)choice;

    // Box runs are valid for this decision only. Never put them on the tactic.
    public ulong InPossessionFor(Decision decision) =>
        InPossessionInstructions | Flag(decision.BoxDepth) | Flag(decision.BoxSide);

    // Apply positive OOP choices to a temporary copy of the configured row.
    // Neutral means inherit. Explicit choices replace only their own opposite.
    public ulong OutOfPossessionFor(ulong configured)
    {
        if (Enabled(PI_HIGHER_PRESSING_INTENSITY)) configured &= ~Flag(PI_LOWER_PRESSING_INTENSITY);
        if (Enabled(PI_GET_STUCK_IN)) configured &= ~Flag(PI_STAY_ON_FEET);
        return configured | OutOfPossessionInstructions;
    }

    public static Runner FromTactic(Slot slot, double length, double width, ulong instructions)
    {
        var options = Role.Instructions.Where(pair =>
            pair.Value.State is InstructionState.OptionalOff or InstructionState.OptionalNeutral &&
            (instructions & Flag(pair.Key)) != 0).Select(pair => pair.Key).ToArray();
        var runner = new Runner(slot, length, width, options);
        if (runner.TacticInstructions != instructions)
            throw new ArgumentException("Invalid AIWB tactic instructions", nameof(instructions));
        return runner;
    }

    public bool Enabled(PlayerInstruction instruction) =>
        Role.Instructions.TryGetValue(instruction, out var rule) &&
        Selected.TryGetValue(rule.Group, out var selected) && selected == instruction;

    private bool InPitch(Point p) => Math.Abs(p.Across) <= width / 2 && Math.Abs(p.Depth) <= goal;
    private bool InsideChannel(Point p) => p.Across * side >= width / 10 && p.Across * side < width * .3;

    // Static IP preview. Reading the three dots must not advance the match clock,
    // clear a turnover or commit a player to a run.
    public PhaseTargets Preview(Point buildUp, double pivotDepth)
    {
        if (!InPitch(buildUp) || buildUp.Across * side <= 0 || !(Math.Abs(pivotDepth) <= goal))
            throw new ArgumentException("Invalid build-up anchor or pivot");
        double channel = side * width / 5;
        double pocket = goal - BoxDepth - 1.5;
        double advance = HalfSpace.Progression(goal, pivotDepth, 0);
        return new(buildUp, new(channel, advance), new(channel, pocket));
    }

    // Coordinate-only replay fallback. Phase labels are separate from ball position.
    public Decision Step(Frame f) => Step(f, !f.InPossession ? Phase.OutOfPossessionDefault :
        f.Ball.Depth < -goal / 3 ? Phase.BuildUp :
        f.Ball.Depth < goal / 3 ? Phase.Progression : Phase.FinalThird);

    public Decision Step(Frame f, Phase phase) => Step(f, phase, default);

    public Decision Step(Frame f, Phase phase, ReadOnlySpan<Point> teammates)
    {
        bool valid = f.InPossession
            ? phase is Phase.BuildUp or Phase.Progression or Phase.FinalThird
            : phase is Phase.OutOfPossessionDefault or Phase.HighPress or Phase.MidBlock or Phase.LowBlock;
        if (!valid) throw new ArgumentException("Phase does not match possession", nameof(phase));
        if (!double.IsFinite(f.Seconds) || f.Seconds < 0 || f.Seconds < lastTime || f.Passes < 0 ||
            !InPitch(f.Player) || !InPitch(f.Ball) || !InPitch(f.DefensiveSlot) ||
            f.Winger is Point w && !InPitch(w) ||
            f.Midfielder is Point m && !InPitch(m))
            throw new ArgumentException("Invalid frame or time went backwards", nameof(f));

        var shape = Preview(f.BuildUp, f.PivotDepth);
        lastTime = f.Seconds;
        if (hadBall != f.InPossession)
        {
            recovering = hadBall == true;
            regaining = hadBall == false;
            pressUntil = recovering && f.Player.Distance(f.Ball) <= PressRadius ? f.Seconds + PressDuration : null;
            hadBall = f.InPossession;
            ResetRun();
        }
        if (!f.InPossession) return Defend(f);

        if (f.Passes >= 1 && f.PastFirstPress) regaining = false;
        if (regaining || phase == Phase.BuildUp)
        {
            ResetRun();
            return new(Movement.HoldWidth, shape.BuildUp,
                Action.SafePass | (f.Pressured || f.LaneBlocked ? Action.None : Action.Carry));
        }

        double channel = shape.Progression.Across;
        double advance = HalfSpace.Progression(goal, f.PivotDepth, f.Ball.Depth);
        var pocket = shape.FinalThird.Depth;
        bool final = phase == Phase.FinalThird;
        bool occupied = f.Winger is Point winger && InsideChannel(winger) &&
            winger.Depth > f.PivotDepth && winger.Depth >= advance - 5 && (final || winger.Depth <= advance + 5);
        if (f.LaneBlocked || occupied)
        {
            ResetRun();
            if (occupied && f.WideSupportNeeded &&
                f.WingerRole is InPossessionRole.InsideForward or InPossessionRole.InsideWinger)
                return new(Movement.SupportWide, new(side * width * .4, advance), Action.SafePass);
            if (!occupied)
                return new(Movement.WaitBehindWinger, new(channel, Math.Min(advance, f.PivotDepth)), Action.SafePass);
            // A cutting winger can leave a second midfielder behind them.
            // Find room to receive without running through either player.
            double wait = Math.Min(advance, f.Winger.GetValueOrDefault().Depth - 6);
            var support = HalfSpace.Separate(new(channel, wait), width, goal * 2, f.PivotDepth,
                teammates, false, final, wait);
            return new(Movement.WaitBehindWinger, support, Action.SafePass);
        }
        // A dropping playmaker frees the higher lane. Only stagger behind a
        // midfielder who is already high enough to leave room past the pivot.
        if (f.Midfielder is Point mid && InsideChannel(mid) &&
            mid.Depth >= Math.Max(f.PivotDepth + 11, (final ? pocket : advance) - 3))
        {
            ResetRun();
            var stagger = new Point(channel, Math.Min(final ? pocket - 4 : advance, mid.Depth - 6));
            return new(Movement.Recycle, HalfSpace.Separate(stagger, width, goal * 2, f.PivotDepth, teammates, false, final),
                Action.SafePass | Action.WallPass);
        }
        if (phase == Phase.Progression)
        {
            ResetRun();
            var options = Action.ReceiveHalfTurn | Action.ThirdManPass | Action.WallPass;
            if (!f.Pressured) options |= Action.Carry | Action.CutInside;
            if (Enabled(PI_TAKE_MORE_RISKS)) options |= Action.ThroughBall;
            if (Enabled(PI_CROSS_FROM_DEEP)) options |= Action.EarlyCross;
            // From deep and wide, aiming straight at the centre of the
            // pocket leaves the first few strides almost parallel to the
            // touchline. Aim up to a quarter-channel further inside. Fade
            // that lead as we enter the lane or draw level with the target.
            double outside = side * f.Player.Across - width * .30;
            double lead = Math.Min(width * .05, (advance - f.Player.Depth) / 5);
            channel -= side * Math.Max(0, Math.Min(outside, lead));
            return new(Movement.Underlap, HalfSpace.Separate(new(channel, advance), width, goal * 2,
                f.PivotDepth, teammates, false, false), options);
        }

        var decision = FinalThird(f, shape.FinalThird);
        return decision.Movement == Movement.OfferInPocket
            ? decision with { Target = HalfSpace.Separate(decision.Target, width, goal * 2,
                f.PivotDepth, teammates, false, true) }
            : decision;
    }

    private Decision FinalThird(Frame f, Point target)
    {
        var create = Action.EarlyCross | Action.LowCross | Action.Cutback | Action.ThroughBall | Action.WallPass;
        if (Enabled(PI_SHOOT_MORE)) create |= Action.ShootMore;
        var (channel, pocket) = target;
        if (Enabled(PI_ROAM_FROM_POSITION))
            target = target with { Across = channel + Math.Clamp(f.Ball.Across - channel, -width / 16, width / 16) };

        // A wide delivery is a single opportunity. A player still advancing
        // from deep must reach the pocket before the second movement starts.
        if (f.OnBall || !f.DeliveryReady || Math.Abs(f.Ball.Across) < width * .3)
            ResetRun();
        else if (!arrived && (run.HasValue || InsideChannel(f.Player) && f.Player.Depth >= pocket - 3))
        {
            var next = f.Ball.Across * side < 0 ? Movement.FarPostRun : Movement.CutbackRun;
            if (run != next) deliverySince = f.Seconds;
            run = next;
            var finish = next == Movement.FarPostRun ? new Point(side * 3.66, goal - 5.5)
                : new Point(side * Math.Min(10, width / 5), goal - 11);
            if (f.Player.Distance(finish) <= 2) arrived = true;
            bool delay = f.OppositeBackHigh && !f.BackThree && f.Mentality != TacticMentalities.Attacking;
            if (!arrived && (!delay || f.Seconds - deliverySince >= RiskDelay))
                return new(next, finish, create);
        }
        return new(Movement.OfferInPocket, target, create);
    }

    private void ResetRun()
    {
        deliverySince = null;
        run = null;
        arrived = false;
    }

    private Decision Defend(Frame f)
    {
        var options = Action.None;
        if (Enabled(PI_HIGHER_PRESSING_INTENSITY)) options |= Action.CloseDownMore;
        if (Enabled(PI_GET_STUCK_IN)) options |= Action.TackleHarder;
        if (pressUntil > f.Seconds && !f.PressBypassedOrSwitched && f.Player.Distance(f.Ball) <= PressRadius)
        {
            // Approach from the inside shoulder to screen the central pass.
            var screen = f.Ball with { Across = f.Ball.Across - Math.Clamp(f.Ball.Across, -1, 1) };
            return new(Movement.CounterPress, screen, options);
        }
        pressUntil = null;
        if (f.Player.Distance(f.DefensiveSlot) <= 2) recovering = false;
        return new(recovering ? Movement.RecoverDiagonally : Movement.FollowDefensiveShape,
            f.DefensiveSlot, options);
    }
}
