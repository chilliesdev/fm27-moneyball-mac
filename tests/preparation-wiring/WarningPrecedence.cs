using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

// Compile with the installed SDK's Roslyn/bincore assemblies. Argument: repo root.
var source = Path.Combine(args.Single(), "mod", "FM27MoneyballButton");
SyntaxTree Read(string file) => CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(source, file)), path: file);
var methods = Read("PreparationBoard.cs").GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>()
    .Single(type => type.Identifier.ValueText == "PreparationBoard").Members.OfType<MethodDeclarationSyntax>().ToArray();
var show = methods.Single(method => method.Identifier.ValueText == "Show");
var quarantine = methods.Single(method => method.Identifier.ValueText == "QuarantinePause");
var models = new[] { "LivePitch.cs", "PreparationPlan.cs", "PreparationRoles.cs" }.Select(Read).ToArray();
var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")).Split(Path.PathSeparator)
    .Select(path => MetadataReference.CreateFromFile(path)).ToArray();
const string expected = "A pending roster must replace the structural warning";

const string shell = """
using System;
using System.Collections.Generic;
namespace FM27MoneyballButton;

public sealed class PreparationBoard
{
    private BoardFixture _fixture, _prediction;
    private PausedPitch _pause;
    private BoardPlayer _selected;
    private LivePitch _shown;
    private LivePitch _lastConfirmed;
    private Button _editFrame;
    private Reader _reader;
    private Action<LivePitch,string> _applyLive;
    private readonly BoardGesture _gesture = new();
    private bool _gestureAnchor, _loading, _rosterHome, _home;
    private int _phase, _zone;
    private string _tool = "Move";
    private bool _live => true;
    private bool _editing => false;

    public static string Exercise()
    {
        var valid = new BoardFixture { Date = "2032-03-18", ManagerTeam = 1, View = OpponentView.Match };
        valid.Home.Index = 1;
        valid.Away.Index = 2;
        var invalid = new BoardFixture { View = OpponentView.Match, Issue = "Incomplete roster" };
        var points = new Dictionary<BoardPlayer, Spot> { [new BoardPlayer(1)] = new(.3f, .4f) };
        var frame = new LivePitch(new(105, 68), new(.5f, .5f), true, "0:01", points)
            { Paused = true, Slice = 1, Match = valid.Key };
        var board = new PreparationBoard {
            _fixture = valid, _pause = PausedPitch.Capture(frame, frame, null),
            _shown = frame, _editFrame = new(), _reader = new(valid)
        };
        LivePitch visible = frame;
        string warning = null;
        board._applyLive = (sample, reason) => { visible = sample; warning = reason; };

        void Check(bool result, int reads)
        {
            if (result || board._reader.Reads != reads || board._shown != null || visible != null ||
                board._editFrame.Enabled || board._pause.Verified || !board._pause.AwaitingFixture)
                throw new InvalidOperationException("Show failed to quarantine the Live pitch");
        }

        Check(board.Show(invalid, true), 0);
        if (warning != invalid.Issue)
            throw new InvalidOperationException("Missing structural warning");
        Check(board.Show(valid, true), 1);
        return warning;
    }

    private sealed class Reader(BoardFixture expected)
    {
        internal bool? Paused => true;
        internal bool ChangedFrame => false;
        internal bool CheckingPause => true;
        internal int Reads { get; private set; }
        internal LivePitch Read(BoardFixture fixture, Action ready, out string reason)
        {
            if (!ReferenceEquals(fixture, expected) || ready == null) throw Unexpected();
            Reads++;
            reason = "Checking FM lineups";
            return null;
        }
        internal void Cancel() => throw Unexpected();
    }

    private sealed class Button
    {
        internal bool Enabled { get; private set; } = true;
        internal void SetEnabled(bool enabled) => Enabled = enabled;
    }

    // Only the Live early returns may run. The rest of both methods still compile.
    private static Exception Unexpected() => new InvalidOperationException("Unexpected harness path");
    private void RosterReady() => throw Unexpected();
    private void ResumePause() => throw Unexpected();
    private void StopLive() => throw Unexpected();
    private void Updating(bool pending) => throw Unexpected();
    private void Render() => throw Unexpected();
    private void ChoosePhase() => throw Unexpected();
    private static class ScoutState { internal static Dictionary<string, string> Saved => throw Unexpected(); }
    private enum PickingMode { Position }
    private enum Justify { Center }
    private enum TextAnchor { MiddleCenter }
    private record struct StyleColor(int Value);
    private const int Night = 0, Amber = 0;
    private sealed class Style
    {
        internal StyleColor backgroundColor { set => throw Unexpected(); }
        internal Justify justifyContent { set => throw Unexpected(); }
        internal TextAnchor unityTextAlign { set => throw Unexpected(); }
    }
    private sealed class VisualElement
    {
        internal PickingMode pickingMode { set => throw Unexpected(); }
        internal Style style => throw Unexpected();
        internal void Add(VisualElement element) => throw Unexpected();
    }
    private VisualElement _verificationNotice;
    private VisualElement _root => throw Unexpected();
    private static void Cover(VisualElement element) => throw Unexpected();
    private static VisualElement Row(VisualElement element, int height) => throw Unexpected();
    private static VisualElement Copy(VisualElement element, string text, int size, int color) => throw Unexpected();
}
""";

void Run(MethodDeclarationSyntax method, string assemblyName)
{
    var stub = CSharpSyntaxTree.ParseText(shell);
    var root = stub.GetRoot();
    var type = root.DescendantNodes().OfType<ClassDeclarationSyntax>()
        .Single(node => node.Identifier.ValueText == "PreparationBoard");
    var complete = stub.WithRootAndOptions(root.ReplaceNode(type, type.AddMembers(method, quarantine)), stub.Options);
    var compilation = CSharpCompilation.Create(assemblyName, models.Append(complete), references,
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    using var image = new MemoryStream();
    var result = compilation.Emit(image);
    if (!result.Success) throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
    image.Position = 0;
    var test = AssemblyLoadContext.Default.LoadFromStream(image).GetType("FM27MoneyballButton.PreparationBoard")
        .GetMethod("Exercise");
    if ((string)test.Invoke(null, null) != "Checking FM lineups") throw new InvalidOperationException(expected);
}

Run(show, "OriginalShow");
Console.WriteLine("PASS production Show and QuarantinePause method bodies");

// Locate the pending-reader call for the in-memory mutation only.
var call = show.DescendantNodes().OfType<InvocationExpressionSyntax>().Single(node =>
    node.Expression is IdentifierNameSyntax { Identifier.ValueText: "QuarantinePause" } &&
    node.ArgumentList.Arguments[0].Expression is IdentifierNameSyntax { Identifier.ValueText: "reason" });
var mutated = show.ReplaceNode(call, call.WithArgumentList(
    call.ArgumentList.WithArguments(call.ArgumentList.Arguments.RemoveAt(1))));
try
{
    Run(mutated, "OmittedFixtureArgument");
}
catch (InvalidOperationException failure) when (failure.Message == expected)
{
    Console.WriteLine("PASS in-memory omission failed the warning assertion");
    return;
}
throw new InvalidOperationException("Mutation unexpectedly passed");
