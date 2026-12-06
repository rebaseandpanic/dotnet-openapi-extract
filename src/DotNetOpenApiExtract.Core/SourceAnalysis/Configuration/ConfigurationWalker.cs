using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DotNetOpenApiExtract.Core.SourceAnalysis.Configuration;

/// <summary>
/// The one walk of the configuration from the entry point (Р-2): it reads the code the entry point runs
/// in the order it runs it, a called method of the project in the place of its call, the delegate of a
/// known registration where the registration stands, and records every configuration action it reaches
/// with the links of its path and the values its receivers carry. Every consumer reads the trace it
/// builds instead of walking on its own.
/// </summary>
/// <remarks>
/// <para>
/// The order is the order of execution of the source: the receiver of a call before its arguments, the
/// arguments before the call, the statements of a body in source order. A called method of the project
/// is read at each of its calls; a recursive call does not enter a body already on the current path, and
/// the walk goes on after it (ИНВ-5). A local function, a lambda or a method is read where it is called or
/// registered, never because it is declared.
/// </para>
/// <para>
/// A branch of <c>if</c>/<c>else</c>, a section of <c>switch</c>, an arm of a <c>switch</c> expression or
/// of <c>?:</c>, the body of <c>for</c>, <c>foreach</c> and <c>while</c>, a <c>catch</c>, the right operand of
/// <c>&amp;&amp;</c>, <c>||</c>, <c>??</c> and <c>??=</c>, the part after <c>?.</c>, and the code after a
/// conditional <c>return</c>, <c>throw</c>, <c>break</c>, <c>continue</c> or <c>goto</c> are conditional
/// links (ПР-3); a called body inherits the links of its call. The body of <c>do</c> runs at least once and
/// is not conditional by itself. An argument of a registration chosen by <c>?:</c>, a <c>switch</c>
/// expression, <c>??</c> or <c>?.</c> (under parentheses and casts) makes the whole registration
/// conditional, its link being the node of the choice.
/// </para>
/// <para>
/// A body is read once per key — its node, the values of its parameters and captures, the states of the
/// objects they reach, whether the configuration has ended, whether it runs under a foreign registration —
/// and its summary is replayed at every call with that key: its traced body, the states it leaves the
/// objects it was given in, the members it writes, the objects it hands out as fresh copies of their states
/// as it left them. A summary also serves a call with other objects in the same states when the body changes
/// only what it was given and no action of it shows those objects. A summary that stopped at a body above it
/// on the path holds where those bodies are on the path again, and is never replayed under a path that holds
/// a body it entered.
/// </para>
/// <para>
/// Each body is walked a bounded number of times, and its replays hand out a bounded number of objects
/// (ИНВ-5): a call past the bound is not read. It takes nothing of another call: a call that receives
/// configuration is a registration whose writes are not seen, and the objects it receives go to code the
/// tool does not read at the call.
/// </para>
/// </remarks>
internal sealed class ConfigurationWalker
{
    private readonly SourceAnalysisContext _context;
    private readonly CSharpCompilation _compilation;
    private readonly Dictionary<SyntaxTree, SemanticModel> _models = [];
    private readonly Dictionary<SummaryKey, Summary> _summaries = [];

    /// <summary>
    /// The configuration nodes the walk reached, whatever it made of them: every call of the surface it
    /// recognized, every listed call that failed to bind, every options class whose body it entered.
    /// </summary>
    private readonly HashSet<SyntaxNode> _reached = [];
    private readonly List<SyntaxNode> _stack = [];
    private readonly List<Frame> _frames = [];
    private readonly List<string> _attributedInputs = [];
    private readonly HashSet<string> _readingVariables = new(StringComparer.Ordinal);
    private readonly CallTargets _targets;
    private IReadOnlyList<BindingError>? _bindingErrors;

    /// <summary>Every object of the document metadata the walk created, in the order of creation (US-5).</summary>
    private readonly List<TrackedObject> _objects = [];

    /// <summary>The object each creation made, its latest one.</summary>
    private readonly Dictionary<SyntaxNode, TrackedObject> _created = [];

    /// <summary>The delegates of registrations being read: the host runs them after the configuration (ПР-7).</summary>
    private readonly List<HostDelegate> _hostDelegates = [];

    /// <summary>
    /// A delegate of a registration being read, the body it is read in, and what it has written so far: the members of
    /// objects and the captured variables, which a call in it after the write sees in the value the delegate gave.
    /// </summary>
    private sealed class HostDelegate(AnonymousFunctionExpressionSyntax lambda, int frame)
    {
        public AnonymousFunctionExpressionSyntax Lambda { get; } = lambda;

        public int Frame { get; } = frame;

        /// <summary>The members of objects the delegate has written, by any write: its own, a method it calls, a replay.</summary>
        public HashSet<(TrackedObject Object, string Member)> Members { get; } = [];

        public HashSet<VariableCell> Variables { get; } = new(ReferenceEqualityComparer.Instance);
    }

    /// <summary>
    /// The cells of members taken at a call in a delegate, by the member. A cell reads the member as the configuration
    /// leaves the object until a write of a delegate, which runs after the call, freezes it at the value before that
    /// write; a write of the configuration then reaches it, and code that may not run makes a cell it changed not
    /// computed (<see cref="NoteWrite"/>, <see cref="ConditionalizePinned"/>).
    /// </summary>
    private readonly Dictionary<(TrackedObject Object, string Member), List<VariableCell>> _pinnedMembers = [];

    /// <summary>The number of frames created so far.</summary>
    private long _frameSerial;

    /// <summary>The frame each cell of a captured variable belongs to: the frame that declares the variable.</summary>
    private readonly Dictionary<VariableCell, Frame> _cellFrames = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The cells each traced body holds that its walk did not make (Л2, Н2): the cells of variables of the frames around it,
    /// the cells taken at calls in a delegate, and the cells its key was given — which its caller proves again.
    /// </summary>
    private readonly Dictionary<TracedBody, ImmutableHashSet<VariableCell>> _freeCells = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// A write a delegate of a registration makes through a path (Н3): through a captured variable, or a member read through
    /// one. <paramref name="Members"/> are the members it wrote, <paramref name="Entries"/> whether it changed the entries;
    /// neither — the object went to code the tool does not read.
    /// </summary>
    private sealed record PathEffect(TracedValue Path, TrackedObject Object, IReadOnlyList<(string Name, ExpressionSyntax Written)> Members, bool Entries, SyntaxNode Place);

    /// <summary>The writes delegates made through a path, checked when the walk ends (Н3).</summary>
    private readonly List<PathEffect> _pathEffects = [];

    /// <summary>The members a write through a path wrote (Н7).</summary>
    private readonly HashSet<(TrackedObject Object, string Member)> _pathWritten = [];

    /// <summary>The objects a delegate handed through a path to code the tool does not read (Н7).</summary>
    private readonly HashSet<TrackedObject> _pathEscaped = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The values of the configuration held where the walk does not follow them (Н6): a body the walk does not read may
    /// read any of them.
    /// </summary>
    private readonly List<TracedValue> _hidden = [];

    /// <summary>
    /// The objects the walk follows that it also holds where it does not follow them (Н10): put in a holder it does not
    /// follow, or handed to code the tool does not read. A write the walk cannot place may be a write of any of them, or of
    /// an object one of them reaches.
    /// </summary>
    private readonly List<TrackedObject> _lost = [];

    private readonly HashSet<TrackedObject> _lostSet = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// How many values the walk has held where it does not follow them, and objects it has lost (Н6, Н10): both only grow,
    /// so an equal count is the same of each. A body that reads or adds to them is replayed only at the count it was walked
    /// at (П2).
    /// </summary>
    private long _hiddenVersion;

    /// <summary>
    /// Every body on the path reads the values held where the walk does not follow them, or the lost objects, or adds to
    /// them (Н6, Н10): what it does depends on more than its key.
    /// </summary>
    private void TouchHidden()
    {
        foreach (var frame in _frames)
            frame.Hidden = true;
    }

    /// <summary>
    /// The writes the walk could not place that delegates of registrations make (Н10): the delegate runs after the
    /// configuration, when an object lost later may be among those the write reaches. When the walk ends, every lost
    /// object a write of them may be is refused.
    /// </summary>
    private readonly List<(Func<TrackedObject, bool> May, FailedValue Failure)> _blindInDelegates = [];

    /// <summary>The traced bodies whose cells were not all gathered (Н1): neither they nor a body that calls them is replayed.</summary>
    private readonly HashSet<TracedBody> _partlyGathered = new(ReferenceEqualityComparer.Instance);

    /// <summary>The cells of each captured variable, by cell: a pinned cell joins the cells of its variable.</summary>
    private readonly Dictionary<VariableCell, List<VariableCell>> _cellHomes = new(ReferenceEqualityComparer.Instance);

    private Frame _frame = null!;
    private ImmutableList<ConfigurationLink> _links = ImmutableList<ConfigurationLink>.Empty;
    private TracedValue _conditionalReceiver = TracedValue.Unknown;
    private bool _configurationEnded;

    /// <summary>Whether the body being read is called under a registration proved to configure other options.</summary>
    private bool _inForeign;

    /// <summary>Whether the code being read runs only for other options (ПР-5): a proved foreign link on its path.</summary>
    private bool InForeign => _inForeign || _links.Any(l => l is { Failure: not null, Foreign: true });

    /// <summary>
    /// The outermost code read under a registration proved to configure other options: the delegate read under the
    /// foreign link, or the body called under it, and the frame it is read in.
    /// </summary>
    private (SyntaxNode Node, int Frame)? _foreignScope;

    /// <summary>Whether the variable <paramref name="key"/> of <paramref name="frame"/> belongs to the foreign code <paramref name="scope"/>.</summary>
    private static bool InForeignScope(Frame frame, object key, (SyntaxNode Node, int Frame) scope)
    {
        if (frame.Index != scope.Frame)
            return frame.Index > scope.Frame;
        // A body called under the link owns its frame; a delegate shares the frame of the code around it, and owns
        // only the variables declared in it.
        if (scope.Node is not AnonymousFunctionExpressionSyntax lambda)
            return true;
        return key is ISymbol symbol
               && symbol.DeclaringSyntaxReferences.Any(r => r.SyntaxTree == lambda.SyntaxTree && lambda.Span.Contains(r.Span));
    }

    private ConfigurationWalker(SourceAnalysisContext context)
    {
        _context = context;
        _compilation = context.CompilationResult!.Compilation;
        _targets = new CallTargets(_compilation, context.TargetAssemblyPath);
    }

    /// <summary>
    /// The trace of <paramref name="context"/>: empty when the configuration is not read from it (no
    /// compilation, no entry point, an ambiguous match of the PDB).
    /// </summary>
    public static ConfigurationTrace Walk(SourceAnalysisContext context)
    {
        if (!context.IsAvailable || !context.IsConfigurationReadable || context.EntryPointNode is not { } entryPoint)
            return ConfigurationTrace.Empty;

        var walker = new ConfigurationWalker(context);
        var root = walker.WalkEntryPoint(entryPoint);
        walker.RefuseBlind();
        walker.CheckPathEffects();
        return new ConfigurationTrace(root, walker._attributedInputs.Distinct(StringComparer.Ordinal).ToList(), walker._reached, walker._compilation);
    }

    // =========================================================================
    // Bodies
    // =========================================================================

    private TracedBody WalkEntryPoint(SyntaxNode entryPoint)
    {
        var body = entryPoint switch
        {
            MethodDeclarationSyntax method => (SyntaxNode?)method.Body ?? method.ExpressionBody,
            _ => entryPoint,
        };
        var frame = new Frame(body ?? entryPoint, 0, _frameSerial++);
        _stack.Add(frame.Body);
        _frames.Add(frame);
        _frame = frame;
        if (entryPoint is MethodDeclarationSyntax main)
            BindParameters(main.ParameterList.Parameters, static _ => TracedValue.Unknown);
        WalkBodyNode(frame.Body);
        _stack.RemoveAt(_stack.Count - 1);
        _frames.RemoveAt(_frames.Count - 1);
        return new TracedBody(frame.Body, frame.Entries);
    }

    /// <summary>Walks a body node: a block, an arrow clause, or the global statements of a compilation unit.</summary>
    private void WalkBodyNode(SyntaxNode body)
    {
        switch (body)
        {
            case BlockSyntax block:
                WalkStatements(block.Statements);
                break;
            case ArrowExpressionClauseSyntax arrow:
                Eval(arrow.Expression);
                break;
            case CompilationUnitSyntax unit:
                WalkStatements(unit.Members.OfType<GlobalStatementSyntax>().Select(g => g.Statement));
                break;
            case ExpressionSyntax expression:
                Eval(expression);
                break;
        }
    }

    /// <summary>
    /// Reads <paramref name="body"/> as called at <paramref name="call"/> with <paramref name="arguments"/>
    /// bound to its parameters and adds the call to the current body. What the body returns is not traced
    /// (ПР-5 lists the straight forms only). A body on the current path is not entered (recursion), and the
    /// call gives nothing.
    /// </summary>
    private void EnterBody(
        SyntaxNode call,
        ConfigurationLink callLink,
        SyntaxNode body,
        SeparatedSyntaxList<ParameterSyntax> parameters,
        Func<ParameterSyntax, TracedValue> arguments)
    {
        var onPath = _stack.IndexOf(body);
        if (onPath >= 0)
        {
            _frame.Cut.Add(body);
            return;
        }

        var bound = parameters.Select(arguments).ToImmutableArray();
        var captures = CapturesOf(body);
        var captured = captures.Symbols.Select(CapturedLocal).ToImmutableArray();
        // A body called under a registration proved to configure other options makes no write (ПР-5), and its summary
        // says so: the same body called on the host's path is another summary.
        var foreign = InForeign || callLink is { Failure: not null, Foreign: true };
        var reached = ValueStore.Reached(bound.Concat(captured)).ToImmutableArray();
        // The run of a registration of a document the options or the document it receives come from is part of its key
        // (И3): an action of the body takes the name of that run, and a summary read under another run would give it
        // the name of that one — also when a member or an entry of an object it reaches holds them (Л2).
        var runs = RunsOf(bound.Concat(captured).Concat(reached.SelectMany(o => ValuesOf(o.State))));
        var key = new SummaryKey(body, bound, captured, _configurationEnded, [.. Fingerprint(reached), .. runs]) { Foreign = foreign };
        var shape = ShapeKey.Of(body, bound, captured, _configurationEnded, foreign, reached, runs);
        // The summary of the same objects, or of objects in the same states that the body reads only through its
        // arguments and captures (И1): a replay maps the objects of that summary onto these.
        // A summary holds where the bodies it entered are not on the path, and the bodies its walk found on the path —
        // whose calls it did not follow — are on it again: the walk would enter and stop at the same bodies.
        var replay = (_summaries.TryGetValue(key, out var summary) || _shapes.TryGetValue(shape, out summary))
            && !summary.Entered.Any(_stack.Contains) && summary.Cut.All(_stack.Contains)
            // The cells of the frames around it the summary depends on are the cells a walk here would take (Л2).
            && summary.Frames.All(_frames.Contains)
            // What it read of the values held where the walk does not follow them, and of the lost objects, is what a walk
            // here would read (П2).
            && (summary.HiddenAt is not { } at || at == _hiddenVersion);
        // A replay that hands out fresh objects makes as many as the summary hands: their count is part of the cost of
        // the body (Ж2), so the objects replays make are bounded as the walks are.
        var copies = replay && !summary!.HandedShown ? summary.Handed.Count : 0;
        if (replay ? _copies.GetValueOrDefault(body) + copies > CopyBudget : _walks.GetValueOrDefault(body) >= WalkBudget)
        {
            // ИНВ-5: the body was walked in as many distinct states, or its replays handed out as many objects, as the
            // walk follows for one body.
            NotFollowed(call, callLink, bound, captured, captures);
            return;
        }

        if (replay)
        {
            _copies[body] = _copies.GetValueOrDefault(body) + copies;
            _frame.Cut.UnionWith(summary!.Cut);
            Replay(summary, call, reached);
        }
        else
        {
            _walks[body] = _walks.GetValueOrDefault(body) + 1;
            summary = Summarize(key, parameters, shape, reached);
        }

        foreach (var entered in summary!.Entered)
            _frame.Entered.Add(entered);
        _frame.Entries.Add(new CallEntry(call, _links.Add(callLink), summary.Body));
        // The configuration ends with the body only when the call to it is proved to run.
        if (summary.EndsConfiguration && callLink.IsProved)
            _configurationEnded = true;
    }

    private Summary Summarize(SummaryKey key, SeparatedSyntaxList<ParameterSyntax> parameters, ShapeKey shape, ImmutableArray<TrackedObject> reached)
    {
        var caller = _frame;
        var callerLinks = _links;
        var callerReceiver = _conditionalReceiver;
        var callerEnded = _configurationEnded;
        var callerForeign = _inForeign;
        _inForeign = key.Foreign;
        var callerScope = _foreignScope;
        if (key.Foreign && _foreignScope == null)
            _foreignScope = (key.Body, _stack.Count);

        var frame = new Frame(key.Body, _stack.Count, _frameSerial++);
        // The cells the key gives the walk: the same cells at every call with this key.
        // Fewer of them than there are only takes the identity of fewer cells as proved (Н1).
        var keyCells = HoldingsOf(key.Arguments.Concat(key.Captured).Concat(reached.SelectMany(o => ValuesOf(o.State)))).Cells;
        var before = Snapshot();
        var createdBefore = _objects.Count;
        var hiddenBefore = _hiddenVersion;
        _stack.Add(key.Body);
        _frames.Add(frame);
        _frame = frame;
        _links = ImmutableList<ConfigurationLink>.Empty;
        _conditionalReceiver = TracedValue.Unknown;
        try
        {
            for (var i = 0; i < parameters.Count; i++)
                Bind(parameters[i], key.Arguments[i]);
            WalkBodyNode(key.Body);
        }
        finally
        {
            _stack.RemoveAt(_stack.Count - 1);
            _frames.RemoveAt(_frames.Count - 1);
            _frame = caller;
            _links = callerLinks;
            _conditionalReceiver = callerReceiver;
            _inForeign = callerForeign;
            _foreignScope = callerScope;
        }

        frame.Entered.Add(key.Body);
        var ended = _configurationEnded && !callerEnded;
        _configurationEnded = callerEnded;
        // The bodies above it on the path whose calls the walk did not follow: a call of itself it resolves itself.
        var cuts = frame.Cut.Where(_stack.Contains).ToImmutableHashSet();
        caller.Cut.UnionWith(cuts);

        // The effect of the body on the objects created before it: the state each one it changed is left in. With
        // the state those objects had in the key, a replay gives them the same states.
        var effects = before.Where(b => !ReferenceEquals(b.Object.State, b.State)).Select(b => (b.Object, b.Object.State)).ToImmutableArray();
        var summary = new Summary(new TracedBody(key.Body, frame.Entries), frame.Entered.ToImmutableHashSet(), ended, effects);
        // The objects the body creates and hands to an object of its caller: a replay hands fresh copies of them, as a
        // walk creates new ones (US-5) — unless an action of the body itself shows one of them, which a replay shares
        // with the first walk: then a replay hands a value not computed instead.
        var created = new HashSet<TrackedObject>(_objects.Skip(createdBefore), ReferenceEqualityComparer.Instance);
        var handed = created.Count == 0
            ? []
            : ValueStore.Reached(effects.SelectMany(e => e.State.Members.Select(m => m.Value).Concat(e.State.Entries.Select(x => x.Value))))
                .Where(created.Contains).ToImmutableHashSet<TrackedObject>(ReferenceEqualityComparer.Instance);
        // The writes of members of the objects it was given — a write of the same value included — are the caller's
        // writes too, and a replay makes them again (ПР-7): a delegate that wrote a member reads it as it wrote it.
        var memberWrites = frame.MemberWrites.Where(w => !created.Contains(w.Object)).ToImmutableArray();
        caller.MemberWrites.UnionWith(memberWrites);
        // The states the handed objects have as the body leaves them (Ж3): a write of the caller after the call does not
        // reach a later copy.
        summary = summary with
        {
            MemberWrites = memberWrites,
            Handed = handed,
            HandedStates = [.. handed.Select(o => (o, o.State))],
            HandedShown = handed.Count > 0 && Shows(summary.Body, handed, new(ReferenceEqualityComparer.Instance)),
            Cut = cuts,
            WritePaths = [.. frame.WritePaths],
            HiddenAt = frame.Hidden ? hiddenBefore : null,
        };
        // The cells it holds, at every depth of its calls, that are not variables of a frame its walk made (Л2, Н2): a
        // variable of such a frame is written only while its frame runs. The cells the key of a call in it proved are
        // proved for that call only: this body holds them too, and its caller proves them again with its own key.
        var holdings = HoldingsOf(summary.Body.Entries.OfType<ActionEntry>().SelectMany(e => ViewValues(e.Action))
                .Concat(effects.Concat(summary.HandedStates).SelectMany(e => ValuesOf(e.State)))
                .Concat(frame.WritePaths));
        var held = holdings.Cells
            .Union(summary.Body.Entries.OfType<CallEntry>().SelectMany(c => _freeCells.GetValueOrDefault(c.Body, [])))
            .Where(c => !(_cellFrames.TryGetValue(c, out var home) && home.Serial >= frame.Serial))
            .ToImmutableHashSet<VariableCell>(ReferenceEqualityComparer.Instance);
        _freeCells[summary.Body] = held;
        // Of them, the ones its own key does not prove: a cell taken at a call is taken anew at each call — such a summary
        // is not replayed; a cell of a frame around it is the same where that frame is on the path.
        var free = held.Where(c => !keyCells.Contains(c)).ToImmutableHashSet<VariableCell>(ReferenceEqualityComparer.Instance);
        // Cells it holds past what the gathering visits, here or in a body it calls, are not known to be proved: no
        // replay of it nor of a body that calls it (Н1).
        if (!holdings.Complete || summary.Body.Entries.OfType<CallEntry>().Any(c => _partlyGathered.Contains(c.Body)))
            _partlyGathered.Add(summary.Body);
        var replayable = !_partlyGathered.Contains(summary.Body) && free.All(c => c.Owner == null && _cellFrames.ContainsKey(c))
            // A body whose walk changed what it read of the values held where the walk does not follow them and of the lost
            // objects would read them otherwise at the next call (П2).
            && !(frame.Hidden && _hiddenVersion != hiddenBefore)
            // A replay hands a fresh copy of an object it creates, while a write through a path in it stays a write of the
            // object of the first walk, which the check at the end of the walk refuses: the copy would keep the write (П3).
            && !(handed.Count > 0 && frame.WritePaths.Count > 0);
        summary = summary with { Frames = [.. free.Select(c => _cellFrames.GetValueOrDefault(c)).OfType<Frame>().Distinct()] };
        // A local function that writes a local it captures changes its caller, which a replay would not do. A body
        // that stopped at a body on the path above it is kept with those bodies (Cut): it holds where they are on the
        // path again.
        if (replayable && !CapturesOf(key.Body).Writes)
        {
            _summaries[key] = summary with { Objects = reached };
            // The summary holds for other objects in the same states when the body changes only objects its arguments
            // and captures reach, and no action of it shows one of them: the views of its actions are shared by
            // every replay, and an object they show is the object of the first walk.
            var given = reached.ToImmutableHashSet<TrackedObject>(ReferenceEqualityComparer.Instance);
            // A write through a path made in it is checked, when the walk ends, against the path and the object of this walk
            // (Н3): a replay with the same key writes the same object through the same path, which that check covers; a
            // replay of the shape writes other objects, which it does not.
            // A body that read or added to the values held where the walk does not follow them, or the lost objects, holds them
            // of the objects of its walk (Н10).
            if (effects.All(e => given.Contains(e.Object)) && frame.WritePaths.Count == 0 && !frame.Hidden
                && !Shows(summary.Body, given, new(ReferenceEqualityComparer.Instance)))
                _shapes[shape] = summary with { Objects = reached };
        }
        return summary;
    }

    /// <summary>The most bodies of one method the walk reads in distinct states before it stops following its calls (ИНВ-5).</summary>
    private const int WalkBudget = 256;

    /// <summary>How many times each body was walked.</summary>
    private readonly Dictionary<SyntaxNode, int> _walks = [];

    /// <summary>The most objects the replays of one body hand out (ИНВ-5, Ж2): a replay past it is a call not followed.</summary>
    private const int CopyBudget = 4096;

    /// <summary>How many objects the replays of each body handed out.</summary>
    private readonly Dictionary<SyntaxNode, int> _copies = [];

    /// <summary>
    /// A replay of <paramref name="summary"/> at <paramref name="call"/>: the writes the body makes into the objects it
    /// was given, as a walk would make them (US-5). An object the body creates and hands out is a fresh copy at each
    /// replay — or, when an action of the body shows it, a value not computed at the call.
    /// </summary>
    private void Replay(Summary summary, SyntaxNode call, ImmutableArray<TrackedObject> reached)
    {
        // The objects of the summary's walk, in the order the key reached them, are these objects in the same order.
        var objects = new Dictionary<TrackedObject, TrackedObject>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < summary.Objects.Length; i++)
        {
            if (!ReferenceEquals(summary.Objects[i], reached[i]))
                objects[summary.Objects[i]] = reached[i];
        }

        // A write through a path the body made is made again on every frame on the path, as the write itself is (Н9): none of
        // them is replayed for other objects, and each holds the cells of those paths.
        foreach (var frame in _frames)
            frame.WritePaths.UnionWith(summary.WritePaths);
        // And so is what it read of the values held where the walk does not follow them, and of the lost objects (П2).
        if (summary.HiddenAt != null)
            TouchHidden();

        FailedValue? failed = summary.HandedShown ? new FailedValue(call, ValueFailureKind.Escaped) : null;
        if (summary.Handed.Count > 0 && failed == null)
        {
            foreach (var original in summary.Handed)
                objects[original] = new TrackedObject(original.Creation);
        }

        // A captured variable or a member read through one leads through a cell of the first walk, which a replay does not
        // make anew: when that way reaches an object the replay maps onto another, the value is not computed at the call (И2).
        bool Stale(TracedValue value) =>
            ValueStore.Reached(Edges(value)).Any(o => objects.ContainsKey(o) || summary.Handed.Contains(o));
        TracedValue Map(TracedValue value) => value switch
        {
            ReferenceValue { Object: var o } when failed != null && summary.Handed.Contains(o) => failed,
            ReferenceValue { Object: var o } when objects.TryGetValue(o, out var mapped) => new ReferenceValue(mapped),
            CapturedValue or DeferredMemberValue or FrozenMemberValue when Stale(value) => new FailedValue(call, ValueFailureKind.Escaped),
            _ => value,
        };

        if (failed == null)
        {
            foreach (var (original, state) in summary.HandedStates)
            {
                var copy = objects[original];
                copy.State = state.Map(Map);
                _objects.Add(copy);
            }
        }

        var writes = summary.MemberWrites.ToLookup<(TrackedObject Object, string Member), TrackedObject, string>(w => w.Object, w => w.Member, ReferenceEqualityComparer.Instance);
        foreach (var (tracked, state) in summary.Effects)
            Write(objects.GetValueOrDefault(tracked, tracked), objects.Count > 0 || failed != null ? state.Map(Map) : state, [.. writes[tracked]]);
        // A write that left a member as it was changed no state, and is made again all the same.
        var changed = summary.Effects.Select(e => e.Object).ToHashSet(ReferenceEqualityComparer.Instance);
        foreach (var group in writes.Where(g => !changed.Contains(g.Key)))
        {
            var tracked = objects.GetValueOrDefault(group.Key, group.Key);
            Write(tracked, tracked.State, [.. group]);
        }
    }

    /// <summary>
    /// <paramref name="value"/> and every value it reads through: the value of a captured variable, the owner of a member
    /// read through one, down to the object.
    /// </summary>
    private static IEnumerable<TracedValue> Edges(TracedValue value)
    {
        for (var depth = 0; depth < 64; depth++)
        {
            yield return value;
            switch (value)
            {
                case CapturedValue captured:
                    value = captured.Cell.Value;
                    break;
                case DeferredMemberValue deferred:
                    value = deferred.Owner;
                    break;
                case FrozenMemberValue frozen:
                    yield return frozen.Value;
                    value = frozen.Path.Owner;
                    break;
                default:
                    yield break;
            }
        }
    }

    /// <summary>The summaries that hold for any objects in the states of their key (И1).</summary>
    private readonly Dictionary<ShapeKey, Summary> _shapes = [];

    /// <summary>
    /// Whether a view of an action of <paramref name="body"/>, at any depth of its calls, reaches one of
    /// <paramref name="objects"/> — through its members, or through a cell or a member read through one on its way: a
    /// replay shares that way with the first walk (Н2). A view that holds more than can be gathered may reach any.
    /// </summary>
    private static bool Shows(TracedBody body, IReadOnlySet<TrackedObject> objects, HashSet<TracedBody> seen)
    {
        if (!seen.Add(body))
            return false;
        foreach (var entry in body.Entries)
        {
            switch (entry)
            {
                case ActionEntry { Action: var action }
                    when HoldingsOf(ViewValues(action)) is var holdings && (!holdings.Complete || holdings.Objects.Any(objects.Contains)):
                    return true;
                case CallEntry { Body: var nested } when Shows(nested, objects, seen):
                    return true;
            }
        }
        return false;
    }

    /// <summary>
    /// A call of a body the walk no longer reads (ИНВ-5, Ж1): what the body could do is not known, and nothing of another
    /// call stands for it. What it does stands at the call as everything it could do, not applied for
    /// <see cref="LinkReason.Repetition"/> (ПР-6, ПР-9, И1): given a collection or a builder of the host, a registration
    /// of every options type a consumer reads, in each phase, and of an authentication scheme of any name; given options,
    /// a registration of them; given the document of a transformer, a transformer of its info. Every object its arguments
    /// and captures reach goes to code the tool does not read at the call; a captured variable it writes is not known.
    /// </summary>
    private static readonly OptionsKind[] NotFollowedKinds =
        [OptionsKind.SwaggerGen, OptionsKind.OpenApi, OptionsKind.MvcJson, OptionsKind.HttpJson, OptionsKind.ApiExplorer];

    private static readonly OptionsPhase[] NotFollowedPhases = [OptionsPhase.Configure, OptionsPhase.PostConfigure];

    private void NotFollowed(
        SyntaxNode call, ConfigurationLink callLink, ImmutableArray<TracedValue> bound, ImmutableArray<TracedValue> captured, Captures captures)
    {
        // What it does depends on the values held where the walk does not follow them, which grow (П2).
        TouchHidden();
        // What the body may take: its arguments and captures, and what a member or an entry of an object they reach holds —
        // a walk of the body reads such a member as it is held (Н4).
        var given = bound.Concat(captured).ToList();
        var held = given.Concat(ValueStore.Reached(given).SelectMany(o => ValuesOf(o.State))).ToList();
        // And every value of the configuration held where the walk does not follow it: the body may read it from any
        // holder — an argument, a capture, a static member (Н6).
        var values = held.Select(ValueStore.Deref).Concat(_hidden).ToList();
        var documents = values.OfType<TransformedDocumentValue>().Select(d => d.Ref).Distinct().ToList();
        if (values.Any(IsConfigurationValue) || documents.Count > 0)
        {
            var name = call switch
            {
                InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member } => member.Name.Identifier.Text,
                InvocationExpressionSyntax { Expression: SimpleNameSyntax simple } => simple.Identifier.Text,
                _ => call.ToString(),
            };
            var link = new ConfigurationLink(LinkKind.Call, call, LinkReason.Repetition, Subjects: [name]);
            var saved = _links;
            _links = _links.Add(callLink);
            // A collection or a builder of the host: the body may register any options type a consumer reads, in either
            // phase — a PostConfigure of it runs after every Configure (ПР-6) — and an authentication scheme of any name,
            // which the security consumer takes before the definitions.
            if (values.Any(v => v is ReceiverValue { Origin.Kind: not OriginKind.Foreign }))
            {
                foreach (var kind in NotFollowedKinds)
                {
                    foreach (var phase in NotFollowedPhases)
                        // Of any name: the document it may declare is none the arguments of the call name (Л3).
                        UnreadRegistration(link, call, name, new OptionsRef(kind, call, phase, AllNames: true));
                }
                RecordWith(link, call, name, ActionKind.SchemeRegistration, [ConfigurationArea.Security], field: null, options: null, []);
                // It may also remove the registrations made so far (ПР-5) and read the options before the configuration
                // ends (ПР-7): a removal of each type and a service provider built at the call, neither proved (Л3) — unless
                // it runs only for other options, which does not run on the host's configuration (ПР-5, Н5).
                foreach (var kind in NotFollowedKinds.Where(_ => !InForeign))
                {
                    _frame.Entries.Add(new EventEntry(new ConfigurationEvent(LinkKind.Removal, kind,
                        new ConfigurationLink(LinkKind.Removal, call, LinkReason.Repetition, Subjects: [name])), _links));
                }
                if (!_configurationEnded && !InForeign)
                {
                    _frame.Entries.Add(new EventEntry(new ConfigurationEvent(LinkKind.Read, null,
                        new ConfigurationLink(LinkKind.Read, call, LinkReason.Repetition, Subjects: [name])), _links));
                }
            }
            // The options it receives: in their own registration, whatever else it may register.
            foreach (var registered in values.Select(OptionsOf).OfType<OptionsRef>().Distinct())
                UnreadRegistration(link, call, name, registered);
            // The document of a transformer it receives: it may set the info of that document.
            foreach (var document in documents)
                RecordWith(link, call, DocumentTransformer, ActionKind.Transformer, [ConfigurationArea.Info], field: null, document, []);
            _links = saved;
        }

        var failure = new FailedValue(call, ValueFailureKind.Escaped);
        // A path at any depth of what it receives may lead elsewhere when a delegate runs (Н3, Н6).
        foreach (var value in held)
            NoteEscapeThroughPath(value, call);
        foreach (var tracked in ValueStore.Reached(bound.Concat(captured)).ToList())
            Write(tracked, tracked.State.Escaped(failure));
        // It may keep what it receives anywhere, and reach every object held where the walk does not follow it (Н10).
        Lose(ValueStore.Reached(bound.Concat(captured)));
        EscapeLost(_ => true, call);
        // A registration proved to configure other options writes nothing of the host's (ПР-5).
        if (!captures.Writes || _configurationEnded || InForeign)
            return;
        // Only a variable it writes: one it reads keeps its value.
        foreach (var symbol in captures.Written)
        {
            for (var i = _frames.Count - 1; i >= 0; i--)
            {
                if (_frames[i].Env.ContainsKey(symbol))
                {
                    SetLocal(_frames[i], symbol, new FailedValue(call, ValueFailureKind.NotStraight), call);
                    break;
                }
            }
        }
    }

    private void BindParameters(SeparatedSyntaxList<ParameterSyntax> parameters, Func<ParameterSyntax, TracedValue> values)
    {
        foreach (var parameter in parameters)
            Bind(parameter, values(parameter));
    }

    private void Bind(ParameterSyntax parameter, TracedValue value)
    {
        var symbol = Model(parameter.SyntaxTree)?.GetDeclaredSymbol(parameter);
        SetLocal(_frame, KeyOf(symbol, parameter.Identifier.Text), Typed(value, symbol?.Type, parameter), parameter);
    }


    // =========================================================================
    // Statements
    // =========================================================================

    /// <summary>An exit from a statement that leaves the code after it: <c>return</c>, <c>throw</c>, <c>break</c>, <c>continue</c>, <c>goto</c>.</summary>
    private sealed record Exit(SyntaxKind Kind, StatementSyntax Node, bool Conditional, string? Label);

    /// <summary>
    /// Walks <paramref name="statements"/> in order. After a statement that may exit under a condition,
    /// the rest of the list is conditional (its link is the exit); after an exit taken always, the rest is
    /// not reached. A forward <c>goto</c> ends at its label: an unconditional one skips the statements
    /// before it, the link of every conditional one to that label ends there, in this list or in a block
    /// nested in it. Returns the exits that leave the list.
    /// </summary>
    private List<Exit> WalkStatements(IEnumerable<StatementSyntax> statements)
    {
        var exits = new List<Exit>();
        var saved = _links;
        var resolvedBefore = _frame.ResolvedLabels.ToHashSet(StringComparer.Ordinal);
        var pushed = new List<(ConfigurationLink Link, string Label, List<(TrackedObject Object, ObjectState State)> States, Dictionary<object, TracedValue> Locals, List<(VariableCell Cell, TracedValue Value)> Pinned)>();
        string? skipUntil = null;
        // The values before the first conditional exit: what the code after it writes may not be written (US-5).
        List<(TrackedObject Object, ObjectState State)>? beforeExit = null;
        Dictionary<object, TracedValue>? localsBeforeExit = null;
        List<(VariableCell Cell, TracedValue Value)>? pinnedBeforeExit = null;
        SyntaxNode? firstExit = null;
        var list = statements.ToList();
        var labels = list.OfType<LabeledStatementSyntax>().Select(l => l.Identifier.Text).ToHashSet(StringComparer.Ordinal);
        // Set when the walk goes on at the label of a conditional goto after an exit taken always: that label is
        // reached by the goto only, so what follows it stays under the goto's condition (ПР-3).
        var onlyByGoto = false;
        foreach (var statement in list)
        {
            if (statement is LabeledStatementSyntax labeled)
            {
                var label = labeled.Identifier.Text;
                if (skipUntil == label)
                    skipUntil = null;
                if (onlyByGoto && skipUntil == null)
                {
                    // Reached by the goto only: its link and its condition go on (ПР-3).
                    onlyByGoto = false;
                    _frame.SeenLabels.Add(label);
                }
                else
                {
                    ReachLabel(label);
                    // The paths of the gotos to it meet here: what was written between a goto and the label may not
                    // have been written; what follows the label is written on every path (US-5).
                    foreach (var entry in pushed.Where(p => p.Label == label).ToList())
                    {
                        ConditionalizeSince(entry.States, entry.Locals, entry.Pinned, entry.Link.Node);
                        pushed.Remove(entry);
                    }
                }
            }

            // After an unconditional forward goto, the statements before its label are not reached.
            if (skipUntil != null)
                continue;

            var leaving = WalkStatement(statement);

            // A label reached inside the statement ends the links of the gotos to it.
            foreach (var entry in pushed.Where(p => _frame.ResolvedLabels.Contains(p.Label)).ToList())
            {
                _links = _links.Remove(entry.Link);
                ConditionalizeSince(entry.States, entry.Locals, entry.Pinned, entry.Link.Node);
                pushed.Remove(entry);
            }

            var reachable = true;
            foreach (var exit in leaving)
            {
                exits.Add(exit);
                var forward = exit.Kind == SyntaxKind.GotoStatement && exit.Label != null && !_frame.SeenLabels.Contains(exit.Label);
                if (!exit.Conditional)
                {
                    if (forward)
                        skipUntil = exit.Label;
                    else
                        reachable = false;
                    continue;
                }

                var link = LinkProof.Conditional(LinkKind.AfterExit, exit.Node);
                _links = _links.Add(link);
                if (forward)
                {
                    if (!_frame.PendingGotos.TryGetValue(exit.Label!, out var links))
                        _frame.PendingGotos[exit.Label!] = links = [];
                    links.Add(link);
                    pushed.Add((link, exit.Label!, Snapshot(), new Dictionary<object, TracedValue>(_frame.Env, _frame.Env.Comparer), PinnedSnapshot()));
                }
                else
                {
                    beforeExit ??= Snapshot();
                    localsBeforeExit ??= new Dictionary<object, TracedValue>(_frame.Env, _frame.Env.Comparer);
                    pinnedBeforeExit ??= PinnedSnapshot();
                    firstExit ??= exit.Node;
                }
            }

            if (!reachable)
            {
                // A conditional goto to a label further down still reaches it: the walk goes on at the nearest such
                // label in the list, the code before it not reached; a later one is reached from there in its turn.
                if (pushed.Where(p => labels.Contains(p.Label) && !_frame.SeenLabels.Contains(p.Label))
                        .OrderBy(p => list.FindIndex(l => l is LabeledStatementSyntax labeled && labeled.Identifier.Text == p.Label))
                        .FirstOrDefault() is { Label: { } pending })
                {
                    skipUntil = pending;
                    onlyByGoto = true;
                    continue;
                }
                break;
            }
        }

        // A goto whose label this list reached does not leave it.
        exits.RemoveAll(e => e.Kind == SyntaxKind.GotoStatement && e.Label != null
                             && _frame.ResolvedLabels.Contains(e.Label) && !resolvedBefore.Contains(e.Label));
        _links = saved;
        // A goto whose label this list does not reach, and an exit, leave the rest of the list conditional.
        foreach (var entry in pushed)
            ConditionalizeSince(entry.States, entry.Locals, entry.Pinned, entry.Link.Node);
        if (beforeExit != null)
            ConditionalizeSince(beforeExit, localsBeforeExit!, pinnedBeforeExit!, firstExit!);
        return exits;
    }

    /// <summary>
    /// What was written since <paramref name="states"/> and <paramref name="locals"/> were taken may not have been
    /// written: the objects and the locals of the store it changed are conditional from there (US-5).
    /// </summary>
    private void ConditionalizeSince(
        List<(TrackedObject Object, ObjectState State)> states, Dictionary<object, TracedValue> locals, List<(VariableCell Cell, TracedValue Value)> pinned, SyntaxNode node)
    {
        Conditionalize(states);
        ConditionalizePinned(pinned, node);
        foreach (var (key, value) in _frame.Env.ToList())
        {
            if (locals.TryGetValue(key, out var previous) && !Equals(previous, value)
                && (ValueStore.IsStored(previous) || ValueStore.IsStored(value)))
                SetLocal(_frame, key, ConditionalValue(key, previous, value), place: null);
        }
    }

    /// <summary>A label is reached: the links of the conditional gotos to it end here.</summary>
    private void ReachLabel(string label)
    {
        _frame.SeenLabels.Add(label);
        if (!_frame.PendingGotos.Remove(label, out var links))
            return;
        foreach (var link in links)
            _links = _links.Remove(link);
        _frame.ResolvedLabels.Add(label);
    }

    private List<Exit> WalkStatement(StatementSyntax statement)
    {
        switch (statement)
        {
            case BlockSyntax block:
                return WalkStatements(block.Statements);

            case LocalFunctionStatementSyntax:
                // A local function runs where it is called.
                return [];

            case LocalDeclarationStatementSyntax declaration:
                Declare(declaration.Declaration);
                return [];

            case ExpressionStatementSyntax expression:
                Eval(expression.Expression);
                return [];

            case ReturnStatementSyntax ret:
                // The value is not traced; the calls in it run.
                if (ret.Expression is { } value)
                    Eval(value);
                return [new Exit(SyntaxKind.ReturnStatement, ret, Conditional: false, null)];

            case ThrowStatementSyntax thrown:
                if (thrown.Expression != null)
                    Eval(thrown.Expression);
                return [new Exit(SyntaxKind.ThrowStatement, thrown, Conditional: false, null)];

            case BreakStatementSyntax brk:
                return [new Exit(SyntaxKind.BreakStatement, brk, Conditional: false, null)];

            case ContinueStatementSyntax cont:
                return [new Exit(SyntaxKind.ContinueStatement, cont, Conditional: false, null)];

            case GotoStatementSyntax jump:
                return [new Exit(
                    jump.IsKind(SyntaxKind.GotoStatement) ? SyntaxKind.GotoStatement : SyntaxKind.GotoCaseStatement,
                    jump, Conditional: false, (jump.Expression as IdentifierNameSyntax)?.Identifier.Text)];

            case LabeledStatementSyntax labeled:
                return WalkStatement(labeled.Statement);

            case IfStatementSyntax ifStatement:
            {
                Eval(ifStatement.Condition);
                var exits = Conditionally(LinkKind.IfBranch, ifStatement.Statement, () => WalkStatement(ifStatement.Statement));
                if (ifStatement.Else is { } elseClause)
                    exits.AddRange(Conditionally(LinkKind.ElseBranch, elseClause, () => WalkStatement(elseClause.Statement)));
                return AsConditional(exits);
            }

            case SwitchStatementSyntax switchStatement:
            {
                Eval(switchStatement.Expression);
                var exits = new List<Exit>();
                foreach (var section in switchStatement.Sections)
                    exits.AddRange(Conditionally(LinkKind.CaseLabel, section, () => WalkStatements(section.Statements)));
                // break and goto case end at the switch; the rest leave it under the condition of its section.
                return AsConditional(exits.Where(e => e.Kind is not (SyntaxKind.BreakStatement or SyntaxKind.GotoCaseStatement)));
            }

            case WhileStatementSyntax loop:
                Eval(loop.Condition);
                return Loop(loop.Statement, () => WalkStatement(loop.Statement));

            case ForStatementSyntax loop:
                if (loop.Declaration != null)
                    Declare(loop.Declaration);
                foreach (var initializer in loop.Initializers)
                    Eval(initializer);
                if (loop.Condition != null)
                    Eval(loop.Condition);
                return Loop(loop.Statement, () =>
                {
                    var inner = WalkStatement(loop.Statement);
                    foreach (var incrementor in loop.Incrementors)
                        Eval(incrementor);
                    return inner;
                });

            case CommonForEachStatementSyntax loop:
                Eval(loop.Expression);
                return Loop(loop.Statement, () => WalkStatement(loop.Statement));

            case DoStatementSyntax loop:
            {
                // The body runs at least once; a break or continue ends at the loop. The condition runs
                // only when the body did not break out: under the condition of a conditional break, never
                // after an unconditional one.
                var exits = WalkStatement(loop.Statement);
                var breaks = exits.Where(e => e.Kind == SyntaxKind.BreakStatement).ToList();
                if (breaks.Count == 0)
                    Eval(loop.Condition);
                else if (breaks.All(b => b.Conditional))
                    Conditionally(LinkKind.AfterExit, breaks[0].Node, () => Eval(loop.Condition));
                return exits.Where(e => e.Kind is not (SyntaxKind.BreakStatement or SyntaxKind.ContinueStatement)).ToList();
            }

            case TryStatementSyntax tryStatement:
            {
                var exits = WalkStatements(tryStatement.Block.Statements);
                foreach (var catchClause in tryStatement.Catches)
                {
                    exits.AddRange(AsConditional(Conditionally(LinkKind.Catch, catchClause, () =>
                    {
                        if (catchClause.Filter != null)
                            Eval(catchClause.Filter.FilterExpression);
                        return WalkStatements(catchClause.Block.Statements);
                    })));
                }

                if (tryStatement.Finally != null)
                    exits.AddRange(WalkStatements(tryStatement.Finally.Block.Statements));
                return exits;
            }

            case UsingStatementSyntax usingStatement:
                if (usingStatement.Declaration != null)
                    Declare(usingStatement.Declaration);
                if (usingStatement.Expression != null)
                    Eval(usingStatement.Expression);
                return WalkStatement(usingStatement.Statement);

            case LockStatementSyntax lockStatement:
                Eval(lockStatement.Expression);
                return WalkStatement(lockStatement.Statement);

            case CheckedStatementSyntax checkedStatement:
                return WalkStatements(checkedStatement.Block.Statements);

            case UnsafeStatementSyntax unsafeStatement:
                return WalkStatements(unsafeStatement.Block.Statements);

            case FixedStatementSyntax fixedStatement:
                Declare(fixedStatement.Declaration);
                return WalkStatement(fixedStatement.Statement);

            case YieldStatementSyntax yield:
                if (yield.Expression != null)
                    Eval(yield.Expression);
                return [];

            default:
                foreach (var expression in statement.ChildNodes().OfType<ExpressionSyntax>())
                    Eval(expression);
                return [];
        }
    }

    /// <summary>The body of a loop: conditional; a break or continue ends at the loop.</summary>
    private List<Exit> Loop(StatementSyntax body, Func<List<Exit>> walk) =>
        AsConditional(Conditionally(LinkKind.LoopBody, body, walk)
            .Where(e => e.Kind is not (SyntaxKind.BreakStatement or SyntaxKind.ContinueStatement)));

    private static List<Exit> AsConditional(IEnumerable<Exit> exits) =>
        exits.Select(e => e with { Conditional = true }).ToList();

    private void Declare(VariableDeclarationSyntax declaration)
    {
        foreach (var variable in declaration.Variables)
        {
            var symbol = Model(variable.SyntaxTree)?.GetDeclaredSymbol(variable) as ILocalSymbol;
            var value = variable.Initializer is { } initializer
                ? Stored(initializer.Value, Typed(Eval(initializer.Value), symbol?.Type, variable), variable)
                : TracedValue.Unknown;
            SetLocal(_frame, KeyOf(symbol, variable.Identifier.Text), value, variable);
        }
    }

    /// <summary>
    /// Runs <paramref name="walk"/> under a conditional link of <paramref name="kind"/> at
    /// <paramref name="node"/>. A local the conditional code assigns is unknown after it: the assignment
    /// may not have run.
    /// </summary>
    private T Conditionally<T>(LinkKind kind, SyntaxNode node, Func<T> walk)
    {
        var savedLinks = _links;
        var savedEnded = _configurationEnded;
        var before = new Dictionary<object, TracedValue>(_frame.Env, _frame.Env.Comparer);
        var states = Snapshot();
        var pinned = PinnedSnapshot();
        _links = _links.Add(LinkProof.Conditional(kind, node));
        try
        {
            return walk();
        }
        finally
        {
            // A Build() that may not run does not end the configuration.
            _configurationEnded = savedEnded;
            _links = savedLinks;
            foreach (var (key, value) in _frame.Env.ToList())
            {
                if (!before.TryGetValue(key, out var previous) || !Equals(previous, value))
                    SetLocal(_frame, key, ConditionalValue(key, previous, value), place: null);
            }
            Conditionalize(states);
            ConditionalizePinned(pinned, node);
        }
    }

    private void Conditionally(LinkKind kind, SyntaxNode node, Action walk) =>
        Conditionally(kind, node, () =>
        {
            walk();
            return 0;
        });

    // =========================================================================
    // Expressions
    // =========================================================================

    private TracedValue Eval(ExpressionSyntax expression)
    {
        switch (expression)
        {
            case ParenthesizedExpressionSyntax paren:
                return Eval(paren.Expression);

            case CastExpressionSyntax cast:
                return Eval(cast.Expression);

            case PostfixUnaryExpressionSyntax bang when bang.IsKind(SyntaxKind.SuppressNullableWarningExpression):
                return Eval(bang.Operand);

            case AnonymousFunctionExpressionSyntax:
                // A lambda runs where it is called or registered.
                return TracedValue.Unknown;

            case IdentifierNameSyntax identifier:
                return Lookup(identifier);

            case InvocationExpressionSyntax invocation:
                return EvalInvocation(invocation);

            case MemberAccessExpressionSyntax member:
                return EvalMemberAccess(member, Eval(member.Expression));

            case MemberBindingExpressionSyntax binding:
                return EvalMember(binding, binding.Name.Identifier.Text, _conditionalReceiver);

            case ConditionalAccessExpressionSyntax access:
            {
                var receiver = Eval(access.Expression);
                var savedReceiver = _conditionalReceiver;
                Conditionally(LinkKind.ConditionalAccess, access.WhenNotNull, () =>
                {
                    _conditionalReceiver = receiver;
                    Eval(access.WhenNotNull);
                });
                _conditionalReceiver = savedReceiver;
                return TracedValue.Unknown;
            }

            case ConditionalExpressionSyntax ternary:
            {
                Eval(ternary.Condition);
                var whenTrue = Conditionally(LinkKind.ConditionalArm, ternary.WhenTrue, () => Eval(ternary.WhenTrue));
                var whenFalse = Conditionally(LinkKind.ConditionalArm, ternary.WhenFalse, () => Eval(ternary.WhenFalse));
                return Equals(whenTrue, whenFalse) ? whenTrue : TracedValue.Unknown;
            }

            case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.LogicalAndExpression) || binary.IsKind(SyntaxKind.LogicalOrExpression):
                Eval(binary.Left);
                Conditionally(LinkKind.LogicalRight, binary.Right, () => Eval(binary.Right));
                return TracedValue.Unknown;

            case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.CoalesceExpression):
                Eval(binary.Left);
                Conditionally(LinkKind.CoalesceRight, binary.Right, () => Eval(binary.Right));
                return TracedValue.Unknown;

            case SwitchExpressionSyntax switchExpression:
            {
                Eval(switchExpression.GoverningExpression);
                foreach (var arm in switchExpression.Arms)
                {
                    Conditionally(LinkKind.SwitchArm, arm, () =>
                    {
                        if (arm.WhenClause != null)
                            Eval(arm.WhenClause.Condition);
                        Eval(arm.Expression);
                    });
                }
                return TracedValue.Unknown;
            }

            case AssignmentExpressionSyntax assignment:
                return EvalAssignment(assignment);

            case BaseObjectCreationExpressionSyntax creation:
                return EvalCreation(creation);

            case ThisExpressionSyntax:
                return TracedValue.Unknown;

            default:
            {
                // An expression the walk does not trace — an array, a collection, a tuple, an anonymous object: a value of
                // the configuration in it is held where the walk does not follow it (Н6).
                var parts = new List<TracedValue>();
                foreach (var child in expression.ChildNodes())
                {
                    switch (child)
                    {
                        case ExpressionSyntax inner:
                            parts.Add(Eval(inner));
                            break;
                        case ArgumentListSyntax or BracketedArgumentListSyntax or ArgumentSyntax:
                            foreach (var nested in child.DescendantNodes(n => n is not ExpressionSyntax).OfType<ExpressionSyntax>())
                                parts.Add(Eval(nested));
                            break;
                        // A member of an anonymous object, an element of a collection expression (Н10).
                        case AnonymousObjectMemberDeclaratorSyntax declarator:
                            parts.Add(Eval(declarator.Expression));
                            break;
                        case ExpressionElementSyntax element:
                            parts.Add(Eval(element.Expression));
                            break;
                        case SpreadElementSyntax spread:
                            parts.Add(Eval(spread.Expression));
                            break;
                    }
                }
                Hide(parts);
                return TracedValue.Unknown;
            }
        }
    }

    private TracedValue EvalAssignment(AssignmentExpressionSyntax assignment)
    {
        if (assignment.IsKind(SyntaxKind.CoalesceAssignmentExpression))
        {
            // The write happens only when the member is null: a field write under the condition of ??=.
            Conditionally(LinkKind.CoalesceRight, assignment.Right, () =>
            {
                var written = Eval(assignment.Right);
                if (assignment.Left is MemberAccessExpressionSyntax)
                {
                    WriteMember(assignment, written);
                    RecordFieldWrite(assignment, assignment.Left);
                }
                else if (LocalKey(assignment.Left) == null)
                    Hide([written]);
            });
            if (LocalKey(assignment.Left) is { } coalesced)
                SetLocal(_frame, coalesced, ValueStore.IsStored(_frame.Env.GetValueOrDefault(coalesced))
                    ? new FailedValue(assignment, ValueFailureKind.ConditionalWrite)
                    : TracedValue.Unknown, assignment);
            return TracedValue.Unknown;
        }

        var value = Eval(assignment.Right);
        if (LocalKey(assignment.Left) is { } key)
        {
            if (ForgetCaptured(assignment.Left))
                return value;
            var symbol = Model(assignment.Left.SyntaxTree)?.GetSymbolInfo(assignment.Left).Symbol;
            SetLocal(_frame, key, assignment.IsKind(SyntaxKind.SimpleAssignmentExpression)
                ? Stored(assignment.Right, value, assignment, TypeOf(symbol))
                : TracedValue.Unknown, assignment);
            return value;
        }

        if (assignment.Left is MemberAccessExpressionSyntax)
        {
            WriteMember(assignment, value);
            RecordFieldWrite(assignment, assignment.Left);
        }
        else if (assignment.Left is ElementAccessExpressionSyntax element)
        {
            Eval(element.Expression);
            foreach (var argument in element.ArgumentList.Arguments)
                Eval(argument.Expression);
            WriteEntry(assignment, element, value);
        }
        else
        {
            // A field or a property named alone, or any other target: a place the walk does not follow (Н6).
            if (assignment.Left is not IdentifierNameSyntax)
                Eval(assignment.Left);
            Hide([value]);
        }
        return value;
    }

    private TracedValue EvalCreation(BaseObjectCreationExpressionSyntax creation)
    {
        // What a constructor receives, and what the initializer of an object the walk does not follow gives it, is held
        // where the walk does not follow it (Н6).
        var held = new List<TracedValue>();
        if (creation.ArgumentList != null)
        {
            foreach (var argument in creation.ArgumentList.Arguments)
                held.Add(Eval(argument.Expression));
        }
        Hide(held);

        var type = Model(creation.SyntaxTree)?.GetTypeInfo(creation).Type as INamedTypeSymbol;
        if (ValueStore.IsTracked(creation, type))
            return Create(creation);

        if (creation.Initializer != null)
        {
            held.Clear();
            foreach (var expression in creation.Initializer.Expressions)
                held.Add(Eval(expression is AssignmentExpressionSyntax member ? member.Right : expression));
            Hide(held);
        }

        var name = type is { TypeKind: not TypeKind.Error }
            ? type.Name
            : creation is ObjectCreationExpressionSyntax explicitCreation ? TypeSyntaxHelper.GetUnqualifiedTypeName(explicitCreation.Type) : string.Empty;
        if (name is "OptionsWrapper")
            return new DetachedOptionsValue();
        if (name is "ServiceCollection")
            return new ReceiverValue(ReceiverKind.Services, new Origin(OriginKind.Foreign, creation), Provenance.Through(creation, null));
        if (type is { TypeKind: TypeKind.Class } && ConfigurationSurface.IsDeclaredInSource(type))
            return new ObjectValue(type, type.Name, creation);
        return TracedValue.Unknown;
    }

    private TracedValue Lookup(IdentifierNameSyntax identifier)
    {
        var symbol = Model(identifier.SyntaxTree)?.GetSymbolInfo(identifier).Symbol;
        var key = KeyOf(symbol, identifier.Identifier.Text);
        if (_frame.Env.TryGetValue(key, out var value))
            return CapturedByDelegate(_frame, key, symbol, value);

        // A Program.cs given without the declaration of its builder still names the host's.
        if (symbol == null && identifier.Identifier.Text == ConfigurationSurface.ConventionalBuilderName)
            return new ReceiverValue(ReceiverKind.ApplicationBuilder, Origin.Host, Provenance.Through(identifier, null));

        // A local function reads the locals of the body it is declared in.
        if (symbol is ILocalSymbol or IParameterSymbol)
        {
            for (var i = _frames.Count - 2; i >= 0; i--)
            {
                if (_frames[i].Env.TryGetValue(symbol, out var captured))
                    return CapturedByDelegate(_frames[i], symbol, symbol, captured);
            }
        }

        return Typed(TracedValue.Unknown, TypeOf(symbol), identifier);
    }

    private TracedValue EvalMemberAccess(MemberAccessExpressionSyntax member, TracedValue receiver) =>
        EvalMember(member, member.Name.Identifier.Text, receiver);

    /// <summary>The value of the member <paramref name="name"/> of <paramref name="receiver"/> at <paramref name="node"/>.</summary>
    private TracedValue EvalMember(ExpressionSyntax node, string name, TracedValue receiver)
    {
        switch (receiver)
        {
            case ReceiverValue { Kind: ReceiverKind.ApplicationBuilder } builder
                when ConfigurationSurface.ApplicationBuilderMembers.TryGetValue(name, out var kind):
                return new ReceiverValue(kind, builder.Origin, Provenance.Through(node, builder.From));

            case OptionsValue options when ConfigurationSurface.JsonSerializerMembers.Contains(name)
                                           && options.Ref.Kind is OptionsKind.MvcJson or OptionsKind.HttpJson or OptionsKind.JsonUnknownContext:
                return new NestedOptionsValue(options.Ref, name, Provenance.Through(node, options.From));
        }

        // A member of an object a delegate reads through a captured variable is read as the configuration leaves
        // the object (ПР-7); any other member of an object the walk follows, as its last write gave it (US-5).
        var resolved = DerefOrLose(receiver);
        if (receiver is CapturedValue or DeferredMemberValue or FrozenMemberValue && resolved is ReferenceValue)
            return new DeferredMemberValue(receiver, name);
        if (resolved is ReferenceValue { Object: var owner })
        {
            var state = owner.State;
            if (state.Member(name) is { } member)
                return AfterPathWrite(owner, name, member.Value, member.Place);
            if (state.Failure != null)
                return AfterPathWrite(owner, name, state.Failure, node);
        }

        if (OnMemberRead(node, name, receiver) is { } read)
            return read;

        var symbol = Model(node.SyntaxTree)?.GetSymbolInfo(node).Symbol;
        return Typed(TracedValue.Unknown, TypeOf(symbol), node);
    }

    // =========================================================================
    // Invocations
    // =========================================================================

    private TracedValue EvalInvocation(InvocationExpressionSyntax invocation)
    {
        var value = EvalCall(invocation);

        // A variable passed by ref or out may hold another value after the call.
        foreach (var argument in invocation.ArgumentList.Arguments)
        {
            if (argument.RefKindKeyword.IsKind(SyntaxKind.RefKeyword) || argument.RefKindKeyword.IsKind(SyntaxKind.OutKeyword))
                Forget(argument.Expression, invocation);
        }
        return value;
    }

    /// <summary>
    /// The variable <paramref name="target"/> may now hold a value the walk does not know: a local of the
    /// current body, or one a local function captures from the body that declares it.
    /// </summary>
    private void Forget(ExpressionSyntax target, SyntaxNode call)
    {
        if (ForgetCaptured(target, call) || LocalKey(target) is not { } key)
            return;
        var symbol = Model(target.SyntaxTree)?.GetSymbolInfo(target).Symbol;
        // A variable of the store passed by reference may hold another object after the call (US-5).
        SetLocal(_frame, key, ValueStore.IsStored(_frame.Env.GetValueOrDefault(key)) || ValueStore.IsTrackedType(TypeOf(symbol))
            ? new FailedValue(call, ValueFailureKind.ByReference)
            : Typed(TracedValue.Unknown, TypeOf(symbol), target), call);
    }

    /// <summary>
    /// A write in a local function to a local it captures from the body that declares it: that body's
    /// value becomes unknown, the replacement may run. Returns whether the variable was captured.
    /// </summary>
    private bool ForgetCaptured(ExpressionSyntax target, SyntaxNode? place = null)
    {
        if (target is not IdentifierNameSyntax identifier
            || Model(identifier.SyntaxTree)?.GetSymbolInfo(identifier).Symbol is not { } symbol
            || symbol is not (ILocalSymbol or IParameterSymbol)
            || _frame.Env.ContainsKey(symbol))
            return false;
        for (var i = _frames.Count - 2; i >= 0; i--)
        {
            if (_frames[i].Env.ContainsKey(symbol))
            {
                SetLocal(_frames[i], symbol, ValueStore.IsStored(_frames[i].Env[symbol])
                    ? new FailedValue(place ?? identifier, ValueFailureKind.NotStraight)
                    : Typed(TracedValue.Unknown, TypeOf(symbol), identifier), place ?? identifier);
                return true;
            }
        }
        return false;
    }

    private TracedValue EvalCall(InvocationExpressionSyntax invocation)
    {
        var receiver = invocation.Expression switch
        {
            MemberAccessExpressionSyntax member => Eval(member.Expression),
            MemberBindingExpressionSyntax => _conditionalReceiver,
            _ => TracedValue.Unknown,
        };

        var symbol = MethodOf(invocation);
        receiver = StaticExtensionReceiver(invocation, symbol, receiver);
        var (tracedKind, tracedOptions) = Traced(receiver);
        if (ConfigurationSurface.Recognize(invocation, symbol, tracedKind, tracedOptions) is { } surface)
            return EvalSurfaceCall(invocation, surface, receiver, symbol);

        if (TryProjectCall(invocation, symbol, receiver, out var returned))
            return returned;

        return EvalOtherCall(invocation, symbol, receiver);
    }

    /// <summary>
    /// The receiver of an extension method called in its static form (<c>JwtBearerExtensions.AddJwtBearer(builder, …)</c>):
    /// its first argument, as the bound symbol says, or — without a symbol — when the first argument is
    /// a traced receiver the name is a call of the surface on.
    /// </summary>
    private TracedValue StaticExtensionReceiver(InvocationExpressionSyntax invocation, IMethodSymbol? symbol, TracedValue receiver)
    {
        if (invocation.Expression is not MemberAccessExpressionSyntax || invocation.ArgumentList.Arguments is not [var first, ..])
            return receiver;
        if (symbol is { IsExtensionMethod: true, ReducedFrom: null })
            return Peek(first.Expression) is var bound and not UnknownValue ? bound : receiver;
        if (symbol == null && receiver is UnknownValue && Peek(first.Expression) is var traced and (ReceiverValue or OptionsValue)
            && Traced(traced).Kind is { } kind
            && ConfigurationSurface.MethodName(invocation.Expression) is { } name
            && ConfigurationSurface.Find(kind, name) != null)
            return traced;
        return receiver;
    }

    /// <summary>A call that is neither of the surface nor of the project: a method of another assembly, or one that does not bind.</summary>
    private TracedValue EvalOtherCall(InvocationExpressionSyntax invocation, IMethodSymbol? symbol, TracedValue receiver)
    {
        var name = ConfigurationSurface.MethodName(invocation.Expression);

        // A change of the converters of JSON options is a write of the JSON setting, in execution order.
        if (name is "Add" or "Insert" or "Clear" or "Remove" or "RemoveAt"
            && invocation.Expression is MemberAccessExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "Converters" } converters })
        {
            foreach (var argument in invocation.ArgumentList.Arguments)
                Eval(argument.Expression);
            RecordFieldWrite(invocation, converters, invocation.ArgumentList.Arguments.Select(a => ObjectView.Of(a.Expression)).ToList());
            return TracedValue.Unknown;
        }

        // A configuration call that does not bind on a receiver the walk did not trace is not recognized
        // by its name (ПР-8) — unless a compiler error of the binding class stands on it or its receiver
        // chain: then it is the configuration node that failed to bind, not applied for that reason.
        if (symbol == null && name != null && ConfigurationSurface.IsSurfaceName(name)
            && ConfigurationSurface.ListedCalls.Contains(name)
            && BindingInputAt(invocation, receiver) is { Attributed: true } binding)
        {
            var link = new ConfigurationLink(LinkKind.Call, invocation, LinkReason.Binding, Input: binding.Input);
            UnboundListedCall(invocation, name, link);
            return TracedValue.Unknown;
        }

        // Code the tool does not read may keep what it receives anywhere (Н6).
        Hide(invocation.ArgumentList.Arguments.Select(a => Eval(a.Expression)).ToList());

        // A change of a dictionary the walk follows (the scopes of a flow); an object handed to code the tool
        // does not read may be changed there in any way (US-5).
        ChangeTracked(invocation, name, receiver);
        EscapeArguments(invocation);

        if (name == ConfigurationSurface.BuildMethodName
            && receiver is ReceiverValue { Kind: ReceiverKind.ApplicationBuilder or ReceiverKind.HostBuilder or ReceiverKind.WebHostBuilder })
            _configurationEnded = true;

        // Options.Create(value) wraps an object of its own, not the options of the host.
        if (name == "Create" && (symbol?.ContainingType is { Name: "Options" } options
                                     ? options.ContainingNamespace?.ToDisplayString() == "Microsoft.Extensions.Options"
                                     : symbol == null && invocation.Expression is MemberAccessExpressionSyntax { Expression: var owner } && LastName(owner) == "Options"))
            return new DetachedOptionsValue();

        if (BuilderFactory(invocation, symbol) is { } factory)
            return new ReceiverValue(factory, Origin.Host, Provenance.Through(invocation, null));

        // A known method of the framework on a collection returns the same collection; what any other
        // method returns has an untracked origin (ПР-5).
        if (receiver is ReceiverValue { Kind: ReceiverKind.Services } services && name != null
            && ConfigurationSurface.SameCollectionReturns.Contains(name)
            && (symbol == null || symbol.ReturnType is { } returnType && ConfigurationSurface.KindOfType(returnType) == ReceiverKind.Services))
            return services with { From = Provenance.Through(invocation, services.From) };

        // A method of the framework on a host builder that returns a builder of the same kind
        // (web.UseKestrel(), host.ConfigureLogging(…)) returns that builder: its origin stays the host's.
        if (receiver is ReceiverValue { Kind: ReceiverKind.WebHostBuilder or ReceiverKind.HostBuilder } host
            && symbol?.ReturnType is { } builderType && ConfigurationSurface.KindOfType(builderType) == host.Kind)
            return host with { From = Provenance.Through(invocation, host.From) };

        return Typed(TracedValue.Unknown, symbol?.ReturnType, invocation);
    }

    /// <summary>
    /// A listed configuration call that failed to bind: an action not applied for the binding reason, with
    /// the delegates of a registration read under the same link so their calls are named.
    /// </summary>
    private void UnboundListedCall(InvocationExpressionSyntax invocation, string name, ConfigurationLink link)
    {
        _reached.Add(invocation);
        var saved = _links;
        _links = _links.Add(link);
        try
        {
            var implied = ConfigurationSurface.Find(ReceiverKind.Services, name)?.ImpliedOptions
                          ?? ConfigurationSurface.Find(ReceiverKind.MvcBuilder, name)?.ImpliedOptions
                          ?? ConfigurationSurface.Find(ReceiverKind.ApiVersioningBuilder, name)?.ImpliedOptions;
            var areas = ConfigurationSurface.AreaOfName(name) is { } area ? [area] : implied is { } kind ? ConfigurationSurface.AreasOf(kind) : [];
            var options = implied is { } impliedKind ? new OptionsRef(impliedKind, invocation, OptionsPhase.Configure) : null;
            if (ConfigurationSurface.AreaOfName(name) != null || options == null)
                Record(invocation, name, ActionKind.Call, areas, field: null, options, Views(invocation));

            foreach (var argument in invocation.ArgumentList.Arguments)
            {
                if (options != null && ObjectView.Strip(argument.Expression) is AnonymousFunctionExpressionSyntax lambda)
                    WalkDelegateBody(lambda, new OptionsValue(options, Provenance.Through(invocation, null)));
                else
                    Eval(argument.Expression);
            }
        }
        finally
        {
            _links = saved;
        }
    }

    /// <summary>The kind of host builder a static factory call creates (<c>WebApplication.CreateBuilder(args)</c>), or <see langword="null"/>.</summary>
    private static ReceiverKind? BuilderFactory(InvocationExpressionSyntax invocation, IMethodSymbol? symbol)
    {
        string? name = symbol is { IsStatic: true, ContainingType: { } type }
            ? $"{type.Name}.{symbol.Name}"
            : invocation.Expression is MemberAccessExpressionSyntax member
                ? $"{LastName(member.Expression)}.{member.Name.Identifier.Text}"
                : null;
        return name != null && ConfigurationSurface.BuilderFactories.TryGetValue(name, out var kind) ? kind : null;
    }

    private static string? LastName(ExpressionSyntax expression) => expression switch
    {
        IdentifierNameSyntax id => id.Identifier.Text,
        MemberAccessExpressionSyntax member => member.Name.Identifier.Text,
        _ => null,
    };

    // =========================================================================
    // The surface
    // =========================================================================

    private TracedValue EvalSurfaceCall(InvocationExpressionSyntax invocation, SurfaceCall surface, TracedValue receiver, IMethodSymbol? symbol)
    {
        _reached.Add(invocation);
        var saved = _links;
        try
        {
            // An argument chosen by a condition makes the whole registration conditional: its link is the choice.
            foreach (var argument in invocation.ArgumentList.Arguments)
            {
                if (IsChoice(ObjectView.Strip(argument.Expression)) is { } choice)
                    _links = _links.Add(LinkProof.Conditional(LinkKind.ArgumentChoice, choice));
            }

            _links = _links.AddRange(RegistrationLinks(invocation, surface, receiver, symbol));
            return EvalSurfaceKind(invocation, surface, receiver, symbol);
        }
        finally
        {
            _links = saved;
        }
    }

    private TracedValue EvalSurfaceKind(InvocationExpressionSyntax invocation, SurfaceCall surface, TracedValue receiver, IMethodSymbol? symbol)
    {
        var provenance = Provenance.Through(invocation, receiver.Provenance);
        switch (surface.Kind)
        {
            case SurfaceKind.ConfigurationCall:
            {
                // A call on options that are not those of a registration (an options object made apart) is
                // not a configuration of the document: it is not read (ПР-8).
                if (surface.Entry.Receiver == ReceiverKind.Options && receiver is not OptionsValue)
                {
                    EvalArguments(invocation, delegates: false);
                    break;
                }
                var options = (receiver as OptionsValue)?.Ref;
                EvalArguments(invocation, delegates: false);
                Record(invocation, surface.Name, ActionKind.Call, [surface.Entry.Area!.Value], field: null, options,
                    Views(invocation));
                break;
            }

            case SurfaceKind.Registration:
                EvalRegistration(invocation, surface, receiver, symbol, provenance);
                break;

            case SurfaceKind.HostRegistration:
                EvalHostRegistration(invocation, surface, receiver, symbol);
                break;

            case SurfaceKind.FilterOrTransformer:
                if (surface.Name == DocumentTransformer && receiver is OptionsValue { Ref.Kind: OptionsKind.OpenApi } openApi)
                {
                    Record(invocation, surface.Name, ActionKind.Filter, [], field: null, openApi.Ref, []);
                    EvalDocumentTransformer(invocation, openApi.Ref);
                    break;
                }
                EvalArguments(invocation, delegates: false);
                Record(invocation, surface.Name, ActionKind.Filter, [], field: null, (receiver as OptionsValue)?.Ref, []);
                break;

            default:
                if (!OnSurfaceCall(invocation, surface, receiver, symbol))
                    EvalArguments(invocation, delegates: false);
                break;
        }

        return surface.Entry.Result is { } result && receiver is ReceiverValue owner
            ? new ReceiverValue(result, owner.Origin, provenance,
                surface.Kind == SurfaceKind.Builder ? surface.Options : owner.Options,
                surface.Kind == SurfaceKind.Builder ? OptionsBinding.BuilderName(invocation, surface, symbol, _compilation) : owner.Name)
            : surface.Entry.Result == ReceiverKind.ServiceProvider ? new ServiceProviderValue(provenance) : TracedValue.Unknown;
    }

    private const string DocumentTransformer = "AddDocumentTransformer";

    /// <summary>
    /// A document transformer of <c>AddOpenApi</c>. A lambda is the built-in transformer: it is read where
    /// it stands, its first parameter the document, and its assignment of <c>document.Info</c> is an action
    /// of the info (a write into the existing info is a form that is not read). A transformer type or an
    /// instance is a form that is not read: an action of the info not applied at the call.
    /// </summary>
    private void EvalDocumentTransformer(InvocationExpressionSyntax invocation, OptionsRef options)
    {
        if (invocation.ArgumentList.Arguments is [var argument] && ObjectView.Strip(argument.Expression) is AnonymousFunctionExpressionSyntax lambda)
        {
            WalkDelegateBody(lambda, new TransformedDocumentValue(options));
            return;
        }

        EvalArguments(invocation, delegates: false);
        RecordWith(new ConfigurationLink(LinkKind.Registration, invocation, LinkReason.UnreadableTransformer),
            invocation, DocumentTransformer, ActionKind.Transformer, [ConfigurationArea.Info], field: null, options, []);
    }

    /// <summary>
    /// A known registration: the action of the declaration it is (<c>AddOpenApi</c>), then each delegate it
    /// receives read where it stands, its options parameter being the registered options (Р-3, Р-4).
    /// </summary>
    private void EvalRegistration(
        InvocationExpressionSyntax invocation, SurfaceCall surface, TracedValue receiver, IMethodSymbol? symbol, Provenance provenance)
    {
        if (surface.Deferred || surface.Options is not { } kind)
        {
            // A deferred node gives no action: its body is not read (US-8 reports it).
            EvalArguments(invocation, delegates: false);
            return;
        }

        var name = NameArgument(invocation);
        // The views of this run's arguments go with the options: an action read under them takes the name of this run.
        var views = surface.Entry.Area != null ? Views(invocation) : null;
        var options = new OptionsRef(kind, invocation, surface.Entry.Phase, name, surface.Entry.AllNames) { RegistrationView = views };
        if (OptionsBinding.BindsSection(invocation, surface, symbol))
        {
            EvalArguments(invocation, delegates: false);
            SectionBound(invocation, surface.Name, options);
            return;
        }

        if (surface.Entry.Area is { } area)
            Record(invocation, surface.Name, ActionKind.Call, [area], field: null, options, views!);

        var optionsValue = new OptionsValue(options, provenance);
        foreach (var (argument, index) in invocation.ArgumentList.Arguments.Select((a, i) => (a, i)))
        {
            var parameter = ParameterOf(symbol, argument, index);
            if (IsDelegateArgument(argument.Expression, parameter))
                ReadDelegate(invocation, surface.Name, argument.Expression, (position, _, _) => position == 0 ? optionsValue : TracedValue.Unknown,
                    optionsValue, options, Arity(parameter) ?? [1]);
            else
                Eval(argument.Expression);
        }
    }

    /// <summary>
    /// The values a delegate's parameters receive from the host that runs it: by the position of the
    /// parameter, the number of parameters, and its bound type when it has one.
    /// </summary>
    private delegate TracedValue DelegateArguments(int position, int count, ITypeSymbol? type);

    /// <summary>
    /// A registration of the host builder: its delegate — a lambda, a method group, a delegate variable —
    /// receives the host collection (<c>ConfigureServices</c>) or the web host builder
    /// (<c>ConfigureWebHostDefaults</c>, <c>ConfigureWebHost</c>), by its type or, without one, as its last
    /// parameter.
    /// </summary>
    private void EvalHostRegistration(InvocationExpressionSyntax invocation, SurfaceCall surface, TracedValue receiver, IMethodSymbol? symbol)
    {
        var origin = (receiver as ReceiverValue)?.Origin ?? new Origin(OriginKind.Unknown, invocation);
        var provenance = Provenance.Through(invocation, receiver.Provenance);
        var wanted = surface.Name == "ConfigureServices" ? ReceiverKind.Services : ReceiverKind.WebHostBuilder;
        TracedValue Arguments(int position, int count, ITypeSymbol? type)
        {
            var kind = type is { } bound and not IErrorTypeSymbol ? ConfigurationSurface.KindOfType(bound) : null;
            return kind == wanted || kind == null && (type == null || type is IErrorTypeSymbol) && position == count - 1
                ? new ReceiverValue(wanted, origin, provenance)
                : TracedValue.Unknown;
        }

        foreach (var (argument, index) in invocation.ArgumentList.Arguments.Select((a, i) => (a, i)))
        {
            var parameter = ParameterOf(symbol, argument, index);
            if (IsDelegateArgument(argument.Expression, parameter))
                ReadDelegate(invocation, surface.Name, argument.Expression, Arguments, receiver, options: null, Arity(parameter) ?? [1, 2]);
            else
                Eval(argument.Expression);
        }
    }

    /// <summary>The number of parameters of the delegate type of <paramref name="parameter"/>, when it binds.</summary>
    private static IReadOnlyList<int>? Arity(IParameterSymbol? parameter) =>
        parameter?.Type is INamedTypeSymbol { TypeKind: TypeKind.Delegate, DelegateInvokeMethod: { } invoke } ? [invoke.Parameters.Length] : null;

    /// <summary>
    /// Reads a delegate a registration receives: a lambda or an anonymous method where it stands; an
    /// argument chosen by a condition, each candidate under the link of the choice; a delegate variable or
    /// a method group by the call targets. <paramref name="arguments"/> gives what its parameters receive;
    /// <paramref name="arity"/> the numbers of parameters it may have.
    /// </summary>
    private void ReadDelegate(
        InvocationExpressionSyntax registration, string name, ExpressionSyntax argument, DelegateArguments arguments,
        TracedValue receiver, OptionsRef? options, IReadOnlyList<int> arity)
    {
        var value = ObjectView.Strip(argument);
        if (IsChoice(value) != null)
        {
            var candidates = Candidates(value).ToList();
            foreach (var candidate in candidates)
                ReadDelegate(registration, name, candidate, arguments, receiver, options, arity);
            // A choice whose values the tool cannot take apart (x?.Setup) is not read, under its condition.
            if (candidates.Count == 0)
            {
                Eval(value);
                UnreadDelegate(registration, name, value, receiver, options, LinkOutcome.No(LinkReason.UnreadableDelegate), bound: true);
            }
            return;
        }

        if (value is AnonymousFunctionExpressionSyntax lambda)
        {
            var parameters = ParametersOf(lambda);
            WalkLambda(lambda, parameter => arguments(IndexOf(parameters, parameter), parameters.Count,
                (Model(parameter.SyntaxTree)?.GetDeclaredSymbol(parameter) as IParameterSymbol)?.Type));
            return;
        }

        ReadOtherDelegate(registration, name, value, arguments, receiver, options, arity);
    }

    /// <summary>Walks the body of <paramref name="lambda"/> with its first parameter bound to <paramref name="options"/>.</summary>
    private void WalkDelegateBody(AnonymousFunctionExpressionSyntax lambda, TracedValue options)
    {
        var first = ParametersOf(lambda).FirstOrDefault();
        WalkLambda(lambda, parameter => parameter == first ? options : TracedValue.Unknown);
    }

    private static int IndexOf(IReadOnlyList<ParameterSyntax> parameters, ParameterSyntax parameter)
    {
        for (var i = 0; i < parameters.Count; i++)
        {
            if (parameters[i] == parameter)
                return i;
        }
        return -1;
    }

    /// <summary>
    /// Walks the body of <paramref name="lambda"/> in the current body, its parameters bound by
    /// <paramref name="values"/>; a <c>return</c> in it ends the lambda only.
    /// </summary>
    private void WalkLambda(AnonymousFunctionExpressionSyntax lambda, Func<ParameterSyntax, TracedValue> values)
    {
        foreach (var parameter in ParametersOf(lambda))
            Bind(parameter, values(parameter));

        // The host runs the delegate when it creates the options: a variable it reads from around it is read in its last value.
        _hostDelegates.Add(new HostDelegate(lambda, _frame.Index));
        var foreignScope = _foreignScope;
        if (InForeign && _foreignScope == null)
            _foreignScope = (lambda, _frame.Index);
        try
        {
            switch (lambda.Body)
            {
                case BlockSyntax block:
                    WalkStatements(block.Statements);
                    break;
                case ExpressionSyntax expression:
                    Eval(expression);
                    break;
            }
        }
        finally
        {
            _hostDelegates.RemoveAt(_hostDelegates.Count - 1);
            _foreignScope = foreignScope;
        }
    }

    private static IReadOnlyList<ParameterSyntax> ParametersOf(AnonymousFunctionExpressionSyntax lambda) => lambda switch
    {
        SimpleLambdaExpressionSyntax simple => [simple.Parameter],
        ParenthesizedLambdaExpressionSyntax parenthesized => [.. parenthesized.ParameterList.Parameters],
        AnonymousMethodExpressionSyntax method => method.ParameterList is { } list ? [.. list.Parameters] : [],
        _ => [],
    };

    /// <summary>Evaluates the arguments of <paramref name="invocation"/>; a lambda is not read unless <paramref name="delegates"/>.</summary>
    private void EvalArguments(InvocationExpressionSyntax invocation, bool delegates)
    {
        foreach (var argument in invocation.ArgumentList.Arguments)
        {
            if (!delegates && ObjectView.Strip(argument.Expression) is AnonymousFunctionExpressionSyntax)
                continue;
            Eval(argument.Expression);
        }
    }

    /// <summary>The node of the choice when <paramref name="value"/> is chosen by a condition: <c>?:</c>, a <c>switch</c> expression, <c>??</c>, <c>?.</c>.</summary>
    private static ExpressionSyntax? IsChoice(ExpressionSyntax value) => value switch
    {
        ConditionalExpressionSyntax or SwitchExpressionSyntax or ConditionalAccessExpressionSyntax => value,
        BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.CoalesceExpression) => value,
        _ => null,
    };

    /// <summary>The values a choice can give, each without parentheses and casts.</summary>
    private static IEnumerable<ExpressionSyntax> Candidates(ExpressionSyntax choice)
    {
        IEnumerable<ExpressionSyntax> arms = choice switch
        {
            ConditionalExpressionSyntax ternary => [ternary.WhenTrue, ternary.WhenFalse],
            SwitchExpressionSyntax switchExpression => switchExpression.Arms.Select(a => a.Expression),
            BinaryExpressionSyntax binary => [binary.Left, binary.Right],
            _ => [],
        };
        foreach (var arm in arms.Select(ObjectView.Strip))
        {
            if (IsChoice(arm) != null)
            {
                foreach (var nested in Candidates(arm))
                    yield return nested;
            }
            else
            {
                yield return arm;
            }
        }
    }

    private static bool IsDelegateArgument(ExpressionSyntax argument, IParameterSymbol? parameter)
    {
        if (parameter?.Type is INamedTypeSymbol { TypeKind: TypeKind.Delegate })
            return true;
        var value = ObjectView.Strip(argument);
        return value is AnonymousFunctionExpressionSyntax
               || IsChoice(value) != null && Candidates(value).Any(c => c is AnonymousFunctionExpressionSyntax or IdentifierNameSyntax or MemberAccessExpressionSyntax)
               || parameter == null && value is IdentifierNameSyntax or MemberAccessExpressionSyntax;
    }

    /// <summary>The string the first argument names when it is a constant string: the document or options name.</summary>
    private string? NameArgument(InvocationExpressionSyntax invocation) =>
        invocation.ArgumentList.Arguments is [var first, ..] && ObjectView.Strip(first.Expression) is not AnonymousFunctionExpressionSyntax
            ? InvocationMatcher.GetStringValue(first.Expression, _compilation)
            : null;

    // =========================================================================
    // Calls of the project
    // =========================================================================

    /// <summary>
    /// A call of a method of the project (ПР-4, ПР-8): the body it leads to is read in the place of the
    /// call with the arguments bound to its parameters; the value the call returns is not traced.
    /// When the call-link is not proved, every body it could lead to is read under the failing link: their
    /// actions are seen and none is applied. A call that does not bind and leads into a body outside the
    /// compilation is an action without an area, not applied (ПР-2).
    /// </summary>
    private bool TryProjectCall(InvocationExpressionSyntax invocation, IMethodSymbol? symbol, TracedValue receiver, out TracedValue value)
    {
        value = TracedValue.Unknown;
        var target = _targets.OfCall(invocation, symbol, receiver);
        if (target == null)
        {
            if (symbol != null || !CarriesConfiguration(invocation, receiver) || ConfigurationSurface.MethodName(invocation.Expression) is not { } name)
                return false;

            // The call hands configuration to a body the walk does not find: a body the target assembly
            // declares outside the compilation (ПР-2); else, with an error of the binding class at the call,
            // a call not applied for binding and named in the aggregate (ПР-8). A call whose result is the
            // receiver of the next one leaves it to that call, which the binding explains.
            // Binding explains only a call that is handed the configuration as an argument: a method on traced
            // options or on a collection that does not bind is a method of the framework.
            // The error may stand where the configuration came from rather than at the call: when the
            // registration that hands it to a lambda does not bind, the compiler reports nothing in its body.
            var outside = _targets.LeadsOutsideCompilation(invocation);
            var handed = invocation.ArgumentList.Arguments.Select(a => Peek(a.Expression)).FirstOrDefault(IsConfigurationValue);
            var handsOn = handed != null;
            var (attributed, input) = outside || !handsOn || invocation.Parent is MemberAccessExpressionSyntax { Expression: var chained } && chained == invocation
                ? (false, null)
                : BindingInputAt(invocation, handed!);
            if (!attributed && !outside)
            {
                // Declarations of the project have its name and form, but none fits its arguments: the call is
                // not proved (ПР-8), and no body is read.
                // The configuration reaches it as an argument or as its receiver (an extension x.M(…) on traced options).
                if (!_targets.HasDeclarationOfItsForm(invocation.Expression))
                    return false;
                EvalArguments(invocation, delegates: false);
                RecordWith(new ConfigurationLink(LinkKind.Call, invocation, LinkReason.AmbiguousDeclarations), invocation, name,
                    ActionKind.Registration, [], field: null, options: null, []);
                return true;
            }

            var handedOptions = invocation.ArgumentList.Arguments.Select(a => Peek(a.Expression)).Select(OptionsOf).FirstOrDefault(o => o != null);
            EvalArguments(invocation, delegates: false);
            var unproved = attributed
                ? new ConfigurationLink(LinkKind.Call, invocation, LinkReason.Binding, Input: input)
                : new ConfigurationLink(LinkKind.Call, invocation, LinkReason.NotCompiled, Subjects: [name]);
            RecordWith(unproved, invocation, name, ActionKind.Registration,
                attributed && handedOptions != null ? ConfigurationSurface.AreasOf(handedOptions.Kind) : [], field: null, options: attributed ? handedOptions : null, []);
            return true;
        }

        var link = LinkProof.Prove(LinkKind.Call, invocation, target.BySymbol ? target.Outcome : null, target.Outcome,
            () => BindingInputAt(invocation, receiver));
        var arguments = symbol != null
            ? ArgumentValues(invocation, symbol, receiver)
            : SyntacticArgumentValues(invocation, receiver, target.ReceiverIsThis);

        foreach (var candidate in target.Candidates)
            EnterDeclaration(invocation, link, candidate, arguments);
        // A call whose body is not proved may run another body: what it does to an object it receives is not known.
        if (!link.IsProved)
            EscapeArguments(invocation);

        // What a method returns is not traced (ПР-5 lists the straight forms only): a collection or an
        // object it returns has an unknown origin.
        value = Typed(TracedValue.Unknown, symbol?.ReturnType, invocation);
        return true;
    }

    /// <summary>
    /// Whether a call hands configuration to its body: its receiver or one of its arguments is a traced
    /// collection, builder or options object. Only then does a body the tool cannot read hide configuration.
    /// </summary>
    private bool CarriesConfiguration(InvocationExpressionSyntax invocation, TracedValue receiver)
    {
        if (IsConfigurationValue(receiver))
            return true;
        return invocation.ArgumentList.Arguments.Any(a => IsConfigurationValue(Peek(a.Expression)));
    }

    /// <summary>The options a traced value is or belongs to, if any.</summary>
    private static OptionsRef? OptionsOf(TracedValue value) => value switch
    {
        OptionsValue options => options.Ref,
        NestedOptionsValue nested => nested.Ref,
        _ => null,
    };

    private static bool IsConfigurationValue(TracedValue value) =>
        value is ReceiverValue { Origin.Kind: not OriginKind.Foreign } or OptionsValue or NestedOptionsValue;

    /// <summary>The value of a variable or of a builder member without evaluating anything else.</summary>
    private TracedValue Peek(ExpressionSyntax expression) => ObjectView.Strip(expression) switch
    {
        IdentifierNameSyntax identifier => Lookup(identifier),
        MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax owner } member
            when ConfigurationSurface.ApplicationBuilderMembers.ContainsKey(member.Name.Identifier.Text)
                 && Lookup(owner) is ReceiverValue { Kind: ReceiverKind.ApplicationBuilder } builder =>
            new ReceiverValue(ConfigurationSurface.ApplicationBuilderMembers[member.Name.Identifier.Text], builder.Origin, builder.From),
        // The serializer options of traced JSON options keep them.
        MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax owner } member
            when ConfigurationSurface.JsonSerializerMembers.Contains(member.Name.Identifier.Text)
                 && Lookup(owner) is OptionsValue { Ref.Kind: OptionsKind.MvcJson or OptionsKind.HttpJson or OptionsKind.JsonUnknownContext } options =>
            new NestedOptionsValue(options.Ref, member.Name.Identifier.Text, options.From),
        _ => TracedValue.Unknown,
    };

    /// <summary>
    /// Reads the body of <paramref name="declaration"/> (a method or a local function) as called at
    /// <paramref name="call"/>; <paramref name="arguments"/> gives the value of each parameter by position.
    /// </summary>
    private void EnterDeclaration(SyntaxNode call, ConfigurationLink link, SyntaxNode declaration, Func<int, TracedValue> arguments)
    {
        var (body, parameters) = declaration switch
        {
            MethodDeclarationSyntax method => ((SyntaxNode?)method.Body ?? method.ExpressionBody, method.ParameterList.Parameters),
            LocalFunctionStatementSyntax function => ((SyntaxNode?)function.Body ?? function.ExpressionBody, function.ParameterList.Parameters),
            _ => (null, default(SeparatedSyntaxList<ParameterSyntax>)),
        };
        if (body != null)
            EnterBody(call, link, body, parameters, parameter => arguments(parameters.IndexOf(parameter)));
    }

    /// <summary>
    /// The values of the arguments of <paramref name="invocation"/> by the position of the parameter of
    /// <paramref name="method"/> they bind to: the receiver of an extension call for its <c>this</c>
    /// parameter, a named argument by its name, the others in order; a parameter without an argument is not
    /// traced. The arguments are evaluated here, in order.
    /// </summary>
    private Func<int, TracedValue> ArgumentValues(InvocationExpressionSyntax invocation, IMethodSymbol method, TracedValue receiver)
    {
        var definition = method.ReducedFrom ?? method;
        var reduced = method.ReducedFrom != null;
        var values = new TracedValue[definition.Parameters.Length];
        Array.Fill(values, TracedValue.Unknown);
        if (reduced && values.Length > 0)
            values[0] = receiver;

        var arguments = invocation.ArgumentList.Arguments;
        for (var i = 0; i < arguments.Count; i++)
        {
            var argument = arguments[i];
            var value = ObjectView.Strip(argument.Expression) is AnonymousFunctionExpressionSyntax ? TracedValue.Unknown : AtTheCall(Held(argument.Expression, Eval(argument.Expression)));
            var position = argument.NameColon is { } named
                ? definition.Parameters.IndexOf(definition.Parameters.FirstOrDefault(p => p.Name == named.Name.Identifier.Text)!)
                : i + (reduced ? 1 : 0);
            if (position >= 0 && position < values.Length && !definition.Parameters[position].IsParams)
                values[position] = value;
        }

        return position => position >= 0 && position < values.Length ? values[position] : TracedValue.Unknown;
    }

    /// <summary>
    /// The values of the arguments of a call that does not bind, by position in the declaration the
    /// syntactic rule matched: the receiver for the <c>this</c> parameter of an extension, then the
    /// arguments in order. The arguments are evaluated here, in order.
    /// </summary>
    private Func<int, TracedValue> SyntacticArgumentValues(InvocationExpressionSyntax invocation, TracedValue receiver, bool receiverIsThis)
    {
        var values = new List<TracedValue>();
        if (receiverIsThis)
            values.Add(receiver);
        foreach (var argument in invocation.ArgumentList.Arguments)
            values.Add(ObjectView.Strip(argument.Expression) is AnonymousFunctionExpressionSyntax ? TracedValue.Unknown : AtTheCall(Held(argument.Expression, Eval(argument.Expression))));
        return position => position >= 0 && position < values.Count ? values[position] : TracedValue.Unknown;
    }

    /// <summary>
    /// A delegate of a registration that is not a lambda (ПР-4): a delegate variable with one straight value
    /// is read by that value; a method group by the rule of a call, its parameters receiving what
    /// <paramref name="arguments"/> gives; any other form is not read, and the registration is not applied.
    /// </summary>
    private void ReadOtherDelegate(
        InvocationExpressionSyntax registration, string name, ExpressionSyntax value, DelegateArguments arguments,
        TracedValue receiver, OptionsRef? options, IReadOnlyList<int> arity)
    {
        var model = Model(value.SyntaxTree);
        var info = model?.GetSymbolInfo(value);
        var bound = info?.Symbol;

        // A delegate variable: a local, read by its one value.
        if (value is IdentifierNameSyntax variable && (bound is ILocalSymbol || bound == null && !arity.Any(a => _targets.MatchingDeclarations(variable, a).Any())))
        {
            if (_readingVariables.Contains(variable.Identifier.Text))
                return;
            if (_targets.SingleValue(variable, bound as ILocalSymbol) is { } single)
            {
                _readingVariables.Add(variable.Identifier.Text);
                try
                {
                    ReadDelegate(registration, name, single, arguments, receiver, options, arity);
                }
                finally
                {
                    _readingVariables.Remove(variable.Identifier.Text);
                }
                return;
            }

            UnreadDelegate(registration, name, value, receiver, options, LinkOutcome.No(LinkReason.UnreadableDelegate), bound: bound != null);
            return;
        }

        if (value is IdentifierNameSyntax or MemberAccessExpressionSyntax)
        {
            var group = bound as IMethodSymbol ?? (info?.CandidateSymbols is [IMethodSymbol only] ? only : null);
            var groupReceiver = value is MemberAccessExpressionSyntax member ? Eval(member.Expression) : TracedValue.Unknown;
            var target = arity.Select(count => (Count: count, Target: _targets.OfGroup(value, bound as IMethodSymbol, groupReceiver, parameters: count)))
                .FirstOrDefault(t => t.Target != null);
            if (target.Target is { } found)
            {
                var link = LinkProof.Prove(LinkKind.Call, value, found.BySymbol ? found.Outcome : null, found.Outcome,
                    () => BindingInputAt(registration, receiver));
                var offset = found.ReceiverIsThis ? 1 : 0;
                foreach (var candidate in found.Candidates)
                {
                    var types = ParameterTypes(candidate);
                    var count = types.Count - offset;
                    EnterDeclaration(value, link, candidate, position => position < offset
                        ? groupReceiver
                        : arguments(position - offset, count, position < types.Count ? types[position] : null));
                }
                return;
            }

            UnreadDelegate(registration, name, value, receiver, options, LinkOutcome.No(LinkReason.UnreadableDelegate), bound: group != null);
            return;
        }

        Eval(value);
        UnreadDelegate(registration, name, value, receiver, options, LinkOutcome.No(LinkReason.UnreadableDelegate), bound: true);
    }

    /// <summary>The bound types of the parameters of a method or local function declaration, in order (null where they do not bind).</summary>
    private IReadOnlyList<ITypeSymbol?> ParameterTypes(SyntaxNode declaration)
    {
        var parameters = declaration switch
        {
            MethodDeclarationSyntax method => method.ParameterList.Parameters,
            LocalFunctionStatementSyntax function => function.ParameterList.Parameters,
            _ => default,
        };
        return parameters.Select(p => (Model(p.SyntaxTree)?.GetDeclaredSymbol(p) as IParameterSymbol)?.Type).ToList();
    }

    /// <summary>
    /// A delegate that is not read: what it sets is not known, so the registration gives one action per area
    /// its options can set — for <c>ApiExplorerOptions</c>, per field — not applied for
    /// <paramref name="outcome"/> at the registration; options of an unknown type give one action without an area.
    /// </summary>
    private void UnreadDelegate(
        InvocationExpressionSyntax registration, string name, ExpressionSyntax value, TracedValue receiver, OptionsRef? options, LinkOutcome outcome, bool bound)
    {
        // The warning stands on the registration, which the delegate may be lines away from.
        var link = LinkProof.Prove(LinkKind.Registration, registration, bound ? outcome : null, outcome, () => BindingInputAt(registration, receiver));
        if (options == null)
        {
            RecordWith(link, registration, name, ActionKind.Registration, [], field: null, options, []);
            return;
        }

        UnreadRegistration(link, registration, name, options);
    }

    /// <summary>
    /// A registration of <paramref name="options"/> whose writes are not seen, not applied for <paramref name="link"/> at
    /// <paramref name="node"/>: one action per area its options can set — for <c>ApiExplorerOptions</c>, per field.
    /// </summary>
    private void UnreadRegistration(ConfigurationLink link, SyntaxNode node, string name, OptionsRef options)
    {
        if (options.Kind == OptionsKind.ApiExplorer)
        {
            foreach (var field in ApiExplorerFields)
                RecordWith(link, node, name, ActionKind.Registration, [ConfigurationArea.Paths], field, options, []);
            return;
        }

        foreach (var area in ConfigurationSurface.AreasOf(options.Kind))
            RecordWith(link, node, name, ActionKind.Registration, [area], field: null, options, []);
    }

    /// <summary>The fields of <c>ApiExplorerOptions</c> the tool reads, each a unit of its own warning.</summary>
    private static readonly string[] ApiExplorerFields = ["SubstituteApiVersionInUrl", "SubstitutionFormat"];

    /// <summary>
    /// <c>UseStartup</c>: <c>T.ConfigureServices</c> read with the host collection when the host runs it;
    /// with methods of the environment on <c>T</c>, or with the type named by a string, an action without an
    /// area, not applied (ПР-4).
    /// </summary>
    private void EvalStartup(InvocationExpressionSyntax invocation, TracedValue receiver, IMethodSymbol? symbol)
    {
        EvalArguments(invocation, delegates: false);
        if (CallTargets.IsStartupByName(invocation, symbol))
        {
            RecordWith(new ConfigurationLink(LinkKind.Call, invocation, LinkReason.StartupByName, Subjects: ["UseStartup"]),
                invocation, "UseStartup", ActionKind.Registration, [], field: null, options: null, []);
            return;
        }

        if (_targets.OfStartup(invocation, symbol) is not { } startup)
            return;
        if (!startup.Outcome.Proved)
        {
            RecordWith(new ConfigurationLink(LinkKind.Call, invocation, startup.Outcome.Reason, Subjects: startup.Outcome.Subjects),
                invocation, "UseStartup", ActionKind.Registration, [], field: null, options: null, []);
            return;
        }

        if (startup.ConfigureServices is not { } configureServices)
            return;
        var origin = (receiver as ReceiverValue)?.Origin ?? new Origin(OriginKind.Unknown, invocation);
        var services = new ReceiverValue(ReceiverKind.Services, origin, Provenance.Through(invocation, receiver.Provenance));
        EnterDeclaration(invocation, LinkProof.Proved(LinkKind.Call, invocation), configureServices,
            position => position == 0 ? services : TracedValue.Unknown);
    }

    // =========================================================================
    // Registrations and reads
    // =========================================================================

    /// <summary>
    /// The links of a recognized call of the surface: the call itself, proved by its symbol or by its name
    /// on a traced receiver; the origin of its receiver (ПР-5); the options name it registers for (ПР-5).
    /// A proved origin or name adds no link.
    /// </summary>
    private IEnumerable<ConfigurationLink> RegistrationLinks(InvocationExpressionSyntax invocation, SurfaceCall surface, TracedValue receiver, IMethodSymbol? symbol)
    {
        (bool, string?) Binding() => BindingInputAt(invocation, receiver);

        yield return LinkProof.Prove(LinkKind.Registration, invocation, surface.BySymbol ? LinkOutcome.Yes : null, LinkOutcome.Yes, Binding);

        var origin = OptionsBinding.Origin(receiver);
        if (!origin.Proved)
            yield return LinkProof.Prove(LinkKind.Registration, invocation, surface.BySymbol ? origin : null, origin, Binding);

        // On an OptionsBuilder<T>, the name it was created for; elsewhere, the name the registration passes.
        var named = receiver is ReceiverValue { Kind: ReceiverKind.OptionsBuilder, Name: { } builderName }
            ? builderName
            : OptionsBinding.Name(invocation, surface, symbol, _compilation);
        if (surface.Kind is SurfaceKind.Registration or SurfaceKind.SectionBinding && named is { Proved: false } name)
            yield return LinkProof.Prove(LinkKind.Registration, invocation, surface.BySymbol ? name : null, name, Binding);
    }

    /// <summary>A call of the surface of another kind than a configuration call, a registration, a host registration or a filter.</summary>
    private bool OnSurfaceCall(InvocationExpressionSyntax invocation, SurfaceCall surface, TracedValue receiver, IMethodSymbol? symbol)
    {
        switch (surface.Kind)
        {
            case SurfaceKind.Startup:
                EvalStartup(invocation, receiver, symbol);
                return true;

            case SurfaceKind.OptionsClassRegistration or SurfaceKind.TryAddRegistration or SurfaceKind.Removal:
                EvalArguments(invocation, delegates: false);
                if (surface.Deferred)
                    return true;
                // Code that runs only for other options does not run on the host's configuration (ПР-5, Н5).
                if (OptionsBinding.Removed(surface) is { } removed && receiver is not ReceiverValue { Origin.Kind: OriginKind.Foreign } && !InForeign)
                {
                    _frame.Entries.Add(new EventEntry(new ConfigurationEvent(LinkKind.Removal, removed,
                        new ConfigurationLink(LinkKind.Removal, invocation, LinkReason.Removed)), _links));
                }

                var saved = _links;
                if (surface.Kind == SurfaceKind.TryAddRegistration)
                    _links = _links.Add(new ConfigurationLink(LinkKind.Registration, invocation, LinkReason.TryAdd));
                ReadOptionsClasses(invocation, receiver, surface.Options);
                _links = saved;
                return true;

            case SurfaceKind.ServiceProviderBuild:
                EvalArguments(invocation, delegates: false);
                if (!_configurationEnded && receiver is not ReceiverValue { Origin.Kind: OriginKind.Foreign } && !InForeign)
                {
                    _frame.Entries.Add(new EventEntry(new ConfigurationEvent(LinkKind.Read, null,
                        new ConfigurationLink(LinkKind.Read, invocation, LinkReason.EarlyRead)), _links));
                }
                return true;

            case SurfaceKind.SectionBinding:
                EvalArguments(invocation, delegates: false);
                if (surface.Options is { } bound)
                    SectionBound(invocation, surface.Name, new OptionsRef(bound, invocation, OptionsPhase.Configure));
                return true;

            default:
                return false;
        }
    }

    /// <summary>
    /// The options classes a registration registers, each read with the registered options at the place
    /// of the registration (Р-4): the body of its <c>Configure</c> or <c>PostConfigure</c>.
    /// </summary>
    private void ReadOptionsClasses(InvocationExpressionSyntax invocation, TracedValue receiver, OptionsKind? registered)
    {
        var classes = OptionsBinding.ClassBodies(invocation, _compilation);
        if (registered is { } kind && !classes.Undecided && classes.Bodies.Count == 0
            && BindingInputAt(invocation, receiver) is { Attributed: true } binding)
        {
            // A class registered for options of the document (IConfigureOptions<SwaggerGenOptions>, …) that does
            // not bind and that the sources do not declare: not applied for binding.
            RecordWith(new ConfigurationLink(LinkKind.Registration, invocation, LinkReason.Binding, Input: binding.Input),
                invocation, ConfigurationSurface.MethodName(invocation.Expression) ?? string.Empty, ActionKind.Registration,
                ConfigurationSurface.AreasOf(kind), field: null, options: null, []);
        }

        if (classes.Undecided)
        {
            RecordWith(new ConfigurationLink(LinkKind.Registration, invocation, LinkReason.UnknownBody),
                invocation, ConfigurationSurface.MethodName(invocation.Expression) ?? string.Empty, ActionKind.Registration, [], field: null, options: null, []);
        }

        // The class reached is the one registered, in every part, and the class that holds a body applied (a base
        // class, another partial part).
        if (classes.Bodies.Count > 0)
        {
            foreach (var declaration in OptionsBinding.ClassDeclarations(invocation, _compilation))
                _reached.Add(declaration);
        }

        foreach (var body in classes.Bodies)
        {
            if (body.Method.Parent is TypeDeclarationSyntax optionsClass)
            {
                _reached.Add(optionsClass);
                if (Model(optionsClass.SyntaxTree)?.GetDeclaredSymbol(optionsClass) is { } holder)
                {
                    foreach (var part in holder.DeclaringSyntaxReferences)
                        _reached.Add(part.GetSyntax());
                }
            }
            var options = new OptionsRef(body.Options, invocation, body.Phase);
            var value = new OptionsValue(options, Provenance.Through(invocation, receiver.Provenance));
            EnterDeclaration(invocation, LinkProof.Proved(LinkKind.Call, body.Method), body.Method,
                position => position == body.OptionsParameter ? value : TracedValue.Unknown);
        }
    }

    /// <summary>Options bound to a configuration section: one action per area, not applied — the value is not static.</summary>
    private void SectionBound(InvocationExpressionSyntax invocation, string name, OptionsRef options)
    {
        var link = new ConfigurationLink(LinkKind.Registration, invocation, LinkReason.SectionBinding);
        foreach (var area in ConfigurationSurface.AreasOf(options.Kind))
            RecordWith(link, invocation, name, ActionKind.Registration, [area], field: null, options, []);
    }

    /// <summary>
    /// A member read that is an early read of options (ПР-7): the event of the read, which makes the
    /// actions of the options type not applied at its place. Never changes the value read.
    /// </summary>
    private TracedValue? OnMemberRead(ExpressionSyntax node, string name, TracedValue receiver)
    {
        // A wrapper of an object of its own reads that object, not the host's options.
        if (receiver is DetachedOptionsValue)
            return null;
        if (!_configurationEnded && !InForeign && OptionsBinding.EarlyRead(node, name, Model(node.SyntaxTree)) is { } kind)
        {
            _frame.Entries.Add(new EventEntry(new ConfigurationEvent(LinkKind.Read, kind,
                new ConfigurationLink(LinkKind.Read, node, LinkReason.EarlyRead)), _links));
        }
        return null;
    }

    // =========================================================================
    // Actions
    // =========================================================================

    private void Record(
        SyntaxNode node, string name, ActionKind kind, IReadOnlyList<ConfigurationArea> areas, string? field, OptionsRef? options, IReadOnlyList<ObjectView> view)
    {
        _frame.Entries.Add(new ActionEntry(new ConfigurationAction(node, name, kind, areas, field, options, view, _links)));
    }

    /// <summary><see cref="Record"/> with <paramref name="link"/> added to the links of the action.</summary>
    private void RecordWith(
        ConfigurationLink link, SyntaxNode node, string name, ActionKind kind, IReadOnlyList<ConfigurationArea> areas, string? field, OptionsRef? options, IReadOnlyList<ObjectView> view)
    {
        var saved = _links;
        _links = _links.Add(link);
        Record(node, name, kind, areas, field, options, view);
        _links = saved;
    }

    /// <summary>
    /// A write of a field the document reads: on JSON options or their serializer options, or of an
    /// <c>ApiExplorerOptions</c> setting. Other writes are not actions.
    /// </summary>
    private void RecordFieldWrite(SyntaxNode node, ExpressionSyntax target, IReadOnlyList<ObjectView>? view = null)
    {
        // The value a write gives, as the walk computes it at the write (US-5).
        view ??= node is AssignmentExpressionSyntax written ? [View(written.Right)] : [];
        var (root, path) = RootOf(target);
        var rootValue = root is IdentifierNameSyntax identifier ? Lookup(identifier) : root != null ? Eval(root) : TracedValue.Unknown;
        switch (rootValue)
        {
            case OptionsValue { Ref.Kind: OptionsKind.ApiExplorer } options when path is [var field] && ConfigurationSurface.ApiExplorerFields.Contains(field):
                Record(node, field, ActionKind.FieldWrite, [ConfigurationArea.Paths], field, options.Ref, []);
                break;
            case OptionsValue { Ref.Kind: OptionsKind.MvcJson or OptionsKind.HttpJson or OptionsKind.JsonUnknownContext } options when path.Count > 0:
                Record(node, RegistrationName(options.Ref), ActionKind.FieldWrite, [ConfigurationArea.Json], string.Join('.', path), options.Ref, view);
                break;
            case TransformedDocumentValue document when path is ["Info"] && node is AssignmentExpressionSyntax assignment:
                Record(node, DocumentTransformer, ActionKind.Transformer, [ConfigurationArea.Info], field: null, document.Ref, [View(assignment.Right)]);
                break;
            case TransformedDocumentValue document when path is ["Info", _, ..]:
                // A write into the info the document already has: a form of the transformer that is not read.
                RecordWith(new ConfigurationLink(LinkKind.Registration, node, LinkReason.UnreadableTransformer),
                    node, DocumentTransformer, ActionKind.Transformer, [ConfigurationArea.Info], field: null, document.Ref, []);
                break;
            case NestedOptionsValue nested when path.Count > 0:
                Record(node, RegistrationName(nested.Ref), ActionKind.FieldWrite, [ConfigurationArea.Json], $"{nested.Member}.{string.Join('.', path)}", nested.Ref, view);
                break;
        }
    }

    private static string RegistrationName(OptionsRef options) =>
        ConfigurationSurface.MethodName(((InvocationExpressionSyntax)options.Registration).Expression) ?? string.Empty;

    /// <summary>The root expression of a member chain and the member names from it (<c>o.A.B</c> → <c>o</c>, [A, B]).</summary>
    private static (ExpressionSyntax? Root, List<string> Path) RootOf(ExpressionSyntax target)
    {
        var path = new List<string>();
        var current = target;
        while (true)
        {
            switch (current)
            {
                case MemberAccessExpressionSyntax member:
                    path.Insert(0, member.Name.Identifier.Text);
                    current = member.Expression;
                    continue;
                case ElementAccessExpressionSyntax element:
                    current = element.Expression;
                    continue;
                case ParenthesizedExpressionSyntax paren:
                    current = paren.Expression;
                    continue;
                default:
                    return (current, path);
            }
        }
    }

    // =========================================================================
    // Links
    // =========================================================================

    /// <summary>
    /// Whether an input of binding is attributed to the place of a link at <paramref name="invocation"/>
    /// on <paramref name="receiver"/>: a compiler error of the binding class on the call's name and
    /// receiver chain, or on a node the receiver came through; or the compilation with the full references
    /// was not built. The name of the input is that of the error, if any.
    /// </summary>
    private (bool Attributed, string? Input) BindingInputAt(InvocationExpressionSyntax invocation, TracedValue receiver)
    {
        // The call's name and receiver chain, and its arguments: an error there keeps the call from
        // binding. The body of a lambda argument holds calls of its own and is not the place of this one.
        var places = new List<SyntaxNode> { invocation.Expression };
        places.AddRange(invocation.ArgumentList.Arguments
            .Select(a => a.Expression)
            .Where(e => ObjectView.Strip(e) is not AnonymousFunctionExpressionSyntax));
        if (receiver.Provenance is { } provenance)
            places.AddRange(provenance.Nodes.Select(n => n is InvocationExpressionSyntax call ? call.Expression : n));

        foreach (var error in BindingErrors)
        {
            var location = error.Location;
            if (places.Any(p => p.SyntaxTree == location.SourceTree && p.Span.Contains(location.SourceSpan)))
            {
                _attributedInputs.Add(error.InputName);
                return (true, error.InputName);
            }
        }

        return _context.Binding.Inputs.Any(i => i.Kind == BindingInputKind.CompilationNotBuilt)
            ? (true, null)
            : (false, null);
    }

    private IReadOnlyList<BindingError> BindingErrors => _bindingErrors ??= _context.Binding.BindingErrors;

    // =========================================================================
    // The values of several statements (US-5)
    // =========================================================================

    /// <summary>
    /// Sets the local <paramref name="key"/> of <paramref name="frame"/> to <paramref name="value"/>, written at
    /// <paramref name="place"/>; a delegate that captured it reads this value, until the configuration ends (ПР-7).
    /// </summary>
    private void SetLocal(Frame frame, object key, TracedValue value, SyntaxNode? place)
    {
        // Code of a registration proved to configure other options does not run for the host (ПР-5): a write of a
        // variable outside it — by an assignment, ref or out, a local function it calls — is not made; its own
        // variables keep their values, for the reading of its own code.
        if (InForeign && _foreignScope is { } scope && !InForeignScope(frame, key, scope))
            return;
        frame.Env[key] = value;
        if (place != null)
            frame.LastWrite[key] = place;
        if (_configurationEnded || InForeign || !frame.Cells.TryGetValue(key, out var cells))
            return;
        foreach (var cell in cells)
        {
            // A cell pinned at a call in a delegate does not see the writes that delegate makes after the call.
            if (cell.Owner == null || !_hostDelegates.Any(h => h.Lambda == cell.Owner))
                cell.Value = value;
            // The variable as the delegates being read wrote it: a call after the write passes this value.
            if (cell.Owner == null)
            {
                foreach (var host in _hostDelegates)
                    host.Variables.Add(cell);
            }
        }
    }

    /// <summary>
    /// What a variable or a member holds when <paramref name="written"/>, evaluated to <paramref name="value"/>, is
    /// written to it: a value the walk traces as it is; any other one as the expression, read at its place.
    /// </summary>
    private static TracedValue Held(ExpressionSyntax written, TracedValue value) =>
        value is not UnknownValue || ObjectView.Strip(written) is AnonymousFunctionExpressionSyntax ? value : new ExpressionValue(ObjectView.Strip(written));

    /// <summary>
    /// What a local of type <paramref name="type"/> holds after <paramref name="right"/> is assigned to it at
    /// <paramref name="place"/>: a value chosen by a condition is not computed (US-5, «отказ»); a receiver the
    /// walk does not trace stays untraced.
    /// </summary>
    private static TracedValue Stored(ExpressionSyntax right, TracedValue value, SyntaxNode place, ITypeSymbol? type = null)
    {
        if (value is not UnknownValue)
            return value;
        if (IsChoice(ObjectView.Strip(right)) != null)
            return new FailedValue(place, ValueFailureKind.NotStraight);
        if (type != null && ConfigurationSurface.KindOfType(type) != null)
            return value;
        return Held(right, value);
    }

    /// <summary>The value of a local after code that may not have run changed it from <paramref name="before"/> to <paramref name="after"/>.</summary>
    private TracedValue ConditionalValue(object key, TracedValue? before, TracedValue after) =>
        ValueStore.IsStored(before) || ValueStore.IsStored(after)
            ? new FailedValue(_frame.LastWrite.GetValueOrDefault(key) ?? _frame.Body, ValueFailureKind.ConditionalWrite)
            : TracedValue.Unknown;

    /// <summary>
    /// The value of a variable or parameter read in a delegate of a registration from the code around it: the
    /// variable itself, which the delegate reads in its last value (ПР-7); any other value as it is.
    /// </summary>
    private TracedValue CapturedByDelegate(Frame frame, object key, ISymbol? symbol, TracedValue value)
    {
        if (_hostDelegates.Count == 0 || value is CapturedValue || !ValueStore.IsStored(value) || symbol is not (ILocalSymbol or IParameterSymbol))
            return value;
        // Only a variable of the body the delegate is read in, or of one around it, is captured: a parameter or a
        // local of a method the delegate calls is that method's own.
        var (lambda, delegateFrame) = (_hostDelegates[^1].Lambda, _hostDelegates[^1].Frame);
        if (frame.Index > delegateFrame)
            return value;
        if (symbol.DeclaringSyntaxReferences.Any(r => r.SyntaxTree == lambda.SyntaxTree && lambda.Span.Contains(r.Span)))
            return value;
        if (!frame.Cells.TryGetValue(key, out var cells))
            frame.Cells[key] = cells = [];
        if (cells.FirstOrDefault(c => c.Owner == null) is not { } cell)
        {
            cells.Add(cell = new VariableCell(value));
            _cellHomes[cell] = cells;
            _cellFrames[cell] = frame;
        }
        return new CapturedValue(cell);
    }

    /// <summary>
    /// The value an argument of a call in a delegate of a registration passes to a method of the project: a
    /// captured variable in its value at the call (ПР-7, US-5) — the writes the configuration makes after the
    /// registration, which run before the delegate, are seen; the writes the delegate makes after the call are not.
    /// </summary>
    private TracedValue AtTheCall(TracedValue value)
    {
        if (_hostDelegates.Count == 0)
            return value;
        var host = _hostDelegates[^1];
        if (value is DeferredMemberValue member)
            return MemberAtTheCall(member, host);
        if (value is not CapturedValue { Cell: var cell } || !_cellHomes.TryGetValue(cell, out var cells))
            return value;
        // A value already taken at a call in this delegate, passed on, is that same value: its identity is kept, so
        // the bodies it reaches find their summaries (ИНВ-5).
        if (cell.Owner == host.Lambda)
            return value;
        // The delegate wrote the variable before the call: it runs after the whole configuration, so that write is the
        // last one the call can see — the value is the one it holds now, whatever the configuration writes later.
        if (host.Variables.Contains(cell))
            return new CapturedValue(new VariableCell(cell.Value) { Owner = host.Lambda });
        var pinned = new VariableCell(cell.Value) { Owner = host.Lambda };
        cells.Add(pinned);
        _cellHomes[pinned] = cells;
        return new CapturedValue(pinned);
    }

    /// <summary>
    /// A member of a captured object an argument passes at a call in a delegate (ПР-7, US-5, И3). When the delegate
    /// wrote it before the call, the value is the member as the object holds it now: the delegate runs after the whole
    /// configuration, and the state holds the paths merged — a write under a condition is a value not computed. Else
    /// the member as the configuration leaves the object, in a cell that a write of a delegate, which runs after the
    /// call, freezes at the value before it (<see cref="NoteWrite"/>).
    /// </summary>
    private TracedValue MemberAtTheCall(DeferredMemberValue member, HostDelegate host)
    {
        if (ValueStore.Deref(member.Owner) is not ReferenceValue { Object: var tracked })
            return member;
        if (host.Members.Contains((tracked, member.Member)))
        {
            // The value the delegate's write left in this object — the value when the delegate runs only while the read
            // still leads to this object then (Л2, ПР-7).
            var written = tracked.State.Member(member.Member);
            var value = written?.Value ?? (TracedValue?)tracked.State.Failure ?? TracedValue.Unknown;
            return (written?.Place ?? tracked.State.Failure?.Place) is { } place ? Freeze(member, tracked, value, place) : value;
        }
        if (!_pinnedMembers.TryGetValue((tracked, member.Member), out var pinnedCells))
            _pinnedMembers[(tracked, member.Member)] = pinnedCells = [];
        // A cell this delegate took of the same read — the same captured root, the same members — that still reads it as
        // the configuration leaves it saw no write of a delegate since, and the configuration does not run while the
        // delegate is read: this call observes the same value, and passes the same cell, so the bodies it reaches find
        // their summaries (ИНВ-5). Another variable holding the object now may hold another one when the delegate runs.
        if (pinnedCells.FirstOrDefault(c => c.Owner == host.Lambda && Equals(c.Value, member)) is { } taken)
            return new CapturedValue(taken);
        var pinned = new VariableCell(member) { Owner = host.Lambda };
        pinnedCells.Add(pinned);
        return new CapturedValue(pinned);
    }

    /// <summary>
    /// The value <paramref name="expression"/> names without evaluating anything: a variable, a member of an
    /// object the walk follows (through its members); anything else is not traced.
    /// </summary>
    private TracedValue ValueOfPath(ExpressionSyntax expression)
    {
        switch (ObjectView.Strip(expression))
        {
            case IdentifierNameSyntax identifier:
                return Lookup(identifier);
            case MemberAccessExpressionSyntax member:
            {
                var owner = ValueOfPath(member.Expression);
                var resolved = DerefOrLose(owner);
                if (owner is CapturedValue or DeferredMemberValue or FrozenMemberValue && resolved is ReferenceValue)
                    return new DeferredMemberValue(owner, member.Name.Identifier.Text);
                if (resolved is ReferenceValue { Object: var tracked })
                {
                    return AfterPathWrite(tracked, member.Name.Identifier.Text,
                        tracked.State.Member(member.Name.Identifier.Text)?.Value ?? (TracedValue?)tracked.State.Failure ?? TracedValue.Unknown, member);
                }
                return TracedValue.Unknown;
            }
            default:
                return TracedValue.Unknown;
        }
    }

    /// <summary>
    /// <paramref name="value"/> resolved (<see cref="ValueStore.Deref(TracedValue)"/>). A resolution that stops short of
    /// the value — a way deeper than the resolution follows, or a cycle — leaves the value not computed, and what it is
    /// cannot be told from what the way reaches: every object the start of the way reaches is held where the walk does
    /// not follow it (Н10).
    /// </summary>
    private TracedValue DerefOrLose(TracedValue value)
    {
        var resolved = ValueStore.Deref(value, out var broken);
        if (broken)
            Lose(ValueStore.Reached([StartOf(value)]));
        return resolved;
    }

    /// <summary>The value a way of members read through starts at: the owner of the first member on it.</summary>
    private static TracedValue StartOf(TracedValue value)
    {
        while (true)
        {
            switch (value)
            {
                case DeferredMemberValue deferred:
                    value = deferred.Owner;
                    continue;
                case FrozenMemberValue frozen:
                    value = frozen.Path.Owner;
                    continue;
                default:
                    return value;
            }
        }
    }

    /// <summary>
    /// The view of an argument or a written value an action receives: the value the walk computed when it is an
    /// object it follows, a value it did not compute, a captured variable or a local holding an expression; the
    /// expression as written otherwise (a creation, a literal, a parameter — read by its call path).
    /// </summary>
    private ObjectView View(ExpressionSyntax expression)
    {
        var stripped = ObjectView.Strip(expression);
        // A creation written at the call is read as written, unless a member of it holds a value of other statements
        // (a variable of an object, a local, a member): then as the walk computed it, with that value (US-5).
        if (stripped is BaseObjectCreationExpressionSyntax creation)
            return _created.TryGetValue(creation, out var made) && HoldsComputed(made.State, [])
                ? ObjectView.Accumulated(expression, new ReferenceValue(made))
                : ObjectView.Of(expression);
        if (stripped is not (IdentifierNameSyntax or MemberAccessExpressionSyntax))
            return ObjectView.Of(expression);
        var value = ValueOfPath(stripped);
        var computed = value switch
        {
            ReferenceValue or FailedValue or CapturedValue or DeferredMemberValue or FrozenMemberValue => true,
            // A local holding an expression, a parameter bound to the value of its argument at the call (ПР-7), or a
            // member of an object the walk follows.
            ExpressionValue => stripped is MemberAccessExpressionSyntax || Model(stripped.SyntaxTree)?.GetSymbolInfo(stripped).Symbol is ILocalSymbol or IParameterSymbol,
            _ => false,
        };
        return computed ? ObjectView.Accumulated(expression, value) : ObjectView.Of(expression);
    }

    /// <summary>
    /// Whether a member or an entry of <paramref name="state"/>, at any depth of the objects its creation nests, holds
    /// a value of other statements than its own initializer: an object, a captured variable, a value not computed, or
    /// the expression a local or a member holds. A parameter is read by its call path either way.
    /// </summary>
    private bool HoldsComputed(ObjectState state, HashSet<ObjectState> seen)
    {
        if (!seen.Add(state))
            return false;
        bool Computed(TracedValue value, ExpressionSyntax written)
        {
            var stripped = ObjectView.Strip(written);
            return value switch
            {
                ReferenceValue { Object: var nested } when stripped is BaseObjectCreationExpressionSyntax => HoldsComputed(nested.State, seen),
                ReferenceValue or FailedValue or CapturedValue or DeferredMemberValue or FrozenMemberValue => true,
                ExpressionValue => stripped is MemberAccessExpressionSyntax { Expression: var owner } && ValueStore.Deref(ValueOfPath(owner)) is ReferenceValue
                                   || stripped is IdentifierNameSyntax && Model(stripped.SyntaxTree)?.GetSymbolInfo(stripped).Symbol is ILocalSymbol,
                _ => false,
            };
        }
        return state.Members.Any(m => Computed(m.Value, m.Written)) || state.Entries.Any(e => Computed(e.Key, e.KeyWritten) || Computed(e.Value, e.Written));
    }

    /// <summary>The text of a key of a dictionary when it is a constant string, or <see langword="null"/>.</summary>
    private string? KeyText(TracedValue key) =>
        ValueStore.Deref(key) is ExpressionValue { Expression: var expression } ? InvocationMatcher.GetStringValue(expression, _compilation) : null;

    /// <summary>The views of the arguments of <paramref name="invocation"/>, in order.</summary>
    private IReadOnlyList<ObjectView> Views(InvocationExpressionSyntax invocation) =>
        invocation.ArgumentList.Arguments.Select(a => View(a.Expression)).ToList();

    /// <summary>
    /// A creation of an object the walk follows: its initializer, member by member and entry by entry, in
    /// order; a nested creation is an object of its own, held by its member.
    /// </summary>
    private ReferenceValue Create(BaseObjectCreationExpressionSyntax creation)
    {
        var tracked = new TrackedObject(creation);
        _objects.Add(tracked);
        _created[creation] = tracked;
        var state = ObjectState.Empty;
        foreach (var expression in creation.Initializer?.Expressions ?? [])
        {
            switch (expression)
            {
                case AssignmentExpressionSyntax { Left: IdentifierNameSyntax member } assignment:
                    state = state.With(member.Identifier.Text, Held(assignment.Right, Eval(assignment.Right)), assignment, assignment.Right);
                    break;
                case AssignmentExpressionSyntax { Left: ImplicitElementAccessSyntax { ArgumentList.Arguments: [var key] } } indexed:
                {
                    var keyValue = Held(key.Expression, Eval(key.Expression));
                    state = state.WithEntry(new ObjectEntry(keyValue, Held(indexed.Right, Eval(indexed.Right)), indexed, key.Expression, indexed.Right, KeyText(keyValue)));
                    break;
                }
                case InitializerExpressionSyntax { Expressions: [var key, var value] } pair:
                {
                    var keyValue = Held(key, Eval(key));
                    state = state.WithEntry(new ObjectEntry(keyValue, Held(value, Eval(value)), pair, key, value, KeyText(keyValue)));
                    break;
                }
                default:
                    // A form of the initializer the readers do not take apart.
                    Eval(expression is AssignmentExpressionSyntax other ? other.Right : expression);
                    state = state.WithEntriesFailed(new FailedValue(expression, ValueFailureKind.NotStraight));
                    break;
            }
        }

        tracked.State = state;
        return new ReferenceValue(tracked);
    }

    /// <summary>
    /// Gives <paramref name="tracked"/> the state <paramref name="state"/>: a write, unless the configuration has
    /// ended (the document reads the options as the configuration leaves them).
    /// </summary>
    private void Write(TrackedObject tracked, ObjectState state, IReadOnlyCollection<string>? written = null)
    {
        // A registration proved to configure other options does not run on the host's (ПР-5): its writes are not made.
        if (_configurationEnded || InForeign)
            return;
        var names = WrittenNames(tracked.State, state, tracked, written);
        _writing++;
        try
        {
            WriteNow(tracked, state, names);
        }
        finally
        {
            _writing--;
        }
        HandTooDeep();
    }

    /// <summary>The write of <paramref name="state"/> into <paramref name="tracked"/>, of the members <paramref name="names"/> — all it changes when none are given.</summary>
    private void WriteNow(TrackedObject tracked, ObjectState state, List<string>? names)
    {
        names ??= WrittenNames(tracked.State, state, tracked, null);
        // The writes a body makes, kept by its summary: a replay makes them again, value equal or not (ПР-7).
        foreach (var name in names)
            _frame.MemberWrites.Add((tracked, name));
        if (_hostDelegates.Count > 0 || _pinnedMembers.Count > 0)
            NoteWrite(tracked, tracked.State, state, names);
        tracked.State = state;
    }

    /// <summary>
    /// The members a write of <paramref name="tracked"/> from <paramref name="before"/> to <paramref name="after"/> writes:
    /// those it names (<paramref name="written"/>, a write of the same value included), those whose value changed, and
    /// — when the object goes to code the tool does not read — every member a call took.
    /// </summary>
    private List<string> WrittenNames(ObjectState before, ObjectState after, TrackedObject tracked, IReadOnlyCollection<string>? written)
    {
        var failed = !Equals(before.Failure, after.Failure);
        var names = before.Members.Select(m => m.Name).Concat(after.Members.Select(m => m.Name)).Distinct(StringComparer.Ordinal)
            .Where(name => failed || !Equals(before.Member(name), after.Member(name)))
            .ToList();
        if (written != null)
            names.AddRange(written.Except(names, StringComparer.Ordinal));
        if (failed)
            names.AddRange(_pinnedMembers.Keys.Where(k => ReferenceEquals(k.Object, tracked)).Select(k => k.Member).Except(names, StringComparer.Ordinal));
        return names;
    }

    /// <summary>
    /// The one place every write of a member is accounted for, by whatever path it comes — an assignment, a method,
    /// a replay of a summary, an escape (И3). A write of a delegate of a registration: the member is one the delegate
    /// wrote, which a later call in it reads as the object holds it; a cell a call took that still reads the member
    /// as the configuration leaves it freezes at the value before the write, since the write runs after the call. A
    /// write of the configuration: a frozen cell takes the new value, since the configuration runs before every
    /// delegate. Code that may not run makes a changed cell conditional (<see cref="ConditionalizePinned"/>).
    /// </summary>
    private void NoteWrite(TrackedObject tracked, ObjectState before, ObjectState after, List<string> names)
    {
        foreach (var name in names)
        {
            foreach (var host in _hostDelegates)
                host.Members.Add((tracked, name));
            if (!_pinnedMembers.TryGetValue((tracked, name), out var pinned))
                continue;
            foreach (var cell in pinned)
            {
                if (_hostDelegates.Count > 0)
                {
                    // Frozen for this object only: the path it was read through may lead elsewhere when the delegate runs (И4).
                    if (cell.Value is DeferredMemberValue path)
                        cell.Value = Freeze(path, tracked, MemberValue(before, name), after.Member(name)?.Place ?? after.Failure?.Place ?? _frame.Body);
                }
                else if (cell.Value is not DeferredMemberValue)
                    SetFrozen(cell, MemberValue(after, name));
            }
        }
    }

    private static TracedValue MemberValue(ObjectState state, string name) =>
        state.Member(name)?.Value ?? (TracedValue?)state.Failure ?? TracedValue.Unknown;

    /// <summary>Gives a frozen cell of a member <paramref name="value"/>, keeping the path and the object it holds for (И4).</summary>
    private void SetFrozen(VariableCell cell, TracedValue value) =>
        cell.Value = cell.Value is FrozenMemberValue frozen ? Freeze(frozen.Path, frozen.Object, value, frozen.Place) : value;

    /// <summary>
    /// A frozen member (<see cref="ValueStore.Frozen"/>). One nested deeper than the walk follows is a value not computed
    /// (Н1), and what that value would give is not followed past it (Н8): every object it reaches goes to code the tool
    /// does not read at the write, and its path is a way there (Н3) — a write through it is not lost unseen.
    /// </summary>
    private TracedValue Freeze(DeferredMemberValue path, TrackedObject tracked, TracedValue value, SyntaxNode place)
    {
        var frozen = ValueStore.Frozen(path, tracked, value, place);
        if (frozen is FailedValue failure)
        {
            _tooDeep.Enqueue((value, failure));
            NoteEscapeThroughPath(path, place);
            HandTooDeep();
        }
        return frozen;
    }

    /// <summary>
    /// The values too deep to freeze, not handed yet (Н8): handed once no write is under way, so a write does not replace the
    /// state its hand-over gave an object.
    /// </summary>
    private readonly Queue<(TracedValue Value, FailedValue Failure)> _tooDeep = new();

    /// <summary>The writes under way: a hand-over of a value too deep to freeze waits for them (Н8).</summary>
    private int _writing;

    /// <summary>
    /// Hands every object a value too deep to freeze reaches to code the tool does not read (Н8). A queue, not a recursion:
    /// a hand-over that meets another value too deep queues it, and one pass hands each object once — it ends.
    /// </summary>
    private void HandTooDeep()
    {
        if (_writing > 0 || _tooDeep.Count == 0)
            return;
        _writing++;
        try
        {
            var handed = new HashSet<TrackedObject>(ReferenceEqualityComparer.Instance);
            while (_tooDeep.TryDequeue(out var item))
            {
                // Code that runs only for other options, or after the configuration, writes nothing of the host's (ПР-5).
                if (_configurationEnded || InForeign)
                    continue;
                foreach (var tracked in ValueStore.Reached([item.Value]).Where(handed.Add).ToList())
                    WriteNow(tracked, tracked.State.Escaped(item.Failure), null);
            }
        }
        finally
        {
            _writing--;
        }
    }

    /// <summary>The value of every cell of a member taken at a call, before code that may not run.</summary>
    private List<(VariableCell Cell, TracedValue Value)> PinnedSnapshot() =>
        [.. _pinnedMembers.Values.SelectMany(cells => cells).Select(c => (c, c.Value))];

    /// <summary>
    /// Every frozen cell of a member taken at a call that a write of the configuration in code which may not have run
    /// changed: its value is not computed, as the member of the object (ПР-3, И3). A freeze itself is not conditional:
    /// the write of the delegate that froze the cell runs after the call on every path, and the cell holds the value
    /// the configuration leaves on each.
    /// </summary>
    private void ConditionalizePinned(List<(VariableCell Cell, TracedValue Value)> before, SyntaxNode node)
    {
        if (before.Count == 0)
            return;
        var changed = before.Where(b => b.Value is not DeferredMemberValue && !Equals(b.Cell.Value, b.Value))
            .Select(b => b.Cell).ToHashSet(ReferenceEqualityComparer.Instance);
        if (changed.Count == 0)
            return;
        foreach (var ((tracked, name), cells) in _pinnedMembers)
        {
            foreach (var cell in cells.Where(changed.Contains))
            {
                SetFrozen(cell, MemberValue(tracked.State, name) is FailedValue failure
                    ? failure
                    : new FailedValue(tracked.State.Member(name)?.Place ?? node, ValueFailureKind.ConditionalWrite));
            }
        }
    }

    /// <summary>A write of a member of an object the walk follows: <c>info.Version = …</c>, <c>info.License.Name = …</c>, through any alias.</summary>
    private void WriteMember(AssignmentExpressionSyntax assignment, TracedValue value)
    {
        var target = (MemberAccessExpressionSyntax)assignment.Left;
        var path = ValueOfPath(target.Expression);
        if (DerefOrLose(path) is not ReferenceValue { Object: var tracked })
        {
            // A member of an object the walk does not follow, or of a type: held where the walk does not follow it (Н6), and
            // a write of any lost object of that type (Н10).
            Hide([value]);
            WriteBlind(target.Expression, assignment);
            return;
        }
        var held = assignment.IsKind(SyntaxKind.SimpleAssignmentExpression) || assignment.IsKind(SyntaxKind.CoalesceAssignmentExpression)
            ? Held(assignment.Right, value)
            : new FailedValue(assignment, ValueFailureKind.NotStraight);
        var name = target.Name.Identifier.Text;
        NotePathEffect(path, tracked, [(name, assignment.Right)], entries: false, assignment);
        Write(tracked, tracked.State.With(name, held, assignment, assignment.Right), [name]);
    }

    /// <summary>
    /// A write of an entry of a dictionary the walk follows (<c>flow.Scopes["read"] = …</c>). A dictionary the
    /// member does not hold yet is not known: the member is unknown from the write.
    /// </summary>
    private void WriteEntry(SyntaxNode place, ExpressionSyntax dictionary, ExpressionSyntax key, ExpressionSyntax written, TracedValue value)
    {
        var path = ValueOfPath(dictionary);
        if (DerefOrLose(path) is ReferenceValue { Object: var tracked })
        {
            NotePathEffect(path, tracked, [], entries: true, place);
            var keyValue = Held(key, ValueOfPath(key));
            Write(tracked, tracked.State.WithEntry(new ObjectEntry(keyValue, Held(written, value), place, key, written, KeyText(keyValue))));
            return;
        }

        if (dictionary is MemberAccessExpressionSyntax member
            && ValueOfPath(member.Expression) is var ownerPath
            && ValueStore.Deref(ownerPath) is ReferenceValue { Object: var owner }
            && owner.State.Member(member.Name.Identifier.Text) == null)
        {
            NotePathEffect(ownerPath, owner, [(member.Name.Identifier.Text, written)], entries: false, place);
            Write(owner, owner.State.With(member.Name.Identifier.Text, new FailedValue(place, ValueFailureKind.NotStraight), place, written));
        }
        // An entry of a dictionary the walk does not follow: held where the walk does not follow it (Н6), and a write of any
        // lost dictionary of that type (Н10).
        Hide([value, ValueOfPath(key)]);
        WriteBlind(dictionary, place);
    }

    private void WriteEntry(AssignmentExpressionSyntax assignment, ElementAccessExpressionSyntax element, TracedValue value)
    {
        if (element.ArgumentList.Arguments is [var key])
            WriteEntry(assignment, element.Expression, key.Expression, assignment.Right, value);
    }

    /// <summary>
    /// A call on a dictionary the walk follows: <c>Add(key, value)</c> adds an entry; any other change leaves
    /// the entries unknown.
    /// </summary>
    private void ChangeTracked(InvocationExpressionSyntax invocation, string? name, TracedValue receiver)
    {
        if (invocation.Expression is not MemberAccessExpressionSyntax access)
            return;
        if (name == "Add" && invocation.ArgumentList.Arguments is [var key, var value])
        {
            WriteEntry(invocation, access.Expression, key.Expression, value.Expression, ValueOfPath(value.Expression));
            return;
        }

        if (name is not ("Remove" or "Clear" or "TryAdd"))
            return;
        if (DerefOrLose(receiver) is ReferenceValue { Object: var tracked })
        {
            NotePathEffect(receiver, tracked, [], entries: true, invocation);
            Write(tracked, tracked.State.WithEntriesFailed(new FailedValue(invocation, ValueFailureKind.NotStraight)));
        }
        else
        {
            // A change of a dictionary the walk does not follow there: of any lost dictionary of that type (Н10).
            WriteBlind(access.Expression, invocation);
        }
    }

    /// <summary>
    /// The objects the walk follows that <paramref name="invocation"/> hands to code the tool does not read, with
    /// every object they hold: what that code does to them is not known (US-5, «отказ»).
    /// </summary>
    private void EscapeArguments(InvocationExpressionSyntax invocation)
    {
        // An object goes there as an argument, or in what a delegate it is handed captures.
        var handed = invocation.ArgumentList.Arguments
            .SelectMany(a => DelegateOf(a.Expression) is { } lambda ? CapturedBy(lambda)
                : LocalFunctionOf(a.Expression) is { } function ? CapturedThrough(function)
                : Enumerable.Repeat(ValueOfPath(a.Expression), 1))
            .Where(v => ValueStore.Deref(v) is ReferenceValue).ToList();
        // An argument the walk does not resolve to an object, of a type that may hold one, may hold any lost object: that
        // code may change it there (Н10).
        if (invocation.ArgumentList.Arguments.Any(a => DelegateOf(a.Expression) == null && LocalFunctionOf(a.Expression) == null
                && DerefOrLose(ValueOfPath(a.Expression)) is not ReferenceValue
                && CouldHold(Model(a.SyntaxTree)?.GetTypeInfo(a.Expression).Type)))
            EscapeLost(_ => true, invocation);
        if (handed.Count == 0)
            return;
        // What it is handed, it may keep and give back anywhere (Н10).
        Lose(ValueStore.Reached(handed));
        var failure = new FailedValue(invocation, ValueFailureKind.Escaped);
        // A path at any depth of what it hands may lead elsewhere when a delegate runs (Н3, Н6).
        foreach (var value in handed.Concat(ValueStore.Reached(handed).SelectMany(o => ValuesOf(o.State))).ToList())
            NoteEscapeThroughPath(value, invocation);
        foreach (var tracked in ValueStore.Reached(handed).ToList())
            Write(tracked, tracked.State.Escaped(failure));
    }

    /// <summary>
    /// <paramref name="values"/> are held where the walk does not follow them (Н6): every value of the configuration among
    /// them, or in an object they reach, is one a body the walk does not read may read.
    /// </summary>
    private void Hide(IReadOnlyCollection<TracedValue> values)
    {
        if (values.Count == 0)
            return;
        var reached = ValueStore.Reached(values).ToList();
        foreach (var value in values.Concat(reached.SelectMany(o => ValuesOf(o.State))).Select(ValueStore.Deref))
        {
            if (!IsConfigurationValue(value) && value is not TransformedDocumentValue)
                continue;
            TouchHidden();
            if (!_hidden.Contains(value))
            {
                _hidden.Add(value);
                _hiddenVersion++;
            }
        }
        // And every object the walk follows among them, or that one of them reaches, is lost (Н10).
        Lose(reached);
    }

    /// <summary><paramref name="objects"/> are held where the walk does not follow them (Н10).</summary>
    private void Lose(IEnumerable<TrackedObject> objects)
    {
        foreach (var tracked in objects)
        {
            TouchHidden();
            if (_lostSet.Add(tracked))
            {
                _lost.Add(tracked);
                _hiddenVersion++;
            }
        }
    }

    /// <summary>
    /// A write the walk cannot place (Н10): of a member or an entry of <paramref name="receiver"/>, whose object the walk
    /// does not follow there. It may be a write of any lost object of the type of the receiver, or of an object one of
    /// them reaches: each of them goes to code the tool does not read at <paramref name="place"/> — and, in a delegate
    /// of a registration, so does every such object lost before the walk ends.
    /// </summary>
    private void WriteBlind(ExpressionSyntax receiver, SyntaxNode place)
    {
        var type = Model(receiver.SyntaxTree)?.GetTypeInfo(receiver).Type;
        if (!CouldBeTracked(type))
            return;
        EscapeLost(o => MayBe(o, type), place);
    }

    /// <summary>
    /// Every lost object <paramref name="may"/> admits, and every object one reaches, goes to code the tool does not read at
    /// <paramref name="place"/> (Н10); in a delegate of a registration, also every one lost later (<see cref="RefuseBlind"/>).
    /// </summary>
    private void EscapeLost(Func<TrackedObject, bool> may, SyntaxNode place)
    {
        TouchHidden();
        // Code that runs only for other options, or after the configuration, writes nothing of the host's (ПР-5).
        if (_configurationEnded || InForeign)
            return;
        var failure = new FailedValue(place, ValueFailureKind.Escaped);
        if (_hostDelegates.Count > 0)
            _blindInDelegates.Add((may, failure));
        if (_lost.Count == 0)
            return;
        foreach (var tracked in ValueStore.Reached(_lost.Select(o => (TracedValue)new ReferenceValue(o))).Where(may).ToList())
            Write(tracked, tracked.State.Escaped(failure));
    }

    /// <summary>
    /// The writes delegates made that the walk could not place, against the objects lost by the end of the walk (Н10): a
    /// delegate runs after the configuration, when they are all lost.
    /// </summary>
    private void RefuseBlind()
    {
        if (_blindInDelegates.Count == 0 || _lost.Count == 0)
            return;
        var lost = ValueStore.Reached(_lost.Select(o => (TracedValue)new ReferenceValue(o))).ToList();
        foreach (var (may, failure) in _blindInDelegates)
        {
            foreach (var tracked in lost.Where(may))
            {
                tracked.State = tracked.State.Escaped(failure);
                tracked.RefuseAll(failure);
            }
        }
    }

    /// <summary>
    /// Whether a value of the static type <paramref name="type"/> may be an object the walk follows (US-5): a type of its
    /// names or one derived from it, any type, or an interface such an object may implement — of the project, of the
    /// document model, of the collections.
    /// </summary>
    private static bool CouldBeTracked(ITypeSymbol? type)
    {
        if (type is null or { TypeKind: TypeKind.Error or TypeKind.Dynamic or TypeKind.TypeParameter } || type.SpecialType == SpecialType.System_Object)
            return true;
        if (type.TypeKind == TypeKind.Interface)
        {
            var space = type.ContainingNamespace?.ToDisplayString() ?? string.Empty;
            return type.Locations.Any(l => l.IsInSource)
                || space.StartsWith("Microsoft.OpenApi", StringComparison.Ordinal)
                || space.StartsWith("System.Collections", StringComparison.Ordinal);
        }
        for (var current = type; current != null; current = current.BaseType)
        {
            if (ValueStore.IsTrackedType(current))
                return true;
        }
        return false;
    }

    /// <summary>Whether a value of the static type <paramref name="type"/> may hold an object the walk follows, at any depth.</summary>
    private static bool CouldHold(ITypeSymbol? type, int depth = 0)
    {
        if (CouldBeTracked(type) || depth > 8)
            return true;
        return type switch
        {
            { IsAnonymousType: true } => true,
            { SpecialType: not SpecialType.None } => false,
            { TypeKind: TypeKind.Delegate or TypeKind.Enum } => false,
            IArrayTypeSymbol array => CouldHold(array.ElementType, depth + 1),
            INamedTypeSymbol named when named.Locations.Any(l => l.IsInSource) => true,
            INamedTypeSymbol named => named.TypeArguments.Any(t => CouldHold(t, depth + 1)),
            _ => true,
        };
    }

    /// <summary>Whether <paramref name="tracked"/> may be a value of the static type <paramref name="type"/>.</summary>
    private bool MayBe(TrackedObject tracked, ITypeSymbol? type)
    {
        if (!CouldBeTracked(type))
            return false;
        if (type is null or { TypeKind: TypeKind.Error or TypeKind.Dynamic or TypeKind.TypeParameter } || type.SpecialType == SpecialType.System_Object)
            return true;
        if (tracked.Creation is not { } creation || Model(creation.SyntaxTree)?.GetTypeInfo(creation).Type is not INamedTypeSymbol { TypeKind: not TypeKind.Error } own)
            return true;
        if (type.TypeKind == TypeKind.Interface)
            return own.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, type.OriginalDefinition));
        for (ITypeSymbol? current = own; current != null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, type.OriginalDefinition))
                return true;
        }
        return false;
    }

    /// <summary>An object a delegate hands to code the tool does not read through a path (Н3).</summary>
    private void NoteEscapeThroughPath(TracedValue value, SyntaxNode place)
    {
        if (ValueStore.Deref(value) is ReferenceValue { Object: var tracked })
            NotePathEffect(value, tracked, [], entries: false, place);
    }

    /// <summary>
    /// A write a delegate of a registration makes to <paramref name="tracked"/>, found through <paramref name="path"/>
    /// (Н3, ПР-7): the delegate runs after the configuration, and the path may lead elsewhere by then. The write is made
    /// here and checked against the path when the walk ends (<see cref="CheckPathEffects"/>). A replay with the same key
    /// makes it again to the same object through the same path, which that check covers; no body on the path now is
    /// replayed for other objects, which it does not cover.
    /// </summary>
    private void NotePathEffect(TracedValue path, TrackedObject tracked, IReadOnlyList<(string Name, ExpressionSyntax Written)> members, bool entries, SyntaxNode place)
    {
        if (_hostDelegates.Count == 0 || _configurationEnded || InForeign || path is not (CapturedValue or DeferredMemberValue or FrozenMemberValue))
            return;
        _pathEffects.Add(new PathEffect(path, tracked, members, entries, place));
        foreach (var frame in _frames)
            frame.WritePaths.Add(path);
        if (members.Count == 0 && !entries)
            _pathEscaped.Add(tracked);
        foreach (var (name, _) in members)
            _pathWritten.Add((tracked, name));
    }

    /// <summary>
    /// <paramref name="value"/> of the member <paramref name="name"/> of <paramref name="tracked"/>, found not through a path,
    /// read in a delegate (Н7): when a write through a path wrote that member or handed the object away, the value is
    /// frozen with its object, so a refusal of that write when the walk ends reaches the read and what is found through it.
    /// </summary>
    private TracedValue AfterPathWrite(TrackedObject tracked, string name, TracedValue value, SyntaxNode place) =>
        _hostDelegates.Count > 0 && (_pathWritten.Contains((tracked, name)) || _pathEscaped.Contains(tracked))
            ? Freeze(new DeferredMemberValue(new ReferenceValue(tracked), name), tracked, value, place)
            : value;

    /// <summary>
    /// The writes delegates made through a path, against the path as the configuration leaves it (Н3, Н7, ПР-7): a path
    /// that still leads to the object written keeps the write. A path that leads elsewhere led the write there: what it
    /// wrote is not computed at the write in both objects, and an object it handed to code the tool does not read is that
    /// one, with all it holds. A path that leads to nothing known — or one of several refused, where a refused write may
    /// have changed the way of another — may have led it to any object the walk follows: every one of them is refused.
    /// A refusal reaches what was read of the write (<see cref="TrackedObject.RefusalOf"/>), and the paths of the writes
    /// kept are resolved again until none leads elsewhere: a write found through a refused one goes where nothing proves.
    /// </summary>
    private void CheckPathEffects()
    {
        var pending = _pathEffects.ToList();
        // The ends as the configuration leaves them, before any refusal changes a state on the way.
        var refused = Refused(pending);
        var first = true;
        while (refused.Count > 0)
        {
            foreach (var (effect, end) in refused)
                RefusePathEffect(effect, first && end != null && refused.Count == 1 ? end : null);
            var gone = refused.Select(r => r.Effect).ToHashSet(ReferenceEqualityComparer.Instance);
            pending.RemoveAll(gone.Contains);
            // A refusal changed states on the way of the writes kept: those that lead elsewhere now follow a refused write.
            refused = [.. Refused(pending).Select(r => (r.Effect, (TrackedObject?)null))];
            first = false;
        }
    }

    /// <summary>The writes of <paramref name="effects"/> whose path does not lead to the object written, with the object it leads to.</summary>
    private static List<(PathEffect Effect, TrackedObject? End)> Refused(List<PathEffect> effects)
    {
        var refused = new List<(PathEffect Effect, TrackedObject? End)>();
        foreach (var effect in effects)
        {
            var end = ValueStore.Deref(effect.Path) is ReferenceValue { Object: var tracked } ? tracked : null;
            if (!ReferenceEquals(end, effect.Object))
                refused.Add((effect, end));
        }
        return refused;
    }

    /// <summary>
    /// The refusal of <paramref name="effect"/>: in its object and <paramref name="end"/>, or in every object the walk follows
    /// when the end is not known.
    /// </summary>
    private void RefusePathEffect(PathEffect effect, TrackedObject? end)
    {
        if (effect.Members.Count == 0 && !effect.Entries)
        {
            var escaped = new FailedValue(effect.Place, ValueFailureKind.Escaped);
            var handed = end != null ? ValueStore.Reached(new TracedValue[] { new ReferenceValue(end) }).Prepend(effect.Object).ToList() : _objects.ToList();
            foreach (var tracked in handed)
            {
                tracked.State = tracked.State.Escaped(escaped);
                tracked.RefuseAll(escaped);
            }
            return;
        }
        var failure = new FailedValue(effect.Place, ValueFailureKind.NotStraight);
        var written = end != null ? new List<TrackedObject> { effect.Object, end } : _objects.ToList();
        foreach (var tracked in written)
        {
            var state = tracked.State;
            foreach (var (name, expression) in effect.Members)
            {
                state = state.With(name, failure, effect.Place, expression);
                tracked.Refuse(name, failure);
            }
            if (effect.Entries)
                state = state.WithEntriesFailed(failure);
            tracked.State = state;
        }
    }

    /// <summary>The lambda an argument is: written there, or the one value of a local delegate variable.</summary>
    private AnonymousFunctionExpressionSyntax? DelegateOf(ExpressionSyntax argument) => ObjectView.Strip(argument) switch
    {
        AnonymousFunctionExpressionSyntax lambda => lambda,
        IdentifierNameSyntax variable when Model(variable.SyntaxTree)?.GetSymbolInfo(variable).Symbol is ILocalSymbol local
                                           && _targets.SingleValue(variable, local) is { } single => ObjectView.Strip(single) as AnonymousFunctionExpressionSyntax,
        _ => null,
    };

    /// <summary>
    /// The values of the variables <paramref name="lambda"/> reads from the code around it, directly or through a
    /// local function it calls.
    /// </summary>
    private IEnumerable<TracedValue> CapturedBy(AnonymousFunctionExpressionSyntax lambda)
    {
        var model = Model(lambda.SyntaxTree);
        foreach (var name in lambda.Body.DescendantNodesAndSelf().OfType<SimpleNameSyntax>())
        {
            if (model?.GetSymbolInfo(name).Symbol is not { } symbol)
                continue;
            if (LocalFunctionBody(symbol) is { } body)
            {
                foreach (var captured in CapturedThrough(body))
                    yield return captured;
                continue;
            }
            if (name is not IdentifierNameSyntax identifier || symbol is not (ILocalSymbol or IParameterSymbol)
                || symbol.DeclaringSyntaxReferences.Any(r => r.SyntaxTree == lambda.SyntaxTree && lambda.Span.Contains(r.Span)))
                continue;
            yield return Lookup(identifier);
        }
    }

    /// <summary>The body of the local function <paramref name="symbol"/> names, or <see langword="null"/>.</summary>
    private static SyntaxNode? LocalFunctionBody(ISymbol symbol) =>
        symbol is IMethodSymbol { MethodKind: MethodKind.LocalFunction } function
        && function.OriginalDefinition.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is LocalFunctionStatementSyntax declaration
            ? (SyntaxNode?)declaration.Body ?? declaration.ExpressionBody
            : null;

    /// <summary>The body of the local function an argument passes as a method group, or <see langword="null"/>.</summary>
    private SyntaxNode? LocalFunctionOf(ExpressionSyntax argument) =>
        ObjectView.Strip(argument) is SimpleNameSyntax name && Model(name.SyntaxTree)?.GetSymbolInfo(name) is { } info
            ? (info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) is { } symbol ? LocalFunctionBody(symbol) : null
            : null;

    /// <summary>The values of the variables a local function reads from around it, through every local function it calls.</summary>
    private IEnumerable<TracedValue> CapturedThrough(SyntaxNode body) => CapturesOf(body).Symbols.Select(CapturedLocal);

    /// <summary>The state of every object the walk follows, before code that may not run.</summary>
    private List<(TrackedObject Object, ObjectState State)> Snapshot() => _objects.Select(o => (o, o.State)).ToList();

    /// <summary>Every object <paramref name="before"/> holds that code which may not have run changed: its writes are conditional (ПР-3, ПР-7).</summary>
    private static void Conditionalize(List<(TrackedObject Object, ObjectState State)> before)
    {
        foreach (var (tracked, state) in before)
        {
            if (!ReferenceEquals(tracked.State, state))
                tracked.State = state.Conditionally(tracked.State);
        }
    }

    /// <summary>The values of the members and the entries of <paramref name="state"/>.</summary>
    private static IEnumerable<TracedValue> ValuesOf(ObjectState state) =>
        state.Members.Select(m => m.Value).Concat(state.Entries.SelectMany(e => new[] { e.Key, e.Value }));

    /// <summary>The values an action shows: the views of its arguments and of the run of its registration.</summary>
    private static IEnumerable<TracedValue> ViewValues(ConfigurationAction action) =>
        action.View.Concat(action.Options?.RegistrationView ?? []).Select(v => v.Stored).OfType<TracedValue>();

    /// <summary>The most values one gathering of <see cref="HoldingsOf"/> visits (ИНВ-5, Н1).</summary>
    private const int HoldingsBudget = 4096;

    /// <summary>
    /// What values hold, at any depth: the cells of captured variables they read through, and the objects they reach —
    /// through the cells, the owners of members read through them, the objects of frozen members, and the members and
    /// entries of the objects they reach. <see cref="Complete"/> is <see langword="false"/> when the values hold more than
    /// the gathering visits: whoever needs all of them then takes the way that keeps nothing (Н1).
    /// </summary>
    private sealed class Holdings
    {
        public HashSet<VariableCell> Cells { get; } = new(ReferenceEqualityComparer.Instance);

        public HashSet<TrackedObject> Objects { get; } = new(ReferenceEqualityComparer.Instance);

        public bool Complete { get; set; } = true;
    }

    /// <summary>The holdings of <paramref name="values"/>: each value visited once, over a stack of its own (Н1).</summary>
    private static Holdings HoldingsOf(IEnumerable<TracedValue> values)
    {
        var holdings = new Holdings();
        var seen = new HashSet<TracedValue>(ReferenceEqualityComparer.Instance);
        var expanded = new HashSet<TrackedObject>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<TracedValue>(values);
        while (pending.TryPop(out var value))
        {
            if (!seen.Add(value))
                continue;
            if (seen.Count > HoldingsBudget)
            {
                holdings.Complete = false;
                break;
            }
            switch (value)
            {
                case CapturedValue { Cell: var cell } when holdings.Cells.Add(cell):
                    pending.Push(cell.Value);
                    break;
                case DeferredMemberValue deferred:
                    pending.Push(deferred.Owner);
                    break;
                case FrozenMemberValue frozen:
                    // The object it holds for is compared, not read: its state is not part of the value.
                    holdings.Objects.Add(frozen.Object);
                    pending.Push(frozen.Path);
                    pending.Push(frozen.Value);
                    break;
                case ReferenceValue { Object: var tracked } when expanded.Add(tracked):
                    holdings.Objects.Add(tracked);
                    foreach (var held in ValuesOf(tracked.State))
                        pending.Push(held);
                    break;
            }
        }
        return holdings;
    }

    /// <summary>
    /// The runs of registrations of documents of <c>AddOpenApi</c> the options and the documents of transformers among
    /// <paramref name="values"/> come from, in order (И3).
    /// </summary>
    private static ImmutableArray<object> RunsOf(IEnumerable<TracedValue> values) =>
        [.. values.Select(ValueStore.Deref)
            .Select(v => v is TransformedDocumentValue document ? document.Ref : OptionsOf(v))
            .Where(o => o is { Kind: OptionsKind.OpenApi, RegistrationView: not null })
            .Select(o => (object)new RegistrationRun(o!.RegistrationView!))];

    /// <summary>A run of a registration, by the views of its arguments the walk made at it: one object per run.</summary>
    private sealed class RegistrationRun(IReadOnlyList<ObjectView> views)
    {
        private readonly IReadOnlyList<ObjectView> _views = views;

        public override bool Equals(object? obj) => obj is RegistrationRun other && ReferenceEquals(other._views, _views);

        public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(_views);
    }

    /// <summary>The fingerprint of the state values can read: each object they reach, with the state it has.</summary>
    private static ImmutableArray<object> Fingerprint(ImmutableArray<TrackedObject> reached) =>
        [.. reached.SelectMany(o => new object[] { o, o.State })];

    // =========================================================================
    // Symbols and values
    // =========================================================================

    private SemanticModel? Model(SyntaxTree tree)
    {
        if (_models.TryGetValue(tree, out var model))
            return model;
        model = _compilation.ContainsSyntaxTree(tree) ? _compilation.GetSemanticModel(tree) : null;
        if (model != null)
            _models[tree] = model;
        return model;
    }

    private IMethodSymbol? MethodOf(InvocationExpressionSyntax invocation) =>
        Model(invocation.SyntaxTree)?.GetSymbolInfo(invocation).Symbol as IMethodSymbol;

    private static ITypeSymbol? TypeOf(ISymbol? symbol) => symbol switch
    {
        ILocalSymbol local => local.Type,
        IParameterSymbol parameter => parameter.Type,
        IFieldSymbol field => field.Type,
        IPropertySymbol property => property.Type,
        _ => null,
    };

    /// <summary>
    /// <paramref name="value"/>, or — when the walk does not trace it and <paramref name="type"/> is a
    /// receiver of the surface — a receiver of that kind whose origin is not known.
    /// </summary>
    private static TracedValue Typed(TracedValue value, ITypeSymbol? type, SyntaxNode node)
    {
        if (value is not (UnknownValue or ExpressionValue) || type == null || ConfigurationSurface.KindOfType(type) is not { } kind)
            return value;
        return new ReceiverValue(kind, new Origin(OriginKind.Unknown, node), Provenance.Through(node, null),
            kind == ReceiverKind.Options ? ConfigurationSurface.OptionsOfType(type) : null);
    }

    private static (ReceiverKind? Kind, OptionsKind? Options) Traced(TracedValue receiver) => receiver switch
    {
        ReceiverValue value => (value.Kind, value.Options),
        OptionsValue options => (ReceiverKind.Options, options.Ref.Kind),
        ServiceProviderValue => (ReceiverKind.ServiceProvider, null),
        _ => (null, null),
    };

    private static object KeyOf(ISymbol? symbol, string name) => symbol is ILocalSymbol or IParameterSymbol ? symbol : name;

    private object? LocalKey(ExpressionSyntax expression)
    {
        if (expression is not IdentifierNameSyntax identifier)
            return null;
        var symbol = Model(identifier.SyntaxTree)?.GetSymbolInfo(identifier).Symbol;
        var key = KeyOf(symbol, identifier.Identifier.Text);
        return symbol is ILocalSymbol or IParameterSymbol || _frame.Env.ContainsKey(key) ? key : null;
    }

    private static IParameterSymbol? ParameterOf(IMethodSymbol? method, ArgumentSyntax argument, int index)
    {
        if (method == null)
            return null;
        if (argument.NameColon is { } named)
            return method.Parameters.FirstOrDefault(p => p.Name == named.Name.Identifier.Text);
        return index < method.Parameters.Length ? method.Parameters[index] : method.Parameters.LastOrDefault(p => p.IsParams);
    }

    // =========================================================================
    // State
    // =========================================================================

    /// <summary>The state of the walk of one body.</summary>
    private sealed class Frame(SyntaxNode body, int index, long serial)
    {
        public SyntaxNode Body { get; } = body;

        /// <summary>The order of its creation in the walk: a frame created during the walk of a body has a later one.</summary>
        public long Serial { get; } = serial;

        /// <summary>The position of the body on the path.</summary>
        public int Index { get; } = index;

        public Dictionary<object, TracedValue> Env { get; } = new(KeyComparer.Instance);

        public List<TraceEntry> Entries { get; } = [];


        /// <summary>The links of the conditional forward gotos whose label is not reached yet, by label.</summary>
        public Dictionary<string, List<ConfigurationLink>> PendingGotos { get; } = new(StringComparer.Ordinal);

        /// <summary>The labels the walk of the body has passed.</summary>
        public HashSet<string> SeenLabels { get; } = new(StringComparer.Ordinal);

        /// <summary>The labels that ended the links of conditional gotos.</summary>
        public HashSet<string> ResolvedLabels { get; } = new(StringComparer.Ordinal);

        /// <summary>The bodies the walk of this one entered, itself included.</summary>
        public HashSet<SyntaxNode> Entered { get; } = [];

        /// <summary>The bodies on the path whose calls this body, or a body it called, did not follow.</summary>
        public HashSet<SyntaxNode> Cut { get; } = [];

        /// <summary>The members of objects this body, or a body it called, wrote.</summary>
        public HashSet<(TrackedObject Object, string Member)> MemberWrites { get; } = [];

        /// <summary>The latest write of each local: where its value came from.</summary>
        public Dictionary<object, SyntaxNode> LastWrite { get; } = new(KeyComparer.Instance);

        /// <summary>The locals a delegate of a registration captures: their value follows every write (ПР-7).</summary>
        public Dictionary<object, List<VariableCell>> Cells { get; } = new(KeyComparer.Instance);

        /// <summary>
        /// The paths of the writes made through a path while it was on the path, each once (Н3, Н9): its summary is not replayed for other
        /// objects, and the cells on those paths are held by it like the cells of its views.
        /// </summary>
        public HashSet<TracedValue> WritePaths { get; } = [];

        /// <summary>
        /// Whether it, or a body it called, read or added to the values held where the walk does not follow them or the lost
        /// objects (Н6, Н10, П2).
        /// </summary>
        public bool Hidden { get; set; }
    }

    /// <summary>
    /// A summary of a body: its trace, the bodies it entered, whether it ends the configuration, and its effect on
    /// the objects created before it — the state it leaves each one it changed in (US-5).
    /// </summary>
    private sealed record Summary(
        TracedBody Body, ImmutableHashSet<SyntaxNode> Entered, bool EndsConfiguration, ImmutableArray<(TrackedObject Object, ObjectState State)> Effects)
    {
        /// <summary>The objects the body creates and hands to an object of its caller.</summary>
        public ImmutableHashSet<TrackedObject> Handed { get; init; } = [];

        /// <summary>The members of objects the body was given that it writes, a write of the same value included.</summary>
        public ImmutableArray<(TrackedObject Object, string Member)> MemberWrites { get; init; } = [];

        /// <summary>Each of <see cref="Handed"/> in the state the body leaves it in: what a replay copies.</summary>
        public ImmutableArray<(TrackedObject Object, ObjectState State)> HandedStates { get; init; } = [];

        /// <summary>Whether an action of the body shows one of <see cref="Handed"/>.</summary>
        public bool HandedShown { get; init; }

        /// <summary>The objects the arguments and captures of the walk reached, in the order of its key.</summary>
        public ImmutableArray<TrackedObject> Objects { get; init; } = [];

        /// <summary>The bodies above it on the path whose calls the walk did not follow.</summary>
        public ImmutableHashSet<SyntaxNode> Cut { get; init; } = [];

        /// <summary>The frames around it whose cells of captured variables it depends on (Л2).</summary>
        public ImmutableArray<Frame> Frames { get; init; } = [];

        /// <summary>The paths of the writes made through a path in it, at every depth of its calls (Н3, Н9).</summary>
        public ImmutableArray<TracedValue> WritePaths { get; init; } = [];

        /// <summary>
        /// The count of the values held where the walk does not follow them and of the lost objects its walk read or added to
        /// (<see cref="_hiddenVersion"/>), or <see langword="null"/> when it did neither (П2).
        /// </summary>
        public long? HiddenAt { get; init; }
    }

    /// <summary>
    /// The key of a summary: the body, the values of its parameters, the values of the locals it captures
    /// from the body that declares it (a local function), whether the configuration has ended, and the
    /// fingerprint of the state it can read — every object those values reach, by identity, with the state it has,
    /// compared by value: a body that writes the same values again finds its summary (US-5, ИНВ-5) — and the runs of the
    /// registrations of documents its options come from (И3).
    /// </summary>
    private sealed record SummaryKey(
        SyntaxNode Body, ImmutableArray<TracedValue> Arguments, ImmutableArray<TracedValue> Captured, bool ConfigurationEnded, ImmutableArray<object> State)
    {
        /// <summary>Whether the body is called under a registration proved to configure other options.</summary>
        public bool Foreign { get; init; }

        public bool Equals(SummaryKey? other) =>
            other != null && Body == other.Body && ConfigurationEnded == other.ConfigurationEnded && Foreign == other.Foreign
            && Arguments.SequenceEqual(other.Arguments) && Captured.SequenceEqual(other.Captured)
            && State.SequenceEqual(other.State);

        public override int GetHashCode()
        {
            var hash = new HashCode();
            hash.Add(Body);
            hash.Add(ConfigurationEnded);
            hash.Add(Foreign);
            foreach (var argument in Arguments)
                hash.Add(argument);
            foreach (var value in Captured)
                hash.Add(value);
            foreach (var part in State)
                hash.Add(part);
            return hash.ToHashCode();
        }
    }

    /// <summary>
    /// A key of a call that does not tell objects apart: each object its arguments and captures reach is its position in
    /// the order they reach it, and its state holds the positions of the objects it holds. Two calls have the same
    /// shape when they pass objects in the same states, linked the same way.
    /// </summary>
    private sealed class ShapeKey : IEquatable<ShapeKey>
    {
        private static readonly List<TrackedObject> Positions = [];

        private readonly SyntaxNode _body;
        private readonly bool _ended;
        private readonly bool _foreign;
        private readonly ImmutableArray<object> _parts;
        private readonly int _hash;

        private ShapeKey(SyntaxNode body, bool ended, bool foreign, ImmutableArray<object> parts)
        {
            _body = body;
            _ended = ended;
            _foreign = foreign;
            _parts = parts;
            var hash = new HashCode();
            hash.Add(body);
            hash.Add(ended);
            hash.Add(foreign);
            foreach (var part in parts)
                hash.Add(part);
            _hash = hash.ToHashCode();
        }

        public static ShapeKey Of(
            SyntaxNode body, ImmutableArray<TracedValue> bound, ImmutableArray<TracedValue> captured, bool ended, bool foreign, ImmutableArray<TrackedObject> reached,
            ImmutableArray<object> runs)
        {
            var position = new Dictionary<TrackedObject, TrackedObject>(ReferenceEqualityComparer.Instance);
            lock (Positions)
            {
                for (var i = 0; i < reached.Length; i++)
                {
                    if (Positions.Count == i)
                        Positions.Add(new TrackedObject(null));
                    position[reached[i]] = Positions[i];
                }
            }

            TracedValue Map(TracedValue value) =>
                value is ReferenceValue { Object: var o } && position.TryGetValue(o, out var at) ? new ReferenceValue(at) : value;

            var parts = ImmutableArray.CreateBuilder<object>();
            parts.Add(bound.Length);
            foreach (var value in bound)
                parts.Add(Map(value));
            parts.Add(captured.Length);
            foreach (var value in captured)
                parts.Add(Map(value));
            foreach (var tracked in reached)
            {
                parts.Add(tracked.Creation ?? (object)tracked);
                parts.Add(tracked.State.Map(Map));
            }
            foreach (var run in runs)
                parts.Add(run);
            return new ShapeKey(body, ended, foreign, parts.ToImmutable());
        }

        public bool Equals(ShapeKey? other) =>
            other != null && _hash == other._hash && _body == other._body && _ended == other._ended && _foreign == other._foreign
            && _parts.SequenceEqual(other._parts);

        public override bool Equals(object? obj) => Equals(obj as ShapeKey);

        public override int GetHashCode() => _hash;
    }

    /// <summary>The locals a local function captures from the bodies around it, and whether it writes one of them.</summary>
    private sealed record Captures(IReadOnlyList<ISymbol> Symbols, IReadOnlyList<ISymbol> Written)
    {
        public static Captures None { get; } = new([], []);

        /// <summary>Whether the function writes a variable it captures.</summary>
        public bool Writes => Written.Count > 0;
    }

    private readonly Dictionary<SyntaxNode, Captures> _captures = [];

    /// <summary>
    /// The captures of <paramref name="body"/>: none unless it is the body of a local function. A local function it
    /// calls reads and writes for it: its captures from outside this one are this one's too.
    /// </summary>
    private Captures CapturesOf(SyntaxNode body)
    {
        if (_captures.TryGetValue(body, out var known))
            return known;
        var order = new Dictionary<SyntaxNode, (int Index, int Low)>();
        var stack = new List<SyntaxNode>();
        var onStack = new HashSet<SyntaxNode>();
        Component(body, order, stack, onStack);
        return _captures[body];
    }

    /// <summary>What a body of a local function uses itself: the variables from outside it, those it writes, the local functions it calls or passes.</summary>
    private sealed record DirectUse(List<ISymbol> Symbols, List<ISymbol> Written, List<SyntaxNode> Callees, Func<ISymbol, bool> Inside);

    private readonly Dictionary<SyntaxNode, DirectUse> _directUses = [];

    private DirectUse DirectUseOf(SyntaxNode body)
    {
        if (_directUses.TryGetValue(body, out var known))
            return known;
        var symbols = new List<ISymbol>();
        var written = new List<ISymbol>();
        var callees = new List<SyntaxNode>();
        Func<ISymbol, bool> inside = static _ => false;
        if (body.Parent is LocalFunctionStatementSyntax function && Model(body.SyntaxTree) is { } model)
        {
            inside = symbol => symbol.DeclaringSyntaxReferences.Any(r => r.SyntaxTree == function.SyntaxTree && function.Span.Contains(r.Span));
            // Every name: a variable, or a local function called or passed — generic ones included (G<int>()).
            foreach (var identifier in body.DescendantNodesAndSelf().OfType<SimpleNameSyntax>())
            {
                if (model.GetSymbolInfo(identifier).Symbol is not { } symbol)
                    continue;

                if (symbol is IMethodSymbol { MethodKind: MethodKind.LocalFunction } localFunction
                    && (localFunction.OriginalDefinition.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() as LocalFunctionStatementSyntax) is { } declaration
                    && ((SyntaxNode?)declaration.Body ?? declaration.ExpressionBody) is { } calledBody)
                {
                    // A call of itself adds nothing; each local function counts once.
                    if (calledBody != body && !callees.Contains(calledBody))
                        callees.Add(calledBody);
                    continue;
                }

                if (identifier is not IdentifierNameSyntax || symbol is not (ILocalSymbol or IParameterSymbol) || inside(symbol))
                    continue;
                if (!symbols.Contains(symbol, SymbolEqualityComparer.Default))
                    symbols.Add(symbol);
                var writes = identifier.Parent switch
                {
                    AssignmentExpressionSyntax assignment => assignment.Left == identifier,
                    ArgumentSyntax argument => !argument.RefKindKeyword.IsKind(SyntaxKind.None) && !argument.RefKindKeyword.IsKind(SyntaxKind.InKeyword),
                    // Only an increment or a decrement writes: `!`, `-`, `~` and the null-forgiving `!` read.
                    PrefixUnaryExpressionSyntax prefix => prefix.IsKind(SyntaxKind.PreIncrementExpression) || prefix.IsKind(SyntaxKind.PreDecrementExpression),
                    PostfixUnaryExpressionSyntax postfix => postfix.IsKind(SyntaxKind.PostIncrementExpression) || postfix.IsKind(SyntaxKind.PostDecrementExpression),
                    RefExpressionSyntax => true,
                    _ => false,
                };
                if (writes && !written.Contains(symbol, SymbolEqualityComparer.Default))
                    written.Add(symbol);
            }
        }

        return _directUses[body] = new DirectUse(symbols, written, callees, inside);
    }

    /// <summary>
    /// The captures of every body the local functions from <paramref name="body"/> reach (Tarjan's strongly connected
    /// components): a local function it calls reads and writes for it, so its captures from outside the caller are the
    /// caller's too. The functions of one cycle are solved together to a fixed point; every body is answered once, so
    /// the work is polynomial in the local functions however their calls branch and join (ИНВ-5).
    /// </summary>
    private void Component(
        SyntaxNode body, Dictionary<SyntaxNode, (int Index, int Low)> order, List<SyntaxNode> stack, HashSet<SyntaxNode> onStack)
    {
        var index = order.Count;
        order[body] = (index, index);
        stack.Add(body);
        onStack.Add(body);
        foreach (var callee in DirectUseOf(body).Callees)
        {
            if (_captures.ContainsKey(callee))
                continue;
            if (!order.ContainsKey(callee))
            {
                Component(callee, order, stack, onStack);
                order[body] = (index, Math.Min(order[body].Low, order[callee].Low));
            }
            else if (onStack.Contains(callee))
                order[body] = (index, Math.Min(order[body].Low, order[callee].Index));
        }

        if (order[body].Low != index)
            return;
        var start = stack.IndexOf(body);
        var members = stack.GetRange(start, stack.Count - start);
        stack.RemoveRange(start, stack.Count - start);
        onStack.ExceptWith(members);

        var symbols = members.ToDictionary(m => m, m => new List<ISymbol>(DirectUseOf(m).Symbols));
        var written = members.ToDictionary(m => m, m => new List<ISymbol>(DirectUseOf(m).Written));
        for (var changed = true; changed;)
        {
            changed = false;
            foreach (var member in members)
            {
                var use = DirectUseOf(member);
                foreach (var callee in use.Callees)
                {
                    var (calleeSymbols, calleeWritten) = _captures.TryGetValue(callee, out var done)
                        ? (done.Symbols, done.Written)
                        : ((IReadOnlyList<ISymbol>)symbols[callee], (IReadOnlyList<ISymbol>)written[callee]);
                    // A variable of the caller itself that the callee writes is the caller's own: not a write of a capture.
                    foreach (var captured in calleeSymbols.Where(c => !use.Inside(c) && !symbols[member].Contains(c, SymbolEqualityComparer.Default)).ToList())
                    {
                        symbols[member].Add(captured);
                        changed = true;
                    }
                    foreach (var captured in calleeWritten.Where(c => !use.Inside(c) && !written[member].Contains(c, SymbolEqualityComparer.Default)).ToList())
                    {
                        written[member].Add(captured);
                        changed = true;
                    }
                }
            }
        }

        foreach (var member in members)
        {
            _captures[member] = symbols[member].Count == 0 && written[member].Count == 0 ? Captures.None : new Captures(symbols[member], written[member]);
        }
    }

    /// <summary>The value a captured local has in the bodies on the path, nearest first.</summary>
    private TracedValue CapturedLocal(ISymbol symbol)
    {
        for (var i = _frames.Count - 1; i >= 0; i--)
        {
            if (_frames[i].Env.TryGetValue(symbol, out var value))
                return value;
        }
        return TracedValue.Unknown;
    }

    /// <summary>Keys of locals and parameters: by symbol when bound, by name otherwise.</summary>
    private sealed class KeyComparer : IEqualityComparer<object>
    {
        public static KeyComparer Instance { get; } = new();

        public new bool Equals(object? x, object? y) =>
            x is ISymbol a && y is ISymbol b ? SymbolEqualityComparer.Default.Equals(a, b) : object.Equals(x, y);

        public int GetHashCode(object obj) => obj is ISymbol symbol ? SymbolEqualityComparer.Default.GetHashCode(symbol) : obj.GetHashCode();
    }
}
