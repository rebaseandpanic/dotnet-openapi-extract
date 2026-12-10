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
/// An object of several statements (US-5) is computed while the only ways to it are locals and members of other
/// such objects in code the walk reads. The first event that gives it another way — a holder the walk does not
/// follow, code it does not read, a delegate it does not read, a return, <c>ref</c>/<c>out</c>, a choice, a
/// write of a delegate of a registration — makes it and all it reaches gone for good, with the place of that
/// event: no later write makes it known again.
/// </para>
/// <para>
/// A body whose arguments and captures reach such an object is walked anew at every call. A body that reaches
/// none is read once per key: its node, the values of its parameters and captures, whether the configuration
/// has ended, whether it runs under a foreign registration; and its traced body is replayed at every call
/// with that key. A summary that stopped at a body above it on the path holds where those bodies are on the
/// path again, and is never replayed under a path that holds a body it entered.
/// </para>
/// <para>
/// Each body is walked a bounded number of times (ИНВ-5): a call past the bound is not read. It takes nothing
/// of another call: a call that receives configuration is a registration whose writes are not seen, and the
/// objects it receives are gone at the call.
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
    /// A delegate of a registration being read, the body it is read in, and the serial of the first object created in it: an
    /// object created before it is one it reaches only through what it captures.
    /// </summary>
    private sealed class HostDelegate(SyntaxNode node, int frame, long objects)
    {
        /// <summary>The lambda, or the declaration of the method a group of a registration names.</summary>
        public SyntaxNode Lambda { get; } = node;

        public int Frame { get; } = frame;

        public long Objects { get; } = objects;
    }

    /// <summary>The number of frames created so far.</summary>
    private long _frameSerial;

    /// <summary>The frame each cell of a captured variable belongs to: the frame that declares the variable.</summary>
    private readonly Dictionary<VariableCell, Frame> _cellFrames = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The cells each traced body holds that its walk did not make (Л2, Н2): the cells of variables of the frames around it,
    /// and the cells its key was given — which its caller proves again.
    /// </summary>
    private readonly Dictionary<TracedBody, ImmutableHashSet<VariableCell>> _freeCells = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The values of the configuration held where the walk does not follow them (Н6): a body the walk does not read may
    /// read any of them. The list only grows.
    /// </summary>
    private readonly List<TracedValue> _hidden = [];

    /// <summary>The number of objects the walk has created: the serial of the next one.</summary>
    private long _objectSerial;

    /// <summary>The traced bodies whose cells were not all gathered (Н1): neither they nor a body that calls them is replayed.</summary>
    private readonly HashSet<TracedBody> _partlyGathered = new(ReferenceEqualityComparer.Instance);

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
            {
                // What a method that returns a value gives goes where the walk does not follow it (US-5 «уход»).
                var value = Eval(arrow.Expression);
                if (arrow.Parent is not (MethodDeclarationSyntax { ReturnType: PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.VoidKeyword } }
                    or LocalFunctionStatementSyntax { ReturnType: PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.VoidKeyword } }))
                    Escape([value], arrow);
                break;
            }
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
        // A body whose arguments and captures reach an object of several statements is walked anew at every call: what it
        // does depends on the state of the object and on what the object holds (US-5 «через метод»). Only a body that
        // reaches none is kept as a summary of its key.
        var fresh = ValueStore.Reached(bound.Concat(captured)).Any();
        // The run of a registration of a document the options or the document it receives come from is part of its key
        // (И3): an action of the body takes the name of that run, and a summary read under another run would give it
        // the name of that one.
        var key = new SummaryKey(body, bound, captured, _configurationEnded, RunsOf(bound.Concat(captured))) { Foreign = foreign };
        // A summary holds where the bodies it entered are not on the path, and the bodies its walk found on the path —
        // whose calls it did not follow — are on it again: the walk would enter and stop at the same bodies.
        Summary? summary = null;
        var replay = !fresh && _summaries.TryGetValue(key, out summary)
            && !summary.Entered.Any(_stack.Contains) && summary.Cut.All(_stack.Contains)
            // The cells of the frames around it the summary depends on are the cells a walk here would take (Л2).
            && summary.Frames.All(_frames.Contains);
        if (!replay && _walks.GetValueOrDefault(body) >= WalkBudget)
        {
            // ИНВ-5: the body was walked as many times as the walk follows one body.
            NotFollowed(call, callLink, bound, captured, captures);
            return;
        }

        if (replay)
        {
            _frame.Cut.UnionWith(summary!.Cut);
        }
        else
        {
            // A replay of a body around it would repeat this walk without counting it against the bound (ИНВ-5): no body on
            // the path is kept as a summary.
            if (fresh)
            {
                foreach (var frame in _frames)
                    frame.WalkedAnewInside = true;
            }
            _walks[body] = _walks.GetValueOrDefault(body) + 1;
            summary = Summarize(key, parameters, fresh);
        }

        foreach (var entered in summary!.Entered)
            _frame.Entered.Add(entered);
        _frame.Entries.Add(new CallEntry(call, _links.Add(callLink), summary.Body));
        // The configuration ends with the body only when the call to it is proved to run.
        if (summary.EndsConfiguration && callLink.IsProved)
            _configurationEnded = true;
    }

    private Summary Summarize(SummaryKey key, SeparatedSyntaxList<ParameterSyntax> parameters, bool fresh)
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
        var keyCells = HoldingsOf(key.Arguments.Concat(key.Captured)).Cells;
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

        var summary = new Summary(new TracedBody(key.Body, frame.Entries), frame.Entered.ToImmutableHashSet(), ended) { Cut = cuts };
        // The cells it holds, at every depth of its calls, that are not variables of a frame its walk made (Л2, Н2): a
        // variable of such a frame is written only while its frame runs. The cells the key of a call in it proved are
        // proved for that call only: this body holds them too, and its caller proves them again with its own key.
        var holdings = HoldingsOf(summary.Body.Entries.OfType<ActionEntry>().SelectMany(e => ViewValues(e.Action)));
        var held = holdings.Cells
            .Union(summary.Body.Entries.OfType<CallEntry>().SelectMany(c => _freeCells.GetValueOrDefault(c.Body, [])))
            .Where(c => !(_cellFrames.TryGetValue(c, out var home) && home.Serial >= frame.Serial))
            .ToImmutableHashSet<VariableCell>(ReferenceEqualityComparer.Instance);
        _freeCells[summary.Body] = held;
        // Of them, the ones its own key does not prove: a cell of a frame around it is the same where that frame is on the
        // path.
        var free = held.Where(c => !keyCells.Contains(c)).ToImmutableHashSet<VariableCell>(ReferenceEqualityComparer.Instance);
        // Cells it holds past what the gathering visits, here or in a body it calls, are not known to be proved: no
        // replay of it nor of a body that calls it (Н1).
        if (!holdings.Complete || summary.Body.Entries.OfType<CallEntry>().Any(c => _partlyGathered.Contains(c.Body)))
            _partlyGathered.Add(summary.Body);
        var replayable = !fresh && !_partlyGathered.Contains(summary.Body) && free.All(_cellFrames.ContainsKey)
            // A call past the bound in it read the values held where the walk does not follow them, which grow: the next
            // call may find more (П2).
            && !frame.NotFollowedInside
            // A replay does not mark a variable of the frames around it again: the next call has frames of its own.
            && !frame.MarksAFrameAround
            // A body walked anew in it is walked anew at every call of it, and counted (ИНВ-5).
            && !frame.WalkedAnewInside;
        summary = summary with { Frames = [.. free.Select(c => _cellFrames.GetValueOrDefault(c)).OfType<Frame>().Distinct()] };
        // A local function that writes a local it captures changes its caller, which a replay would not do. A body
        // that stopped at a body on the path above it is kept with those bodies (Cut): it holds where they are on the
        // path again.
        if (replayable && !CapturesOf(key.Body).Writes)
            _summaries[key] = summary;
        return summary;
    }

    /// <summary>The most times the walk reads one body before it stops following its calls (ИНВ-5).</summary>
    private const int WalkBudget = 256;

    /// <summary>How many times each body was walked.</summary>
    private readonly Dictionary<SyntaxNode, int> _walks = [];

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
        // What it does depends on the values held where the walk does not follow them, which grow: no body on the path is
        // kept as a summary (П2).
        foreach (var frame in _frames)
            frame.NotFollowedInside = true;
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

        // Every object its arguments and captures reach goes where the walk does not follow it (US-5 «уход»), and so does
        // every later value of a variable it captures: it may keep a delegate over it.
        Escape(bound.Concat(captured), call);
        foreach (var symbol in captures.Symbols)
            MarkEscaping(symbol, new FailedValue(call, ValueFailureKind.Escaped));
        // A registration proved to configure other options writes nothing of the host's (ПР-5).
        if (!captures.Writes || _configurationEnded || InForeign)
            return;
        // Only a variable it writes: one it reads keeps its value.
        foreach (var symbol in captures.Written)
        {
            if (OwnerOf(symbol) is { } owner)
                SetLocal(owner, symbol, new FailedValue(call, ValueFailureKind.NotStraight), call);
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
        var pushed = new List<(ConfigurationLink Link, string Label, List<(TrackedObject Object, ObjectState State)> States, Dictionary<object, TracedValue> Locals)>();
        string? skipUntil = null;
        // The values before the first conditional exit: what the code after it writes may not be written (US-5).
        List<(TrackedObject Object, ObjectState State)>? beforeExit = null;
        Dictionary<object, TracedValue>? localsBeforeExit = null;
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
                        ConditionalizeSince(entry.States, entry.Locals, entry.Link.Node);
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
                ConditionalizeSince(entry.States, entry.Locals, entry.Link.Node);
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
                    pushed.Add((link, exit.Label!, Snapshot(), new Dictionary<object, TracedValue>(_frame.Env, _frame.Env.Comparer)));
                }
                else
                {
                    beforeExit ??= Snapshot();
                    localsBeforeExit ??= new Dictionary<object, TracedValue>(_frame.Env, _frame.Env.Comparer);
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
            ConditionalizeSince(entry.States, entry.Locals, entry.Link.Node);
        if (beforeExit != null)
            ConditionalizeSince(beforeExit, localsBeforeExit!, firstExit!);
        return exits;
    }

    /// <summary>
    /// What was written since <paramref name="states"/> and <paramref name="locals"/> were taken may not have been
    /// written: the objects and the locals of the store it changed are conditional from there (US-5).
    /// </summary>
    private void ConditionalizeSince(
        List<(TrackedObject Object, ObjectState State)> states, Dictionary<object, TracedValue> locals, SyntaxNode node)
    {
        Conditionalize(states);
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
                // The value is not traced; the calls in it run, and an object it gives goes where the walk does not follow
                // it (US-5 «уход»).
                if (ret.Expression is { } value)
                    Escape([Eval(value)], ret);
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
                // The variable of the loop holds what the walk does not tell apart (US-5 «уход»).
                Escape([Eval(loop.Expression)], loop.Expression);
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
                // Its Dispose is code the walk does not read (US-5 «уход»).
                if (usingStatement.Expression != null)
                    Escape([Eval(usingStatement.Expression)], usingStatement.Expression);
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
                    Escape([Eval(yield.Expression)], yield);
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
            var key = KeyOf(symbol, variable.Identifier.Text);
            // Only a lambda or a method group is looked up as the one value of its local: the lookup reads the whole body.
            var single = variable.Initializer is { } written
                         && ObjectView.Strip(written.Value) is var stripped
                         && (stripped is AnonymousFunctionExpressionSyntax || stripped is MemberAccessExpressionSyntax candidate && IsGroup(candidate))
                         && _targets.SingleValueOf(variable, symbol) != null
                ? stripped
                : null;
            // A lambda that is the one value of its local is read where the local is registered (ПР-4); anywhere else the
            // local goes, it is a delegate the walk does not read (US-5 «уход»). A method group that is its one value is read
            // there too, on the receiver the group was created on here.
            TracedValue value;
            if (variable.Initializer is not { } initializer || single is AnonymousFunctionExpressionSyntax)
                value = TracedValue.Unknown;
            else if (single is MemberAccessExpressionSyntax group && IsGroup(group))
            {
                _frame.GroupReceivers[key] = GroupReceiver(group);
                value = TracedValue.Unknown;
            }
            else
                value = Stored(initializer.Value, Typed(Eval(initializer.Value), symbol?.Type, variable), variable);
            SetLocal(_frame, key, value, variable);
        }
    }

    /// <summary>
    /// Whether <paramref name="member"/> names a method group: bound to a method, or — on the path of ПР-8 — a name on an
    /// object of the document metadata that binds to nothing where it is neither called, read through nor written: every
    /// property of such an object binds, so it is a method the compilation of the walk does not see, an extension of a
    /// namespace imported only implicitly among them. The object is one by the type its receiver binds to, or, where that
    /// type does not bind either, by the value the walk holds for the receiver.
    /// </summary>
    private bool IsGroup(MemberAccessExpressionSyntax member)
    {
        if (Model(member.SyntaxTree) is not { } model)
            return false;
        var info = model.GetSymbolInfo(member);
        if ((info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) is { } symbol)
            return symbol is IMethodSymbol;
        if (!ValueStore.IsTrackedType(model.GetTypeInfo(member.Expression).Type)
            && ValueStore.Deref(ValueOfPath(member.Expression)) is not ReferenceValue)
            return false;
        return member.Parent switch
        {
            InvocationExpressionSyntax call => call.Expression != member,
            MemberAccessExpressionSyntax outer => outer.Expression != member,
            ConditionalAccessExpressionSyntax access => access.Expression != member,
            AssignmentExpressionSyntax assignment => assignment.Right == member,
            _ => true,
        };
    }

    /// <summary>
    /// The receiver of the method group <paramref name="group"/>, evaluated here, where the delegate is created: a delegate
    /// over an instance method, or over one the walk does not bind, holds it and runs code the walk does not read on it
    /// there (US-5 «уход»).
    /// </summary>
    private TracedValue GroupReceiver(MemberAccessExpressionSyntax group)
    {
        var receiver = Eval(group.Expression);
        if (Model(group.SyntaxTree)?.GetSymbolInfo(group) is not { } info
            || (info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) is not IMethodSymbol { IsStatic: true })
            Escape([receiver], group);
        return receiver;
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
        var value = EvalExpression(expression);
        // A conversion of the project or of another assembly — the cast written here, or one the compiler applies to the
        // value where it stands — runs code on the value: an object it reaches goes where the walk does not follow it
        // (US-5 «уход»).
        if (RunsAConversion(expression))
            Escape([value], expression);
        return value;
    }

    /// <summary>
    /// Whether a user-defined conversion runs on the value of <paramref name="expression"/>: the conversion of a cast, or the
    /// conversion the compiler applies to the expression where it stands.
    /// </summary>
    private bool RunsAConversion(ExpressionSyntax expression)
    {
        if (Model(expression.SyntaxTree) is not { } model)
            return false;
        if (model.GetConversion(expression).IsUserDefined)
            return true;
        return expression is CastExpressionSyntax cast
               && model.GetTypeInfo(cast.Type).Type is { TypeKind: not TypeKind.Error } type
               && model.ClassifyConversion(cast.Expression, type, isExplicitInSource: true).IsUserDefined;
    }

    private TracedValue EvalExpression(ExpressionSyntax expression)
    {
        switch (expression)
        {
            case ParenthesizedExpressionSyntax paren:
                return Eval(paren.Expression);

            case CastExpressionSyntax cast:
                return Eval(cast.Expression);

            case PostfixUnaryExpressionSyntax bang when bang.IsKind(SyntaxKind.SuppressNullableWarningExpression):
                return Eval(bang.Operand);

            case BinaryExpressionSyntax asCast when asCast.IsKind(SyntaxKind.AsExpression):
                return Eval(asCast.Left);

            case AnonymousFunctionExpressionSyntax lambda:
                // A lambda the walk reads is read where it is called or registered, never as a value: as a value it goes to
                // code the walk does not read, and so does what it captures (US-5 «уход»).
                EscapeDelegate(lambda, lambda);
                return TracedValue.Unknown;

            case SimpleNameSyntax name:
            {
                var value = name is IdentifierNameSyntax identifier ? Lookup(identifier) : TracedValue.Unknown;
                // A local function — named alone or with its type arguments — or a delegate variable named as a value: what
                // it captures goes where the walk does not follow it (US-5 «уход»).
                if (Model(name.SyntaxTree)?.GetSymbolInfo(name) is { } info
                    && (info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) is IMethodSymbol { MethodKind: MethodKind.LocalFunction } or ILocalSymbol { Type.TypeKind: TypeKind.Delegate })
                    EscapeDelegate(name, name);
                return value;
            }

            case InvocationExpressionSyntax invocation:
                return EvalInvocation(invocation);

            case MemberAccessExpressionSyntax member when IsGroup(member):
                GroupReceiver(member);
                return TracedValue.Unknown;

            case MemberAccessExpressionSyntax member:
                return EvalMemberAccess(member, Eval(member.Expression));

            case MemberBindingExpressionSyntax binding:
                return EvalMember(binding, binding.Name.Identifier.Text, _conditionalReceiver);

            // A choice gives a value the walk does not know: an object it may give is reachable where the walk does not
            // follow it (US-5 «уход»).
            case ConditionalAccessExpressionSyntax access:
            {
                var receiver = Eval(access.Expression);
                var savedReceiver = _conditionalReceiver;
                var whenNotNull = Conditionally(LinkKind.ConditionalAccess, access.WhenNotNull, () =>
                {
                    _conditionalReceiver = receiver;
                    return Eval(access.WhenNotNull);
                });
                _conditionalReceiver = savedReceiver;
                Escape([whenNotNull], access);
                return TracedValue.Unknown;
            }

            case ConditionalExpressionSyntax ternary:
            {
                Eval(ternary.Condition);
                var whenTrue = Conditionally(LinkKind.ConditionalArm, ternary.WhenTrue, () => Eval(ternary.WhenTrue));
                var whenFalse = Conditionally(LinkKind.ConditionalArm, ternary.WhenFalse, () => Eval(ternary.WhenFalse));
                if (Equals(whenTrue, whenFalse))
                    return whenTrue;
                Escape([whenTrue, whenFalse], ternary);
                return TracedValue.Unknown;
            }

            case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.LogicalAndExpression) || binary.IsKind(SyntaxKind.LogicalOrExpression):
                Eval(binary.Left);
                Conditionally(LinkKind.LogicalRight, binary.Right, () => Eval(binary.Right));
                return TracedValue.Unknown;

            case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.CoalesceExpression):
            {
                var left = Eval(binary.Left);
                var right = Conditionally(LinkKind.CoalesceRight, binary.Right, () => Eval(binary.Right));
                Escape([left, right], binary);
                return TracedValue.Unknown;
            }

            case SwitchExpressionSyntax switchExpression:
            {
                Eval(switchExpression.GoverningExpression);
                var arms = new List<TracedValue>();
                foreach (var arm in switchExpression.Arms)
                {
                    arms.Add(Conditionally(LinkKind.SwitchArm, arm, () =>
                    {
                        if (arm.WhenClause != null)
                            Eval(arm.WhenClause.Condition);
                        return Eval(arm.Expression);
                    }));
                }
                Escape(arms, switchExpression);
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
                // An expression the walk does not trace — an array, a collection, a tuple, an anonymous object, an
                // interpolation, an operator: a value of the configuration in it is held where the walk does not follow it
                // (Н6), and so is an object it holds (US-5 «уход»). Only a comparison and a test of the type that declares
                // nothing keep their operands where they are.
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
                        case InterpolationSyntax interpolation:
                            parts.Add(Eval(interpolation.Expression));
                            break;
                    }
                }
                if (!KeepsItsOperands(expression))
                    Hide(parts, expression);
                return TracedValue.Unknown;
            }
        }
    }

    /// <summary>
    /// Whether <paramref name="expression"/> leaves its operands where they are: a comparison the compiler proves built in,
    /// its operands reaching it with no conversion that runs code, a test of the type or of a pattern that declares no variable. Any other form the walk does not trace may keep an
    /// operand: an operator of the project or of another assembly runs code on it.
    /// </summary>
    private bool KeepsItsOperands(ExpressionSyntax expression) => expression switch
    {
        BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.EqualsExpression) || binary.IsKind(SyntaxKind.NotEqualsExpression) =>
            Model(binary.SyntaxTree) is { } model
            && model.GetSymbolInfo(binary).Symbol is IMethodSymbol { MethodKind: MethodKind.BuiltinOperator }
            && ReachesTheOperatorAsItIs(model, binary.Left) && ReachesTheOperatorAsItIs(model, binary.Right),
        BinaryExpressionSyntax binary => binary.IsKind(SyntaxKind.IsExpression),
        IsPatternExpressionSyntax pattern => !pattern.Pattern.DescendantNodesAndSelf().OfType<SingleVariableDesignationSyntax>().Any(),
        _ => false,
    };

    /// <summary>
    /// Whether the operand <paramref name="operand"/> reaches a built-in comparison as it is: converted by identity, by a
    /// reference conversion or as the null literal. A user-defined conversion anywhere in it sends what it reaches away
    /// where it runs (<see cref="Eval"/>).
    /// </summary>
    private static bool ReachesTheOperatorAsItIs(SemanticModel model, ExpressionSyntax operand)
    {
        var conversion = model.GetConversion(operand);
        return conversion.Exists && !conversion.IsUserDefined
               && (conversion.IsIdentity || conversion.IsReference || conversion.IsNullLiteral);
    }

    private TracedValue EvalAssignment(AssignmentExpressionSyntax assignment)
    {
        if (assignment.IsKind(SyntaxKind.CoalesceAssignmentExpression))
        {
            // The write happens only when the member is null: a field write under the condition of ??=.
            EvalWayOf(assignment.Left);
            var written = Conditionally(LinkKind.CoalesceRight, assignment.Right, () =>
            {
                var right = Eval(assignment.Right);
                if (assignment.Left is MemberAccessExpressionSyntax)
                {
                    WriteMember(assignment, right);
                    RecordFieldWrite(assignment, assignment.Left);
                }
                else if (LocalKey(assignment.Left) == null)
                    Hide([right], assignment);
                return right;
            });
            // A local function that may give a variable of the body around it a value: what it held and what it may be given
            // go where the walk does not follow them there (US-5 «уход»).
            if (ForgetCaptured(assignment.Left, assignment))
                Escape([written], assignment);
            else if (LocalKey(assignment.Left) is { } coalesced)
            {
                // The local holds what it held or the value written, which the walk does not tell apart: both are
                // reachable through it, and both go where the walk does not follow them (US-5 «уход»).
                Escape([_frame.Env.GetValueOrDefault(coalesced) ?? TracedValue.Unknown, written], assignment);
                SetLocal(_frame, coalesced, ValueStore.IsStored(_frame.Env.GetValueOrDefault(coalesced))
                    ? new FailedValue(assignment, ValueFailureKind.ConditionalWrite)
                    : TracedValue.Unknown, assignment);
            }
            return TracedValue.Unknown;
        }

        EvalWayOf(assignment.Left);
        var value = Eval(assignment.Right);
        if (LocalKey(assignment.Left) is { } key)
        {
            // A local function writes a variable of the body around it, which the walk does not follow there: the value
            // goes where the walk does not follow it (US-5 «уход»).
            if (ForgetCaptured(assignment.Left))
            {
                Escape([value], assignment);
                return value;
            }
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
            // A field or a property named alone, or any other target: a place the walk does not follow (Н6, US-5 «уход»).
            if (assignment.Left is not IdentifierNameSyntax)
                Eval(assignment.Left);
            Hide([value], assignment);
        }
        return value;
    }

    /// <summary>
    /// Evaluates the indices on the way to the member <paramref name="target"/> writes, before its value, in the order C#
    /// runs them: the way itself is read without evaluating it (<see cref="ValueOfPath"/>), and an index may run code — a
    /// call, a user-defined conversion — whose effects stand there (US-5 «уход»). The target of an indexed write evaluates
    /// its own receiver and indices.
    /// </summary>
    private void EvalWayOf(ExpressionSyntax target)
    {
        if (target is not MemberAccessExpressionSyntax member)
            return;
        var indices = new Stack<ArgumentSyntax>();
        for (var way = ObjectView.Strip(member.Expression); ; )
        {
            switch (way)
            {
                case MemberAccessExpressionSyntax inner:
                    way = ObjectView.Strip(inner.Expression);
                    continue;
                case ElementAccessExpressionSyntax element:
                    foreach (var argument in element.ArgumentList.Arguments.Reverse())
                        indices.Push(argument);
                    way = ObjectView.Strip(element.Expression);
                    continue;
            }
            break;
        }
        while (indices.TryPop(out var index))
            Eval(index.Expression);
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
        Hide(held, creation);

        var type = Model(creation.SyntaxTree)?.GetTypeInfo(creation).Type as INamedTypeSymbol;
        if (ValueStore.IsTracked(creation, type))
            return Create(creation);

        if (creation.Initializer != null)
        {
            // Each member or entry of the initializer holds its value there, an indexed entry its key too: what it holds
            // goes there, at that member or entry.
            foreach (var expression in creation.Initializer.Expressions)
            {
                held.Clear();
                if (expression is AssignmentExpressionSyntax { Left: ImplicitElementAccessSyntax indexed })
                {
                    foreach (var key in indexed.ArgumentList.Arguments)
                        held.Add(Eval(key.Expression));
                }
                held.Add(Eval(expression is AssignmentExpressionSyntax member ? member.Right : expression));
                Hide(held, expression);
            }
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
        if (symbol is ILocalSymbol or IParameterSymbol && OwnerOf(symbol) is { } owner)
            return CapturedByDelegate(owner, symbol, symbol, owner.Env[symbol]);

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
        // the object (ПР-7) — also when the way does not lead to an object now, or is deeper than its resolution: the read
        // keeps the way, and a write through it reaches all the start of the way reaches (US-5 «уход»). Any other member
        // of an object the walk follows is read as its last write gave it (US-5).
        var resolved = ValueStore.Deref(receiver);
        if (receiver is CapturedValue or DeferredMemberValue && IsWayOfMembers(resolved))
            return new DeferredMemberValue(receiver, name);
        if (resolved is ReferenceValue { Object: var owner })
        {
            var state = owner.State;
            if (state.Member(name) is { } member)
                return member.Value;
            if (state.Failure != null)
                return state.Failure;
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
        // nameof runs nothing.
        if (invocation.Expression is IdentifierNameSyntax { Identifier.Text: "nameof" } && MethodOf(invocation) == null)
            return TracedValue.Unknown;

        var value = EvalCall(invocation);

        // A variable passed by ref or out may hold another value after the call, and what it held goes where the walk does
        // not follow it (US-5 «уход»).
        foreach (var argument in invocation.ArgumentList.Arguments)
        {
            if (argument.RefKindKeyword.IsKind(SyntaxKind.RefKeyword) || argument.RefKindKeyword.IsKind(SyntaxKind.OutKeyword))
            {
                Escape([ValueOfPath(argument.Expression)], invocation);
                Forget(argument.Expression, invocation);
            }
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
            || _frame.Env.ContainsKey(symbol)
            || OwnerOf(symbol) is not { } owner)
            return false;
        // What it held may still be what it holds, through a way the walk does not follow (US-5 «уход»).
        Escape([owner.Env[symbol]], place ?? identifier);
        SetLocal(owner, symbol, ValueStore.IsStored(owner.Env[symbol])
            ? new FailedValue(place ?? identifier, ValueFailureKind.NotStraight)
            : Typed(TracedValue.Unknown, TypeOf(symbol), identifier), place ?? identifier);
        return true;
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

        // Code the tool does not read may keep what it receives anywhere (Н6), and change it in any way (US-5 «уход»).
        Hide(invocation.ArgumentList.Arguments.Select(a => Eval(a.Expression)).ToList(), invocation);

        // An entry added to a dictionary the walk follows (the scopes of a flow); else the receiver, and a delegate
        // variable the call invokes, go to code the tool does not read (US-5 «уход»).
        if (!ChangeTracked(invocation, name))
        {
            Escape([receiver], invocation);
            EscapeDelegate(invocation.Expression, invocation);
        }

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
        TracedValue receiver, OptionsRef? options, IReadOnlyList<int> arity, TracedValue? groupReceiver = null)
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

        ReadOtherDelegate(registration, name, value, arguments, receiver, options, arity, groupReceiver);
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
        _hostDelegates.Add(new HostDelegate(lambda, _frame.Index, _objectSerial));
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
                {
                    // What a delegate that returns a value gives goes to the host, which the walk does not read (US-5 «уход»).
                    var value = Eval(expression);
                    if (Model(lambda.SyntaxTree)?.GetSymbolInfo(lambda).Symbol is not IMethodSymbol { ReturnsVoid: true })
                        Escape([value], expression);
                    break;
                }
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

    /// <summary>
    /// Evaluates the arguments of <paramref name="invocation"/>; a lambda is not read unless <paramref name="delegates"/>, and
    /// what it captures then goes where the walk does not follow it (US-5 «уход»).
    /// </summary>
    private void EvalArguments(InvocationExpressionSyntax invocation, bool delegates)
    {
        foreach (var argument in invocation.ArgumentList.Arguments)
        {
            if (!delegates && ObjectView.Strip(argument.Expression) is AnonymousFunctionExpressionSyntax lambda)
            {
                EscapeDelegate(lambda, lambda);
                continue;
            }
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
        // The receiver of an instance method is its this, which the walk does not follow (US-5 «уход»).
        if (symbol is { IsStatic: false, IsExtensionMethod: false } || symbol == null && !target.ReceiverIsThis)
            Escape([receiver], invocation);
        var arguments = ArgumentValues(invocation, symbol, receiver, target.ReceiverIsThis);

        // A method of the project without a body the walk reads binds no parameter: every argument escapes.
        if (target.Candidates.Count == 0)
            arguments(null);
        foreach (var candidate in target.Candidates)
            EnterDeclaration(invocation, link, candidate, arguments(candidate));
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
    /// The values of the arguments of a call of the project, evaluated here once, in order, bound to the parameters of each
    /// declaration it may run (ПР-4, ПР-8): the receiver to the <c>this</c> parameter of an extension, a named argument by
    /// its name, the others in order; a parameter without an argument is not traced. The parameters are those of
    /// <paramref name="method"/> when the call binds, else those the declaration is written with. An argument that lands in
    /// <c>params</c> or past every parameter goes into an array the walk does not follow, and so does every argument and
    /// the receiver of a declaration without a body (US-5 «уход»).
    /// </summary>
    private Func<SyntaxNode?, Func<int, TracedValue>> ArgumentValues(
        InvocationExpressionSyntax invocation, IMethodSymbol? method, TracedValue receiver, bool receiverIsThis)
    {
        var arguments = invocation.ArgumentList.Arguments.Select(a => (Argument: a, Value: ArgumentValue(a.Expression))).ToList();
        var definition = method?.ReducedFrom ?? method;
        return declaration =>
        {
            var parameters = definition != null
                ? definition.Parameters.Select(p => (p.Name, p.IsParams)).ToList()
                : DeclaredParameters(declaration).Select(p => (Name: p.Identifier.ValueText, IsParams: p.Modifiers.Any(SyntaxKind.ParamsKeyword))).ToList();
            var values = new TracedValue[parameters.Count];
            Array.Fill(values, TracedValue.Unknown);
            var offset = receiverIsThis ? 1 : 0;
            if (offset == 1 && values.Length > 0)
                values[0] = receiver;
            if (declaration == null || !CallTargets.HasBody(declaration))
                Escape([receiver, .. arguments.Select(a => a.Value)], invocation);

            for (var i = 0; i < arguments.Count; i++)
            {
                var (argument, value) = arguments[i];
                var position = argument.NameColon is { } named
                    ? parameters.FindIndex(p => p.Name == named.Name.Identifier.ValueText)
                    : i + offset;
                if (position >= 0 && position < values.Length && !parameters[position].IsParams)
                    values[position] = value;
                else
                    Escape([value], invocation);
            }

            return position => position >= 0 && position < values.Length ? values[position] : TracedValue.Unknown;
        };
    }

    /// <summary>The parameters a method or local function declaration is written with.</summary>
    private static SeparatedSyntaxList<ParameterSyntax> DeclaredParameters(SyntaxNode? declaration) => declaration switch
    {
        MethodDeclarationSyntax method => method.ParameterList.Parameters,
        LocalFunctionStatementSyntax function => function.ParameterList.Parameters,
        _ => default,
    };

    /// <summary>
    /// The value an argument passes to a method of the project. A lambda is a delegate the walk does not read there: what it
    /// captures goes where the walk does not follow it (US-5 «уход»).
    /// </summary>
    private TracedValue ArgumentValue(ExpressionSyntax argument)
    {
        if (ObjectView.Strip(argument) is AnonymousFunctionExpressionSyntax lambda)
        {
            EscapeDelegate(lambda, lambda);
            return TracedValue.Unknown;
        }
        return Held(argument, Eval(argument));
    }

    /// <summary>
    /// A delegate of a registration that is not a lambda (ПР-4): a delegate variable with one straight value
    /// is read by that value; a method group by the rule of a call, its parameters receiving what
    /// <paramref name="arguments"/> gives; any other form is not read, and the registration is not applied.
    /// </summary>
    private void ReadOtherDelegate(
        InvocationExpressionSyntax registration, string name, ExpressionSyntax value, DelegateArguments arguments,
        TracedValue receiver, OptionsRef? options, IReadOnlyList<int> arity, TracedValue? heldReceiver = null)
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
                    // A group the variable holds runs on the receiver it was created on, not on what its receiver
                    // expression gives now (ПР-7): the receiver the declaration took, which went where the walk does not
                    // follow it there (US-5 «уход»), or, written otherwise, a receiver that is not known from there.
                    var key = KeyOf(bound, variable.Identifier.Text);
                    var held = ObjectView.Strip(single) is MemberAccessExpressionSyntax
                        ? OwnerOf(key)?.GroupReceivers.GetValueOrDefault(key) ?? new FailedValue(single, ValueFailureKind.Escaped)
                        : null;
                    ReadDelegate(registration, name, single, arguments, receiver, options, arity, held);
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
            var groupReceiver = value is MemberAccessExpressionSyntax member ? heldReceiver ?? Eval(member.Expression) : TracedValue.Unknown;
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
                    // The host runs the method when it creates the options, as it runs a lambda (ПР-7): a variable it
                    // captures is read in its last value, and its writes into what it captures are not modeled (US-5
                    // «уход»). Its body is the frame the call makes.
                    _hostDelegates.Add(new HostDelegate(candidate, _frames.Count, _objectSerial));
                    try
                    {
                        EnterDeclaration(value, link, candidate, position => position < offset
                            ? groupReceiver
                            : arguments(position - offset, count, position < types.Count ? types[position] : null));
                    }
                    finally
                    {
                        _hostDelegates.RemoveAt(_hostDelegates.Count - 1);
                    }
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
    private IReadOnlyList<ITypeSymbol?> ParameterTypes(SyntaxNode declaration) =>
        DeclaredParameters(declaration).Select(p => (Model(p.SyntaxTree)?.GetDeclaredSymbol(p) as IParameterSymbol)?.Type).ToList();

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
        // A value given to a variable whose values escape goes where the walk does not follow it (US-5 «уход»).
        if (frame.Escaping.TryGetValue(key, out var escaping))
            Escape([value], escaping.Place);
        // A delegate of a registration that writes a variable it captures runs after the configuration, and its writes
        // are not modeled: the variable is not known from that write on, whatever is written to it later, and what the
        // delegate gave it goes where the walk does not follow it (US-5 «уход», ПР-7).
        if (!frame.WrittenByDelegates.ContainsKey(key) && place != null && CapturedByTheDelegate(frame, key))
        {
            frame.WrittenByDelegates[key] = new FailedValue(place, ValueFailureKind.NotStraight);
            MarkedFrom(frame);
        }
        if (frame.WrittenByDelegates.TryGetValue(key, out var written))
        {
            Escape([value], written.Place);
            value = written;
        }
        frame.Env[key] = value;
        if (place != null)
            frame.LastWrite[key] = place;
        if (_configurationEnded || InForeign || !frame.Cells.TryGetValue(key, out var cells))
            return;
        foreach (var cell in cells)
            cell.Value = value;
    }

    /// <summary>
    /// Whether a write of the variable <paramref name="key"/> of <paramref name="frame"/> is one the innermost delegate of a
    /// registration being read makes to a variable it captures: declared outside it, in its frame or one around it.
    /// </summary>
    private bool CapturedByTheDelegate(Frame frame, object key)
    {
        if (_hostDelegates.Count == 0 || key is not ISymbol symbol)
            return false;
        var (lambda, delegateFrame) = (_hostDelegates[^1].Lambda, _hostDelegates[^1].Frame);
        if (frame.Index != delegateFrame)
            return frame.Index < delegateFrame;
        return !symbol.DeclaringSyntaxReferences.Any(r => r.SyntaxTree == lambda.SyntaxTree && lambda.Span.Contains(r.Span));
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

    /// <summary>
    /// The value of a local after code that may not have run changed it from <paramref name="before"/> to <paramref name="after"/>.
    /// An object it may hold on either path is reachable through it, which the walk does not follow (US-5 «уход»).
    /// </summary>
    private TracedValue ConditionalValue(object key, TracedValue? before, TracedValue after)
    {
        if (!ValueStore.IsStored(before) && !ValueStore.IsStored(after))
            return TracedValue.Unknown;
        var failure = new FailedValue(_frame.LastWrite.GetValueOrDefault(key) ?? _frame.Body, ValueFailureKind.ConditionalWrite);
        // A local declared in that code is out of scope after it: no way through it remains.
        if (before != null)
            Escape([before, after], failure.Place);
        return failure;
    }

    /// <summary>
    /// The value of a variable or parameter read in a delegate of a registration from the code around it: the
    /// variable itself, which the delegate reads in its last value (ПР-7); any other value as it is.
    /// </summary>
    private TracedValue CapturedByDelegate(Frame frame, object key, ISymbol? symbol, TracedValue value)
    {
        // A variable of the store is captured whatever it holds now — nothing known, null, an omitted optional argument:
        // the delegate reads, and writes through, the value it holds when it runs.
        if (_hostDelegates.Count == 0 || value is CapturedValue || symbol is not (ILocalSymbol or IParameterSymbol)
            || !ValueStore.IsStored(value) && !ValueStore.IsTrackedType(TypeOf(symbol)))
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
        if (cells.FirstOrDefault() is not { } cell)
        {
            cells.Add(cell = new VariableCell(value) { Key = key });
            _cellFrames[cell] = frame;
        }
        return new CapturedValue(cell);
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
                var resolved = ValueStore.Deref(owner);
                if (owner is CapturedValue or DeferredMemberValue && IsWayOfMembers(resolved))
                    return new DeferredMemberValue(owner, member.Name.Identifier.Text);
                if (resolved is ReferenceValue { Object: var tracked })
                    return tracked.State.Member(member.Name.Identifier.Text)?.Value ?? (TracedValue?)tracked.State.Failure ?? TracedValue.Unknown;
                return TracedValue.Unknown;
            }
            default:
                return TracedValue.Unknown;
        }
    }

    /// <summary>
    /// Whether a way through a captured variable that resolves to <paramref name="resolved"/> now may lead to an object
    /// when a delegate runs: an object, a value not computed, nothing known yet — not the value of an expression.
    /// </summary>
    private static bool IsWayOfMembers(TracedValue resolved) => resolved is ReferenceValue or FailedValue or UnknownValue;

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
            ReferenceValue or FailedValue or CapturedValue or DeferredMemberValue => true,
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
                ReferenceValue or FailedValue or CapturedValue or DeferredMemberValue => true,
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
        var tracked = new TrackedObject(creation) { Serial = _objectSerial++ };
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
    private void Write(TrackedObject tracked, ObjectState state)
    {
        // A registration proved to configure other options does not run on the host's (ПР-5): its writes are not made. An
        // object gone where the walk does not follow it stays unknown (US-5 «уход»).
        if (_configurationEnded || InForeign || tracked.Gone != null)
            return;
        tracked.State = state;
    }

    /// <summary>
    /// A write a delegate of a registration being read, or a method it calls, makes to <paramref name="tracked"/>, found
    /// through <paramref name="path"/>, when the object was created before the delegate — one it reaches through what it
    /// captures. The delegate runs after the configuration, and its writes are not modeled (US-5 «уход», ПР-7): the object,
    /// what the start of the path reaches and every later value of the captured variable it starts at go where the walk
    /// does not follow them at <paramref name="place"/>, with <paramref name="written"/>. Returns whether it was such a write.
    /// </summary>
    private bool WrittenByTheDelegate(TracedValue path, TrackedObject tracked, IReadOnlyCollection<TracedValue> written, SyntaxNode place)
    {
        if (_hostDelegates.Count == 0 || tracked.Serial >= _hostDelegates[^1].Objects)
            return false;
        Escape([new ReferenceValue(tracked), StartOf(path), .. written], place);
        return true;
    }

    /// <summary>A write of a member of an object the walk follows: <c>info.Version = …</c>, <c>info.License.Name = …</c>, through any alias.</summary>
    private void WriteMember(AssignmentExpressionSyntax assignment, TracedValue value)
    {
        var target = (MemberAccessExpressionSyntax)assignment.Left;
        var path = ValueOfPath(target.Expression);
        var name = target.Name.Identifier.Text;
        // The info of the document of a transformer is an action of the info (RecordFieldWrite), which reads the object it
        // is given as the configuration leaves it.
        if (ValueStore.Deref(path) is TransformedDocumentValue && name == "Info")
            return;
        if (ValueStore.Deref(path) is not ReferenceValue { Object: var tracked } || tracked.Gone != null)
        {
            UnplacedWrite(path, [value], assignment);
            return;
        }
        var held = assignment.IsKind(SyntaxKind.SimpleAssignmentExpression) || assignment.IsKind(SyntaxKind.CoalesceAssignmentExpression)
            ? Held(assignment.Right, value)
            : new FailedValue(assignment, ValueFailureKind.NotStraight);
        if (!WrittenByTheDelegate(path, tracked, [value], assignment))
            Write(tracked, tracked.State.With(name, held, assignment, assignment.Right));
    }

    /// <summary>
    /// A write of an entry of a dictionary the walk follows (<c>flow.Scopes["read"] = …</c>). A dictionary the
    /// member does not hold yet is not known: the member is unknown from the write.
    /// </summary>
    private void WriteEntry(SyntaxNode place, ExpressionSyntax dictionary, ExpressionSyntax key, ExpressionSyntax written, TracedValue value)
    {
        var path = ValueOfPath(dictionary);
        if (ValueStore.Deref(path) is ReferenceValue { Object: var tracked } && tracked.Gone == null)
        {
            var keyValue = Held(key, ValueOfPath(key));
            if (!WrittenByTheDelegate(path, tracked, [value, keyValue], place))
                Write(tracked, tracked.State.WithEntry(new ObjectEntry(keyValue, Held(written, value), place, key, written, KeyText(keyValue))));
            return;
        }

        if (dictionary is MemberAccessExpressionSyntax member
            && ValueOfPath(member.Expression) is var ownerPath
            && ValueStore.Deref(ownerPath) is ReferenceValue { Object: var owner }
            && owner.Gone == null && owner.State.Member(member.Name.Identifier.Text) == null)
        {
            if (!WrittenByTheDelegate(ownerPath, owner, [], place))
                Write(owner, owner.State.With(member.Name.Identifier.Text, new FailedValue(place, ValueFailureKind.NotStraight), place, written));
        }
        // An entry of a dictionary the walk does not follow there.
        UnplacedWrite(path, [value, ValueOfPath(key)], place);
    }

    private void WriteEntry(AssignmentExpressionSyntax assignment, ElementAccessExpressionSyntax element, TracedValue value)
    {
        if (element.ArgumentList.Arguments is [var key])
            WriteEntry(assignment, element.Expression, key.Expression, assignment.Right, value);
    }

    /// <summary>
    /// <c>Add(key, value)</c> on a dictionary the walk follows: an entry added. Returns whether the call was one; any other
    /// call on the dictionary is code the tool does not read.
    /// </summary>
    private bool ChangeTracked(InvocationExpressionSyntax invocation, string? name)
    {
        if (invocation.Expression is not MemberAccessExpressionSyntax access || name != "Add"
            || invocation.ArgumentList.Arguments is not [var key, var value])
            return false;
        WriteEntry(invocation, access.Expression, key.Expression, value.Expression, ValueOfPath(value.Expression));
        return true;
    }

    /// <summary>
    /// A write the walk cannot place: of a member or an entry of an object it does not follow there, or of one gone where it
    /// does not follow it. What it writes is held where the walk does not follow it (Н6, US-5 «уход»). A captured variable,
    /// or a way of members read through one, that the walk does not resolve to an object leads, when the delegate runs, to
    /// an object of what its start reaches then: each of them goes there too, and so does every later value of the
    /// variable.
    /// </summary>
    private void UnplacedWrite(TracedValue path, IReadOnlyCollection<TracedValue> written, SyntaxNode place)
    {
        Hide(written, place);
        // A write through a captured variable that holds no object now writes the one it holds when the delegate runs.
        if (path is CapturedValue or DeferredMemberValue)
            Escape([StartOf(path)], place);
    }

    /// <summary>
    /// The objects the walk follows that <paramref name="invocation"/> hands to code the tool does not read, with every object
    /// they hold, and the delegates it hands there with what they capture (US-5 «уход»).
    /// </summary>
    private void EscapeArguments(InvocationExpressionSyntax invocation)
    {
        foreach (var argument in invocation.ArgumentList.Arguments)
        {
            EscapeDelegate(argument.Expression, invocation);
            Escape([ValueOfPath(argument.Expression)], invocation);
        }
    }

    /// <summary>
    /// <paramref name="values"/> are held where the walk does not follow them (Н6): every value of the configuration among
    /// them, or in an object they reach, is one a body the walk does not read may read; and every object they reach goes
    /// where the walk does not follow it (US-5 «уход»).
    /// </summary>
    private void Hide(IReadOnlyCollection<TracedValue> values, SyntaxNode place)
    {
        if (values.Count == 0)
            return;
        var reached = ValueStore.Reached(values).ToList();
        foreach (var value in values.Concat(reached.SelectMany(o => ValuesOf(o.State))).Select(ValueStore.Deref))
        {
            if ((IsConfigurationValue(value) || value is TransformedDocumentValue) && !_hidden.Contains(value))
                _hidden.Add(value);
        }
        Escape(values, place);
    }

    /// <summary>
    /// Every object <paramref name="values"/> reach — through their members and entries, a captured variable, a member read
    /// through one — goes where the walk does not follow it at <paramref name="place"/> (US-5 «уход»): from there to the
    /// end of the extraction nothing of it is known. A captured variable on the way escapes every later value it gets: what
    /// it holds when a delegate runs is what went there. Nothing goes anywhere from code that runs only for other options or
    /// after the configuration (ПР-5, ПР-7).
    /// </summary>
    private void Escape(IEnumerable<TracedValue> values, SyntaxNode place)
    {
        if (_configurationEnded || InForeign)
            return;
        FailedValue? failure = null;
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<TracedValue>(values);
        while (pending.TryPop(out var value))
        {
            if (!seen.Add(value))
                continue;
            switch (value)
            {
                case CapturedValue { Cell: var cell }:
                    if (cell.Key != null && _cellFrames.TryGetValue(cell, out var home))
                        MarkEscaping(home, cell.Key, failure ??= new FailedValue(place, ValueFailureKind.Escaped));
                    pending.Push(cell.Value);
                    break;
                case DeferredMemberValue:
                {
                    // In a delegate, the member may hold another object when it runs: what the start of the way reaches
                    // goes too, unless the member holds a value of an expression, which holds no object.
                    var resolved = ValueStore.Deref(value);
                    pending.Push(resolved);
                    if (_hostDelegates.Count > 0 && resolved is not ExpressionValue)
                        pending.Push(StartOf(value));
                    break;
                }
                case ReferenceValue { Object: var tracked } when seen.Add(tracked):
                    foreach (var held in ValuesOf(tracked.State))
                        pending.Push(held);
                    tracked.Escape(failure ??= new FailedValue(place, ValueFailureKind.Escaped));
                    break;
            }
        }
    }

    /// <summary>
    /// The delegate <paramref name="expression"/> is, when the walk does not read it there — a lambda, a local function, a
    /// delegate variable with one value: every variable it captures escapes, with every value it gets later (US-5 «уход»).
    /// </summary>
    private void EscapeDelegate(ExpressionSyntax expression, SyntaxNode place)
    {
        IReadOnlyList<ISymbol> symbols = DelegateOf(expression) is { } lambda ? CapturedBy(lambda)
            : LocalFunctionOf(expression) is { } function ? CapturesOf(function).Symbols
            : [];
        foreach (var symbol in symbols)
        {
            MarkEscaping(symbol, new FailedValue(place, ValueFailureKind.Escaped));
            Escape([CapturedLocal(symbol)], place);
        }
    }

    /// <summary>
    /// Every later value of the variable <paramref name="symbol"/>, in the frame that holds it on the path now, goes where
    /// the walk does not follow it at <paramref name="failure"/> (US-5 «уход»).
    /// </summary>
    private void MarkEscaping(ISymbol symbol, FailedValue failure)
    {
        if (OwnerOf(symbol) is { } owner)
            MarkEscaping(owner, symbol, failure);
    }

    /// <summary>
    /// Every later value of the variable <paramref name="key"/> of <paramref name="frame"/> goes where the walk does not
    /// follow it, from the first such event on (US-5 «уход»). Like an escape, it is not made from code that runs only for
    /// other options or after the configuration (ПР-5, ПР-7).
    /// </summary>
    private void MarkEscaping(Frame frame, object key, FailedValue failure)
    {
        if (_configurationEnded || InForeign)
            return;
        frame.Escaping.TryAdd(key, failure);
        MarkedFrom(frame);
    }

    /// <summary>
    /// A variable of <paramref name="frame"/> is marked from the body being walked: no body inside that frame on the path
    /// is kept as a summary, since a replay of it would not mark the variable of another call (US-5 «уход»).
    /// </summary>
    private void MarkedFrom(Frame frame)
    {
        foreach (var inner in _frames.Where(f => f.Serial > frame.Serial))
            inner.MarksAFrameAround = true;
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
    /// The variables <paramref name="lambda"/> reads or writes from the code around it, directly or through a local function
    /// it calls.
    /// </summary>
    private List<ISymbol> CapturedBy(AnonymousFunctionExpressionSyntax lambda)
    {
        var model = Model(lambda.SyntaxTree);
        var symbols = new List<ISymbol>();
        foreach (var name in lambda.Body.DescendantNodesAndSelf().OfType<SimpleNameSyntax>())
        {
            if (model?.GetSymbolInfo(name).Symbol is not { } symbol)
                continue;
            IReadOnlyList<ISymbol> captured = LocalFunctionBody(symbol) is { } body
                ? CapturesOf(body).Symbols
                : name is IdentifierNameSyntax && symbol is ILocalSymbol or IParameterSymbol
                  && !symbol.DeclaringSyntaxReferences.Any(r => r.SyntaxTree == lambda.SyntaxTree && lambda.Span.Contains(r.Span))
                    ? [symbol]
                    : [];
            symbols.AddRange(captured.Where(c => !symbols.Contains(c, SymbolEqualityComparer.Default)));
        }
        return symbols;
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

    /// <summary>The state of every object the walk follows, before code that may not run.</summary>
    private List<(TrackedObject Object, ObjectState State)> Snapshot() => _objects.Select(o => (o, o.State)).ToList();

    /// <summary>
    /// Every object <paramref name="before"/> holds that code which may not have run changed: its writes are conditional
    /// (ПР-3, ПР-7). A member or an entry it changed holds a value the walk does not know: an object it holds on either
    /// path is reachable through it, and goes where the walk does not follow it at that write (US-5 «уход»).
    /// </summary>
    private void Conditionalize(List<(TrackedObject Object, ObjectState State)> before)
    {
        foreach (var (tracked, state) in before)
        {
            if (ReferenceEquals(tracked.State, state))
                continue;
            // An object gone where the walk does not follow it stays so on every path (US-5 «уход»): on the path that skips
            // the code it holds what it held before, which goes with it.
            if (tracked.Gone != null)
            {
                Escape(ValuesOf(state), tracked.Gone.Place);
                continue;
            }
            var after = tracked.State;
            foreach (var member in after.Members)
            {
                if (state.Member(member.Name) is not { } previous || !Equals(previous.Value, member.Value))
                    Escape([state.Member(member.Name)?.Value ?? TracedValue.Unknown, member.Value], member.Place);
            }
            foreach (var entry in after.Entries.Where(e => !state.Entries.Contains(e)))
            {
                var replaced = state.Entries.Where(e => entry.KeyText == null || e.KeyText == null || e.KeyText == entry.KeyText);
                Escape([entry.Key, entry.Value, .. replaced.SelectMany(e => new[] { e.Key, e.Value })], entry.Place);
            }
            if (tracked.Gone == null)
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
    /// The cells of captured variables values read through, at any depth: through the cells, the owners of members read
    /// through them, and the members and entries of the objects they reach. <see cref="Complete"/> is <see langword="false"/> when the values hold more than
    /// the gathering visits: whoever needs all of them then takes the way that keeps nothing (Н1).
    /// </summary>
    private sealed class Holdings
    {
        public HashSet<VariableCell> Cells { get; } = new(ReferenceEqualityComparer.Instance);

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
                case ReferenceValue { Object: var tracked } when expanded.Add(tracked):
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
            return method.Parameters.FirstOrDefault(p => p.Name == named.Name.Identifier.ValueText);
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

        /// <summary>The latest write of each local: where its value came from.</summary>
        public Dictionary<object, SyntaxNode> LastWrite { get; } = new(KeyComparer.Instance);

        /// <summary>The locals a delegate of a registration captures: their value follows every write (ПР-7).</summary>
        public Dictionary<object, List<VariableCell>> Cells { get; } = new(KeyComparer.Instance);

        /// <summary>Whether a call past the bound stands in it, or in a body it called (П2): it is not kept as a summary.</summary>
        public bool NotFollowedInside { get; set; }

        /// <summary>
        /// Whether it, or a body it called, marked a variable of a frame around it as escaping or written by a delegate
        /// (US-5 «уход»): it is not kept as a summary.
        /// </summary>
        public bool MarksAFrameAround { get; set; }

        /// <summary>
        /// Whether a body that reaches an object of several statements was walked anew in it, or in a body it called: it is
        /// not kept as a summary, whose replay would skip that walk and its count (ИНВ-5).
        /// </summary>
        public bool WalkedAnewInside { get; set; }

        /// <summary>
        /// The variables of this frame whose every later value goes where the walk does not follow it (US-5 «уход»):
        /// captured by a delegate the walk does not read, or the root of a way a delegate of a registration wrote or handed
        /// away through — each with the first such event, where every later value goes. Another call of the same body has a
        /// frame, and variables, of its own.
        /// </summary>
        public Dictionary<object, FailedValue> Escaping { get; } = new(KeyComparer.Instance);

        /// <summary>
        /// The variables of this frame a delegate of a registration wrote from the code around it (US-5 «уход»): the
        /// delegate runs after the configuration, and its writes are not modeled — every value of the variable from that
        /// write on is not known.
        /// </summary>
        public Dictionary<object, FailedValue> WrittenByDelegates { get; } = new(KeyComparer.Instance);

        /// <summary>
        /// The receiver each delegate variable of this frame whose one value is a method group on a receiver took where the
        /// group was created: the delegate runs on it (ПР-7).
        /// </summary>
        public Dictionary<object, TracedValue> GroupReceivers { get; } = new(KeyComparer.Instance);
    }

    /// <summary>
    /// A summary of a body that reaches no object of several statements: its trace, the bodies it entered, and whether it
    /// ends the configuration.
    /// </summary>
    private sealed record Summary(TracedBody Body, ImmutableHashSet<SyntaxNode> Entered, bool EndsConfiguration)
    {
        /// <summary>The bodies above it on the path whose calls the walk did not follow.</summary>
        public ImmutableHashSet<SyntaxNode> Cut { get; init; } = [];

        /// <summary>The frames around it whose cells of captured variables it depends on (Л2).</summary>
        public ImmutableArray<Frame> Frames { get; init; } = [];
    }

    /// <summary>
    /// The key of a summary: the body, the values of its parameters, the values of the locals it captures
    /// from the body that declares it (a local function), whether the configuration has ended, and the runs of the
    /// registrations of documents its options come from (И3). None of those values reaches an object of several
    /// statements: a body that reaches one is walked anew at every call (US-5).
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
    private TracedValue CapturedLocal(ISymbol symbol) =>
        OwnerOf(symbol)?.Env[symbol] ?? TracedValue.Unknown;

    /// <summary>
    /// The frame that holds the variable <paramref name="key"/> on the path, nearest first: the body that declares it, which
    /// every read and write of it goes through — from that body, a delegate in it, or a local function it calls.
    /// </summary>
    private Frame? OwnerOf(object key)
    {
        for (var i = _frames.Count - 1; i >= 0; i--)
        {
            if (_frames[i].Env.ContainsKey(key))
                return _frames[i];
        }
        return null;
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
