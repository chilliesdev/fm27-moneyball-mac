using System.Collections.ObjectModel;
using FM.UI;
using static FM.UI.PlayerInstruction;
using Group = FM.UI.PlayerInstructionGrouping;
using Slot = PlayingDataFlags.PositionMask;

namespace AdvancedInvertedWingBack;

public enum InstructionState { LockedOn, Disabled, OptionalOff, OptionalNeutral }

public readonly record struct Instruction(Group Group, InstructionState State);
public sealed record AttributeFocus(string Name, int Weight, bool Train, byte Fm27Id);

public static class Role
{
    public const string Name = "Advanced Inverted Wing-Back";
    public const string Code = "AIWB";
    public const string Description = "Starts in the defensive line during deep build-up before moving inside into the half-space as play progresses into the middle third. In the final third, the Advanced Inverted Wing-Back underlaps the winger to create from the pocket with cutbacks, half-space crosses, and through balls, while making late runs into the penalty area and counter-pressing immediately on turnovers.";

    // Positional masks are from FM. Never infer a new role ID from an unused bit.
    public static bool Available(Slot slot, bool inPossession) => inPossession &&
        slot is Slot.DefenderLeft or Slot.WingBackLeft or Slot.DefenderRight or Slot.WingBackRight;

    public static OutOfPossessionRole DefensiveRole(OutOfPossessionRole? configured) =>
        configured is null or OutOfPossessionRole.OPNoRole ? OutOfPossessionRole.OPFullBack : configured.Value;

    // FM27 stores exactly one choice per instruction group. Sit Narrower
    // competes with Move Into Channels, so use Cut Inside With Ball.
    public static IReadOnlyDictionary<PlayerInstruction, Instruction> Instructions { get; } =
        new ReadOnlyDictionary<PlayerInstruction, Instruction>(new Dictionary<PlayerInstruction, Instruction>
        {
            [PI_GET_FORWARD_OFTEN] = new(Group.ForwardRuns, InstructionState.LockedOn),
            [PI_CUT_INSIDE_WITH_BALL] = new(Group.DribblingDirection, InstructionState.LockedOn),
            [PI_MOVE_INTO_CHANNELS] = new(Group.AttackingWidth, InstructionState.LockedOn),
            [PI_CROSS_FROM_BYLINE] = new(Group.CrossFrom, InstructionState.Disabled),
            [PI_STAY_WIDER] = new(Group.AttackingWidth, InstructionState.Disabled),
            [PI_ROAM_FROM_POSITION] = new(Group.FreedomOfMovement, InstructionState.OptionalOff),
            [PI_SHOOT_MORE] = new(Group.Shooting, InstructionState.OptionalOff),
            [PI_TAKE_MORE_RISKS] = new(Group.PassingRisk, InstructionState.OptionalNeutral),
            [PI_CROSS_FROM_DEEP] = new(Group.CrossFrom, InstructionState.OptionalNeutral),
            [PI_HIGHER_PRESSING_INTENSITY] = new(Group.TriggerPress, InstructionState.OptionalNeutral),
            [PI_GET_STUCK_IN] = new(Group.Tackling, InstructionState.OptionalNeutral)
        });

    internal static IReadOnlyDictionary<Group, PlayerInstruction> Select(PlayerInstruction[] enabled)
    {
        var choices = Instructions.Where(pair => pair.Value.State == InstructionState.LockedOn)
            .ToDictionary(pair => pair.Value.Group, pair => pair.Key);
        foreach (var option in enabled)
        {
            if (!Instructions.TryGetValue(option, out var rule) ||
                rule.State is not (InstructionState.OptionalOff or InstructionState.OptionalNeutral) ||
                !choices.TryAdd(rule.Group, option))
                throw new ArgumentException($"Invalid or conflicting instruction {option}", nameof(enabled));
        }
        return new ReadOnlyDictionary<Group, PlayerInstruction>(choices);
    }

    // Inputs for native suitability and individual training. No absolute star scale.
    public static IReadOnlyList<AttributeFocus> Attributes { get; } = Array.AsReadOnly(new AttributeFocus[]
    {
        new("Stamina", 3, true, 52), new("Work Rate", 3, true, 44), new("Off the Ball", 3, true, 21),
        new("Decisions", 3, true, 33), new("Anticipation", 3, true, 32), new("Acceleration", 3, true, 49),
        new("Pace", 3, true, 53),
        new("Passing", 2, true, 22), new("First Touch", 2, true, 37), new("Composure", 2, false, 67),
        new("Positioning", 2, true, 35), new("Teamwork", 2, false, 43), new("Tackling", 2, true, 24),
        new("Dribbling", 2, true, 16), new("Vision", 2, true, 25),
        new("Crossing", 1, true, 15), new("Technique", 1, false, 38), new("Finishing", 1, false, 17),
        new("Balance", 1, false, 57), new("Strength", 1, false, 51), new("Agility", 1, true, 61)
    });

    public static IReadOnlyList<string> ComplementaryTraits { get; } = Array.AsReadOnly(new[]
    {
        "Gets Forward Whenever Possible", "Arrives Late In Opposition Area",
        "Moves Into Channels", "Plays One-Twos", "Dictates Tempo"
    });

    public static IReadOnlyList<string> ConflictingTraits { get; } =
        Array.AsReadOnly(new[] { "Stays Back At All Times", "Hugs Line" });
}
