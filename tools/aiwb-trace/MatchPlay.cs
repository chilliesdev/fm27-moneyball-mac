using AdvancedInvertedWingBack;
using FM.UI;
using Slot = PlayingDataFlags.PositionMask;
using Phase = FM.UI.TeamInstructionPhaseID;

namespace AiwbTrace;

// Store values only. Never retain a match, team or player pointer.
// The carrier is the index in the active XI, or -1 when the ball is loose.
internal readonly record struct PlayInput(int Tick, Slot Slot, int Direction, float HalfWidth, float HalfLength,
    bool Attack, Slot Native, Point Player, Point Ball, MatchVector Stock, int Carrier, bool OnBall,
    double Pivot, Point? Wing, InPossessionRole WingRole, Point? Midfield, bool OtherHigh,
    bool ThreeBehind, bool Roam, bool Attacking = false, bool Blocked = false, bool HasPivot = false);

internal readonly record struct MovementSample(int Tick, Movement Action, Point Start, Point Requested);

internal sealed class MatchPlay
{
    // The native period clock advances 10,800 slices per 45 minutes.
    private const int Frequency = 4;
    private readonly Runner runner;
    private readonly Slot slot;
    private readonly int direction;
    private readonly float width, length;
    private int last = -1, carrier = -1, passes;
    private bool? previousAttack;
    private bool enteredChannel;
    private Point lossBall;
    private readonly bool roam;
    private MovementSample? pending;

    internal MatchPlay(in PlayInput f)
    {
        (slot, direction, width, length, roam) = (f.Slot, f.Direction, f.HalfWidth, f.HalfLength, f.Roam);
        runner = new Runner(slot, length * 2, width * 2,
            roam ? new[] { PlayerInstruction.PI_ROAM_FROM_POSITION } : Array.Empty<PlayerInstruction>());
    }

    internal bool Continuous(in PlayInput f) => f.Slot == slot && f.Direction == direction &&
        f.HalfWidth == width && f.HalfLength == length && f.Roam == roam &&
        f.Tick >= last && f.Tick - last <= Frequency * 5;

    internal static bool Valid(in PlayInput f)
    {
        float w = f.HalfWidth, h = f.HalfLength;
        bool Inside(Point p) => Math.Abs(p.Across) <= w && Math.Abs(p.Depth) <= h;
        return f.Tick >= 0 && f.Direction is 1 or -1 && Role.Available(f.Slot, true) &&
            w is >= 22.5f and <= 45 && h is >= 45 and <= 60 && Math.Abs(f.Pivot) <= h &&
            Inside(f.Player) && Inside(f.Ball) && Inside(new Point(f.Stock.Across, f.Stock.Depth)) &&
            (!f.Wing.HasValue || Inside(f.Wing.Value)) && (!f.Midfield.HasValue || Inside(f.Midfield.Value));
    }

    // Compare an earlier request with the measured position after two seconds.
    // Record missed targets too. Never use the sample to decide the next move.
    internal MovementSample? Observe(in PlayInput f, Movement action, MatchVector result)
    {
        MovementSample? sample = null;
        if (pending is { } prior)
        {
            if (f.Tick - prior.Tick < Frequency * 2) return null;
            if (f.Tick - prior.Tick <= Frequency * 3) sample = prior;
            pending = null;
        }
        if (result.Coordinates != f.Stock.Coordinates)
            pending = new MovementSample(f.Tick, action, f.Player,
                new Point(result.Across * direction, result.Depth * direction));
        return sample;
    }

    internal MatchVector Apply(in PlayInput f, out Movement action, ReadOnlySpan<Point> teammates)
    {
        bool left = slot is Slot.DefenderLeft or Slot.WingBackLeft;
        int flank = left ? -1 : 1;
        var assigned = new Point(f.Stock.Across * direction, f.Stock.Depth * direction);
        var anchor = new Point(flank * Math.Max(width * .6, Math.Abs(assigned.Across)), assigned.Depth);
        if (previousAttack != f.Attack)
        {
            passes = 0;
            carrier = -1;
        }
        if (f.Attack && f.Carrier >= 0)
        {
            if (carrier >= 0 && carrier != f.Carrier) passes++;
            carrier = f.Carrier;
        }
        // A switch usually takes several ticks. Measure it from the turnover,
        // even if the player follows the ball and stays within press range.
        if (!f.Attack && previousAttack != false) lossBall = f.Ball;
        bool switched = !f.Attack && previousAttack == false &&
            (Math.Abs(lossBall.Across - f.Ball.Across) > width * .5 || f.Ball.Depth < f.Player.Depth - 4);
        previousAttack = f.Attack;
        last = f.Tick;
        // FM can return the rotation on one lookup only. Retain the trigger
        // for the rest of this attack, never across a loss or a deep reset.
        if (!f.Attack || f.Blocked || f.Ball.Depth < -length / 3) enteredChannel = false;
        else if (f.Native != Slot.None)
            enteredChannel = Fm27TrialRole.Advance(slot, f.Native, (float)f.Ball.Depth, length) != f.Native;
        var phase = !f.Attack ? Phase.OutOfPossessionDefault : !enteredChannel ? Phase.BuildUp :
            f.Ball.Depth >= length / 3 ? Phase.FinalThird : Phase.Progression;
        var frame = new Frame(f.Tick / (double)Frequency, f.Attack, f.Player, f.Ball, anchor, assigned, f.Pivot)
        {
            Passes = passes, PastFirstPress = enteredChannel, PressBypassedOrSwitched = switched,
            Winger = f.Wing, WingerRole = f.WingRole, Midfielder = f.Midfield,
            OnBall = f.OnBall, OppositeBackHigh = f.OtherHigh, BackThree = f.ThreeBehind,
            Mentality = f.Attacking ? TacticMentalities.Attacking : TacticMentalities.Balanced,
            DeliveryReady = f.Carrier >= 0 && f.Ball.Depth >= length - 22
        };
        var move = runner.Step(frame, phase, teammates);
        action = move.Movement;
        // Retain the native position for build-up, normal defence, the ball
        // carrier, and diagonal recovery. Never move an actual player record.
        if (f.OnBall || action is Movement.HoldWidth or Movement.FollowDefensiveShape or Movement.RecoverDiagonally)
            return f.Stock;
        return f.Stock.With((float)move.Target.Across * direction, (float)move.Target.Depth * direction);
    }
}

// Bound history even in a career simulation with many concurrent fixtures.
// Serialize only AIWB decisions. No native calls occur under the lock.
internal sealed class MatchDecisions
{
    private readonly Dictionary<int, MatchPlay> spells = new();

    internal MatchVector Apply(int identity, in PlayInput f, out Movement action, out MovementSample? sample, ReadOnlySpan<Point> teammates = default)
    {
        action = Movement.FollowDefensiveShape;
        sample = null;
        if (!MatchPlay.Valid(f)) return f.Stock;
        lock (spells)
        {
            if (!spells.TryGetValue(identity, out var play) || !play.Continuous(f))
            {
                if (spells.Count >= 128) spells.Clear();
                spells[identity] = play = new MatchPlay(f);
            }
            var result = play.Apply(f, out action, teammates);
            sample = play.Observe(f, action, result);
            return result;
        }
    }
}
