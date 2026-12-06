using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DotNetOpenApiExtract.Core.SourceAnalysis.Configuration;

/// <summary>What a link of the path of an action is: the kind of the node the warning of ПР-9 names.</summary>
internal enum LinkKind
{
    /// <summary>The statement of an <c>if</c>.</summary>
    IfBranch,

    /// <summary>The <c>else</c> of an <c>if</c>.</summary>
    ElseBranch,

    /// <summary>A section of a <c>switch</c> statement.</summary>
    CaseLabel,

    /// <summary>An arm of a <c>switch</c> expression.</summary>
    SwitchArm,

    /// <summary>An arm of the conditional operator <c>?:</c>.</summary>
    ConditionalArm,

    /// <summary>The body of a loop.</summary>
    LoopBody,

    /// <summary>A <c>catch</c> block.</summary>
    Catch,

    /// <summary>The right operand of <c>&amp;&amp;</c> or <c>||</c>.</summary>
    LogicalRight,

    /// <summary>The right operand of <c>??</c> or <c>??=</c>.</summary>
    CoalesceRight,

    /// <summary>The part of a conditional access <c>?.</c> after the operator.</summary>
    ConditionalAccess,

    /// <summary>The code after a conditional <c>return</c>, <c>throw</c>, <c>break</c>, <c>continue</c> or <c>goto</c>.</summary>
    AfterExit,

    /// <summary>An argument of a registration chosen by <c>?:</c>, a <c>switch</c> expression, <c>??</c> or <c>?.</c>.</summary>
    ArgumentChoice,

    /// <summary>A call: of a method of the project, of a delegate, of <c>UseStartup</c>.</summary>
    Call,

    /// <summary>A registration: of options, of a delegate, of an options class.</summary>
    Registration,

    /// <summary>A read of options during the configuration.</summary>
    Read,

    /// <summary>A removal or a replacement of the registrations of an options type.</summary>
    Removal,
}

/// <summary>Why a link is not proved (ПР-1…ПР-9).</summary>
internal enum LinkReason
{
    /// <summary>The link runs only under a condition (ПР-3).</summary>
    Conditional,

    /// <summary>The link cannot be proved without binding, and an input of binding is missing (ПР-8).</summary>
    Binding,

    /// <summary>The body the call leads to is not in the compilation (ПР-2).</summary>
    NotCompiled,

    /// <summary>A virtual or interface call on a receiver of unknown exact type (ПР-4).</summary>
    UnknownReceiver,

    /// <summary>Not exactly one declaration of the project fits a call that does not bind — several or none (ПР-8, ПР-4).</summary>
    AmbiguousDeclarations,

    /// <summary>The delegate of a registration is not one the tool reads (ПР-4).</summary>
    UnreadableDelegate,

    /// <summary>The startup type has <c>Configure{Environment}Services</c>: the host chooses by the environment (ПР-4).</summary>
    StartupEnvironmentMethods,

    /// <summary><c>UseStartup(assemblyName)</c>: the type is found at run time (ПР-4).</summary>
    StartupByName,

    /// <summary>The registration is on a collection that is not the host's (ПР-5).</summary>
    ForeignCollection,

    /// <summary>The registration is on another name of the options (ПР-5).</summary>
    ForeignName,

    /// <summary>Whether the registration reaches the options of the document is not known (ПР-5).</summary>
    UnknownApplicability,

    /// <summary>The registrations of the options type are removed or replaced after it (ПР-5).</summary>
    Removed,

    /// <summary>A <c>TryAdd…</c> registration: applied only when nothing is registered yet (ПР-5).</summary>
    TryAdd,

    /// <summary>The options are bound to a configuration section: the value is not static.</summary>
    SectionBinding,

    /// <summary>A form of a transformer the tool does not read.</summary>
    UnreadableTransformer,

    /// <summary>The options are read during the configuration: the moment they are observed is unknown (ПР-7).</summary>
    EarlyRead,

    /// <summary>The body of an options class of the project that runs is not decided without binding (US-4).</summary>
    UnknownBody,

    /// <summary>
    /// The method is called in more distinct states than the walk follows for one body (ИНВ-5): this call is not
    /// read, and what it could set is unknown.
    /// </summary>
    Repetition,
}

/// <summary>A link of the path of an action, with the reason it is not proved, if it is not.</summary>
/// <param name="Kind">What the link is.</param>
/// <param name="Node">Its node: the place of a warning it decides.</param>
/// <param name="Failure">Why it is not proved; <see langword="null"/> for a proved link.</param>
/// <param name="Foreign">
/// The link is proved to lead elsewhere (ПР-5): the action is not the document's and does not affect the
/// winner. Only with a <see cref="Failure"/>.
/// </param>
/// <param name="Input">For <see cref="LinkReason.Binding"/>: the input the error at the link names, if any.</param>
/// <param name="Subjects">Names the warning gives instead of the names of the affected calls, if any.</param>
internal sealed record ConfigurationLink(
    LinkKind Kind,
    SyntaxNode Node,
    LinkReason? Failure = null,
    bool Foreign = false,
    string? Input = null,
    IReadOnlyList<string>? Subjects = null)
{
    /// <summary>Whether the link is proved.</summary>
    public bool IsProved => Failure == null;
}

/// <summary>How an action ended: applied, proved to belong elsewhere, or not applied.</summary>
internal enum VerdictKind
{
    /// <summary>Every link is proved: the action runs at every start in every environment.</summary>
    Applied,

    /// <summary>A link proves the action belongs elsewhere (ПР-5): it does not take part in the winner.</summary>
    Foreign,

    /// <summary>A link is not proved: the action may run, and its value is unknown (ПР-6).</summary>
    NotApplied,
}

/// <summary>The verdict of an action: its kind and the decisive link (ПР-9).</summary>
internal sealed record ConfigurationVerdict(VerdictKind Kind, ConfigurationLink? Link)
{
    /// <summary>The applied verdict.</summary>
    public static ConfigurationVerdict Applied { get; } = new(VerdictKind.Applied, null);

    /// <summary>The reason of the decisive link; <see langword="null"/> when applied.</summary>
    public LinkReason? Reason => Link?.Failure;
}

/// <summary>What a configuration action is.</summary>
internal enum ActionKind
{
    /// <summary>A configuration call of the list (<c>SwaggerDoc</c>, <c>AddSecurityDefinition</c>, …) or the declaration of a document by <c>AddOpenApi</c>.</summary>
    Call,

    /// <summary>A write of a field the document reads: a JSON setting, a converter, an <c>ApiExplorerOptions</c> setting.</summary>
    FieldWrite,

    /// <summary>A transformer of <c>AddOpenApi</c>: the built-in assignment of <c>document.Info</c>, or a form that is not read.</summary>
    Transformer,

    /// <summary>A registration whose effect is not one of the calls above: an unread delegate, a section binding, a <c>UseStartup</c> that is not walked.</summary>
    Registration,

    /// <summary>A filter or a transformer registration, for the consumers; it gives no warning of its own.</summary>
    Filter,
}

/// <summary>A reference to the options an action configures: which type, which registration, which phase.</summary>
/// <param name="Kind">The options type.</param>
/// <param name="Registration">The registration the options come from.</param>
/// <param name="Phase">The phase of the registration.</param>
/// <param name="Name">The name the registration keys: the document of <c>AddOpenApi</c>, the options name; <see langword="null"/> for the default.</param>
/// <param name="AllNames">The registration applies to every name (<c>…All</c>).</param>
internal sealed record OptionsRef(OptionsKind Kind, SyntaxNode Registration, OptionsPhase Phase, string? Name = null, bool AllNames = false)
{
    /// <summary>
    /// The views of the arguments of the run of the registration this reference comes from, as the walk computed them
    /// there: what an action under it — a transformer of <c>AddOpenApi</c> — reads the name of its document from. Not
    /// part of the identity of the options.
    /// </summary>
    public IReadOnlyList<ObjectView>? RegistrationView { get; init; }

    /// <inheritdoc/>
    public bool Equals(OptionsRef? other) =>
        other != null && Kind == other.Kind && Registration == other.Registration && Phase == other.Phase
        && Name == other.Name && AllNames == other.AllNames;

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Kind, Registration, Phase, Name, AllNames);
}

/// <summary>
/// A configuration action as its body sees it: the node, what it is and sets, and the links from the
/// start of the body that holds it. The links before the body are the links of the calls that lead to it.
/// </summary>
/// <param name="Node">The configuration node: the call, the assignment, the registration.</param>
/// <param name="Name">The name the warning gives for it: the call, or the registration a field write belongs to.</param>
/// <param name="Kind">What the action is.</param>
/// <param name="Areas">The areas it sets; empty for an action without an area (<c>UseStartup(assemblyName)</c>).</param>
/// <param name="Field">The field of an <c>ApiExplorerOptions</c> write, the unit of its warnings.</param>
/// <param name="Options">The options it configures, if any.</param>
/// <param name="View">The objects its arguments create, as written at the call.</param>
/// <param name="Links">The links from the start of its body to it, in path order.</param>
internal sealed record ConfigurationAction(
    SyntaxNode Node,
    string Name,
    ActionKind Kind,
    IReadOnlyList<ConfigurationArea> Areas,
    string? Field,
    OptionsRef? Options,
    IReadOnlyList<ObjectView> View,
    ImmutableList<ConfigurationLink> Links)
{
    /// <summary>The phase of the registration the action belongs to.</summary>
    public OptionsPhase Phase => Options?.Phase ?? OptionsPhase.Configure;

    /// <summary>
    /// Whether the action is a registration whose writes are not seen that may add an authentication scheme of any name
    /// (<c>AddJwtBearer</c>): a call the walk does not read that receives the collection of the host.
    /// </summary>
    public bool MayRegisterAuthentication => Kind == ActionKind.Registration && Options == null && Areas.Contains(ConfigurationArea.Security);
}

/// <summary>An event of the configuration that affects the actions of an options type wherever they are.</summary>
/// <param name="Kind">A removal (<see cref="LinkKind.Removal"/>) or a read during the configuration (<see cref="LinkKind.Read"/>).</param>
/// <param name="Options">The options type it affects; <see langword="null"/> for a service provider built during the configuration (<c>BuildServiceProvider()</c>), which affects the types that still have actions after it.</param>
/// <param name="Link">The link the affected actions get.</param>
internal sealed record ConfigurationEvent(LinkKind Kind, OptionsKind? Options, ConfigurationLink Link);

/// <summary>An entry of a traced body, in execution order.</summary>
internal abstract record TraceEntry;

/// <summary>An action of the body.</summary>
internal sealed record ActionEntry(ConfigurationAction Action) : TraceEntry;

/// <summary>
/// A call whose body was read in its place: the links at the call (the conditions of the caller and the
/// call link itself) and the traced body of the callee.
/// </summary>
internal sealed record CallEntry(SyntaxNode Call, ImmutableList<ConfigurationLink> Links, TracedBody Body) : TraceEntry;

/// <summary>An event of the body: a removal or an early read of options.</summary>
/// <param name="Event">The event.</param>
/// <param name="Links">The links from the start of the body to the event: an event under a condition may not happen.</param>
internal sealed record EventEntry(ConfigurationEvent Event, ImmutableList<ConfigurationLink> Links) : TraceEntry;

/// <summary>
/// A body read once for a key (its node, the abstract binding of its parameters, the state it reads) and
/// replayed at each call with that key: the entries are relative to the body, the paths and identities of
/// the actions are bound to the place of each call when the trace is expanded.
/// </summary>
internal sealed class TracedBody
{
    internal TracedBody(SyntaxNode node, IReadOnlyList<TraceEntry> entries)
    {
        Node = node;
        Entries = entries;
        OptionsKinds = entries.SelectMany(KindsOf).ToHashSet();
        HasEvents = entries.Any(e => e is EventEntry || e is CallEntry { Body.HasEvents: true });
    }

    /// <summary>The body node: a method body, an expression body, a compilation unit of top-level statements.</summary>
    public SyntaxNode Node { get; }

    /// <summary>The entries in execution order.</summary>
    public IReadOnlyList<TraceEntry> Entries { get; }

    /// <summary>The options types its actions configure, transitively.</summary>
    public IReadOnlySet<OptionsKind> OptionsKinds { get; }

    /// <summary>Whether a removal or an early read happens in it, transitively.</summary>
    public bool HasEvents { get; }


    private static IEnumerable<OptionsKind> KindsOf(TraceEntry entry) => entry switch
    {
        ActionEntry { Action.Options: { } options } => [options.Kind],
        CallEntry call => call.Body.OptionsKinds,
        _ => [],
    };
}

/// <summary>An action on its full path from the entry point.</summary>
/// <param name="Action">The action.</param>
/// <param name="CallPath">The calls from the entry point to its body, in path order: with the node, its identity.</param>
/// <param name="Links">Every link of its path from the entry point, in path order.</param>
/// <param name="Verdict">Its verdict.</param>
/// <param name="Registration">
/// The occurrence of the registration its options come from: the registration node and the calls from
/// the entry point to the body that made it. Two calls of a helper that registers give two occurrences,
/// and an action a nested helper adds keeps the occurrence of the registration it writes into.
/// </param>
internal sealed record TracedAction(
    ConfigurationAction Action,
    IReadOnlyList<SyntaxNode> CallPath,
    IReadOnlyList<ConfigurationLink> Links,
    ConfigurationVerdict Verdict,
    RegistrationOccurrence? Registration);

/// <summary>An occurrence of a registration: its node and the call path from the entry point to the body that made it.</summary>
internal sealed record RegistrationOccurrence(SyntaxNode Registration, IReadOnlyList<SyntaxNode> CallPath)
{
    /// <inheritdoc/>
    public bool Equals(RegistrationOccurrence? other) =>
        other != null && Registration == other.Registration && CallPath.SequenceEqual(other.CallPath);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Registration);
        foreach (var call in CallPath)
            hash.Add(call);
        return hash.ToHashCode();
    }
}

/// <summary>
/// The configuration the walk from the entry point reached: the traced bodies in execution order, the
/// events that affect actions of an options type wherever they stand, and the compiler errors of the
/// binding class the walk attributed to configuration nodes. Built once per source analysis context and
/// read by every consumer (Р-2, ИНВ-6).
/// </summary>
internal sealed class ConfigurationTrace
{
    private readonly Lazy<IReadOnlySet<SyntaxNode>> _coveredNodes;
    private readonly Dictionary<(TracedBody, OptionsKind), ConfigurationLink?[]> _removals = new(new BodyKindComparer());
    private readonly Dictionary<ConfigurationEvent, ConfigurationLink> _eventLinks;
    private readonly Dictionary<ConfigurationEvent, HashSet<OptionsKind>> _readKinds;

    private readonly IReadOnlySet<SyntaxNode> _reached;
    private readonly Lazy<ActionRunsFold> _consumed;

    internal ConfigurationTrace(TracedBody root, IReadOnlyList<string> attributedInputs, IReadOnlySet<SyntaxNode>? reached = null,
        Microsoft.CodeAnalysis.CSharp.CSharpCompilation? compilation = null)
    {
        Compilation = compilation;
        _reached = reached ?? new HashSet<SyntaxNode>();
        _consumed = new Lazy<ActionRunsFold>(() => new ActionRunsBuilder(this).Build(), LazyThreadSafetyMode.ExecutionAndPublication);
        Root = root;
        AttributedInputs = attributedInputs;
        Events = CollectEvents(root).ToList();
        _eventLinks = EffectiveEventLinks(root);
        _readKinds = KindsAfterReads(root);
        _coveredNodes = new Lazy<IReadOnlySet<SyntaxNode>>(() => CollectNodes(root, []), LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>The compilation of the sources the walk read, when there is one: the values of the arguments are bound in it.</summary>
    public Microsoft.CodeAnalysis.CSharp.CSharpCompilation? Compilation { get; }

    /// <summary>The trace of a context the configuration is not read from.</summary>
    public static ConfigurationTrace Empty { get; } = new(new TracedBody(Microsoft.CodeAnalysis.CSharp.SyntaxFactory.CompilationUnit(), []), []);

    /// <summary>The body of the entry point.</summary>
    public TracedBody Root { get; }

    /// <summary>
    /// The events of the configuration in execution order, each once per body (a body replayed at several
    /// calls holds its events once: their link is the same node).
    /// </summary>
    public IReadOnlyList<ConfigurationEvent> Events { get; }

    /// <summary>
    /// The names of the compiler errors of the binding class the walk attributed to links it could not
    /// prove: an input of binding, in the order the walk met them.
    /// </summary>
    public IReadOnlyList<string> AttributedInputs { get; }

    /// <summary>
    /// Whether <paramref name="node"/> is a covered configuration node: the trace holds at least one action
    /// of it, with any verdict.
    /// </summary>
    public bool IsCovered(SyntaxNode node) => _coveredNodes.Value.Contains(node);

    /// <summary>
    /// Whether the walk from the entry point reached the configuration node <paramref name="node"/>,
    /// whatever it made of it (US-8): a covered node, a call of the surface it recognized — a
    /// registration without actions (<c>AddSwaggerGen()</c>, a delegate that only includes XML comments)
    /// and one refused by ПР-9 included — or an options class whose body it entered.
    /// </summary>
    public bool IsReached(SyntaxNode node) => _reached.Contains(node) || IsCovered(node);

    /// <summary>
    /// Every action on its full path from the entry point, in execution order, with its verdict. The
    /// expansion replays each body at each of its calls; on a call graph that calls a body many times the
    /// sequence is as long as the number of actions the code runs.
    /// </summary>
    public IEnumerable<TracedAction> Actions =>
        Expand(Root, [], [Root.Node], ImmutableList<ConfigurationLink>.Empty, static _ => null);

    /// <summary>
    /// The actions as the consumers fold them: each action once, with how many times the code runs it with
    /// that value and that verdict and the positions of its first and last runs in execution order, ordered
    /// by the first run. Built on the graph of the summaries of bodies, without expanding every path: a call
    /// graph that calls each helper twice, directly or through another helper, stays linear (ИНВ-5), and a
    /// repeated call keeps its effect (Р-2).
    /// </summary>
    public IReadOnlyList<ActionRuns> ConsumedActions => _consumed.Value.Runs;

    /// <summary>Every run of the actions <paramref name="select"/> takes in the exact execution order: see <see cref="ActionRunsFold.InExecutionOrder"/>.</summary>
    public ExecutionOrder InExecutionOrder(Func<ActionRuns, bool> select) => _consumed.Value.InExecutionOrder(select);

    /// <summary>Whether <paramref name="runs"/> runs at most as many times as the bodies of the trace hold entries: see <see cref="ActionRunsFold.InExecutionOrder"/>.</summary>
    public bool IsWithinSize(ActionRuns runs) => _consumed.Value.IsWithinSize(runs);

    /// <summary>
    /// The consumed actions that configure options of a kind <paramref name="kinds"/> holds, in the order
    /// the options apply them (Microsoft.Extensions.Options): see <see cref="InApplicationOrder(IEnumerable{ActionRuns}, bool)"/>.
    /// </summary>
    public IReadOnlyList<ActionRuns> InApplicationOrder(bool byLastRun, params OptionsKind[] kinds) =>
        InApplicationOrder(ConsumedActions.Where(a => a.Action.Options is { } options && kinds.Contains(options.Kind)), byLastRun);

    /// <summary>
    /// <paramref name="actions"/> in the order the options apply them: every <c>Configure</c>, then every
    /// <c>PostConfigure</c>; within a phase by the first run, or by the last run (<paramref name="byLastRun"/>)
    /// for a value the last run wins.
    /// </summary>
    public static IReadOnlyList<ActionRuns> InApplicationOrder(IEnumerable<ActionRuns> actions, bool byLastRun)
    {
        var list = actions.OrderBy(a => byLastRun ? a.Last : a.First).ToList();
        return [.. list.Where(a => a.Action.Phase == OptionsPhase.Configure), .. list.Where(a => a.Action.Phase == OptionsPhase.PostConfigure)];
    }

    /// <summary>
    /// The actions of <paramref name="body"/> on their full paths. <paramref name="removalAfterBody"/>
    /// gives, for an options type, the first removal that runs after the body in its callers.
    /// </summary>
    private IEnumerable<TracedAction> Expand(
        TracedBody body,
        ImmutableList<SyntaxNode> callPath,
        ImmutableList<SyntaxNode> bodies,
        ImmutableList<ConfigurationLink> prefix,
        Func<OptionsKind, ConfigurationLink?> removalAfterBody)
    {
        for (var i = 0; i < body.Entries.Count; i++)
        {
            var index = i;
            ConfigurationLink? RemovalAfterEntry(OptionsKind kind) => RemovalAfter(body, index, kind) ?? removalAfterBody(kind);

            switch (body.Entries[i])
            {
                case ActionEntry { Action: var action }:
                    var links = prefix.AddRange(action.Links);
                    var removal = action.Options is { } options ? RemovalAfterEntry(options.Kind) : null;
                    yield return new TracedAction(action, callPath, links, LinkProof.VerdictOf(links, removal, EarlyReadOf(action)),
                        Occurrence(action, callPath, bodies));
                    break;

                case CallEntry call:
                    foreach (var inner in Expand(call.Body, callPath.Add(call.Call), bodies.Add(call.Body.Node), prefix.AddRange(call.Links), RemovalAfterEntry))
                        yield return inner;
                    break;
            }
        }
    }


    /// <summary>
    /// The occurrence of the registration of <paramref name="action"/>: the nearest body on its path that
    /// holds the registration node (<paramref name="bodies"/>[i] is the body after <paramref name="callPath"/>[..i]).
    /// </summary>
    private static RegistrationOccurrence? Occurrence(ConfigurationAction action, ImmutableList<SyntaxNode> callPath, ImmutableList<SyntaxNode> bodies)
    {
        if (action.Options?.Registration is not { } registration)
            return null;
        for (var i = bodies.Count - 1; i >= 0; i--)
        {
            if (bodies[i].SyntaxTree == registration.SyntaxTree && bodies[i].Span.Contains(registration.Span))
                return new RegistrationOccurrence(registration, callPath.Take(i).ToList());
        }
        return new RegistrationOccurrence(registration, callPath);
    }

    /// <summary>The first early read of the options of <paramref name="action"/>, if any (ПР-7).</summary>
    /// <remarks>
    /// The link given is the decisive one of the read on its own path: the condition the read stands
    /// under, when every place it is reached from is conditional, else the read itself.
    /// </remarks>
    internal ConfigurationLink? EarlyReadOf(ConfigurationAction action) =>
        action.Options is { } options
            && Events.FirstOrDefault(e => e.Kind == LinkKind.Read && Affects(e, options.Kind)) is { } read
            ? _eventLinks.GetValueOrDefault(read, read.Link)
            : null;

    /// <summary>
    /// Whether the read <paramref name="read"/> affects the options of <paramref name="kind"/>: a read of
    /// <c>IOptions&lt;T&gt;.Value</c> affects T; a service provider built during the configuration affects the
    /// types that still have actions after it, in the execution order of the trace — a type whose whole
    /// configuration ran before it is seen complete.
    /// </summary>
    private bool Affects(ConfigurationEvent read, OptionsKind kind) =>
        read.Options is { } options
            ? options == kind
            : _readKinds.TryGetValue(read, out var kinds) && kinds.Contains(kind);

    /// <summary>
    /// For each read of every options type (a service provider built during the configuration), the types
    /// that have actions after it at one of its places: the actions after it in its body and after the calls
    /// that lead to it. Each body is visited once per set of types after it.
    /// </summary>
    private static Dictionary<ConfigurationEvent, HashSet<OptionsKind>> KindsAfterReads(TracedBody root)
    {
        var result = new Dictionary<ConfigurationEvent, HashSet<OptionsKind>>();
        var visited = new HashSet<(TracedBody, int)>(new BodyMaskComparer());
        var ownKinds = new Dictionary<TracedBody, int>(ReferenceEqualityComparer.Instance);
        static bool IsForeign(IEnumerable<ConfigurationLink> links) => links.Any(l => l is { Failure: not null, Foreign: true });

        // The options types a body configures by actions that may reach the options of the document: an action
        // proved to belong elsewhere (ПР-5) — on its own links or on the call that leads to it — does not count.
        int Mask(TracedBody body)
        {
            if (ownKinds.TryGetValue(body, out var known))
                return known;
            var mask = 0;
            foreach (var entry in body.Entries)
            {
                mask |= entry switch
                {
                    ActionEntry { Action: { Options: { } options } action } when !IsForeign(action.Links) => 1 << (int)options.Kind,
                    CallEntry call when !IsForeign(call.Links) => Mask(call.Body),
                    _ => 0,
                };
            }
            ownKinds[body] = mask;
            return mask;
        }

        void Visit(TracedBody body, int after)
        {
            if (!body.HasEvents || !visited.Add((body, after)))
                return;
            var suffix = after;
            for (var i = body.Entries.Count - 1; i >= 0; i--)
            {
                switch (body.Entries[i])
                {
                    case EventEntry { Event: { Kind: LinkKind.Read, Options: null } read }:
                        if (!result.TryGetValue(read, out var kinds))
                            result[read] = kinds = [];
                        for (var k = 0; k < 32; k++)
                        {
                            if ((suffix & (1 << k)) != 0)
                                kinds.Add((OptionsKind)k);
                        }
                        break;
                    case CallEntry call:
                        Visit(call.Body, suffix);
                        if (!IsForeign(call.Links))
                            suffix |= Mask(call.Body);
                        break;
                    case ActionEntry { Action: { Options: { } options } action } when !IsForeign(action.Links):
                        suffix |= 1 << (int)options.Kind;
                        break;
                }
            }
        }

        Visit(root, 0);
        return result;
    }

    private sealed class BodyMaskComparer : IEqualityComparer<(TracedBody Body, int Mask)>
    {
        public bool Equals((TracedBody Body, int Mask) x, (TracedBody Body, int Mask) y) =>
            ReferenceEquals(x.Body, y.Body) && x.Mask == y.Mask;

        public int GetHashCode((TracedBody Body, int Mask) obj) =>
            HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj.Body), obj.Mask);
    }

    /// <summary>
    /// The decisive link of each event on its own path (ПР-9): the failing link of the highest priority
    /// before it, from the entry point, over the places it is reached from — the event itself when one
    /// of them reaches it unconditionally. Each body is visited once per decisive prefix.
    /// </summary>
    private static Dictionary<ConfigurationEvent, ConfigurationLink> EffectiveEventLinks(TracedBody root)
    {
        var result = new Dictionary<ConfigurationEvent, ConfigurationLink>();
        var visited = new HashSet<(TracedBody, ConfigurationLink?)>(new VisitComparer());
        void Visit(TracedBody body, ConfigurationLink? prefix)
        {
            if (!body.HasEvents || !visited.Add((body, prefix)))
                return;
            foreach (var entry in body.Entries)
            {
                switch (entry)
                {
                    case EventEntry { Event: var e } eventEntry:
                        var path = LinkProof.Better(prefix, LinkProof.Decisive(eventEntry.Links));
                        var effective = path ?? e.Link;
                        // A place that reaches the event unconditionally decides: the event happens.
                        if (!result.TryGetValue(e, out var known) || known.Failure != e.Link.Failure && path == null)
                            result[e] = effective;
                        break;
                    case CallEntry call:
                        Visit(call.Body, LinkProof.Better(prefix, LinkProof.Decisive(call.Links)));
                        break;
                }
            }
        }

        Visit(root, null);
        return result;
    }

    private sealed class VisitComparer : IEqualityComparer<(TracedBody Body, ConfigurationLink? Prefix)>
    {
        public bool Equals((TracedBody Body, ConfigurationLink? Prefix) x, (TracedBody Body, ConfigurationLink? Prefix) y) =>
            ReferenceEquals(x.Body, y.Body) && Equals(x.Prefix, y.Prefix);

        public int GetHashCode((TracedBody Body, ConfigurationLink? Prefix) obj) =>
            HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj.Body), obj.Prefix);
    }

    /// <summary>
    /// The first removal of <paramref name="kind"/> after entry <paramref name="index"/> of <paramref name="body"/>,
    /// in this body and the bodies it calls after that entry; removals after the body come from its callers.
    /// Computed once per body and options type: a body replayed at many calls is searched once.
    /// </summary>
    internal ConfigurationLink? RemovalAfter(TracedBody body, int index, OptionsKind kind)
    {
        var suffix = Suffix(body, kind);
        return index + 1 < suffix.Length ? suffix[index + 1] : null;
    }

    /// <summary>For each entry of <paramref name="body"/>, the first removal of <paramref name="kind"/> at or after it.</summary>
    private ConfigurationLink?[] Suffix(TracedBody body, OptionsKind kind)
    {
        if (_removals.TryGetValue((body, kind), out var known))
            return known;
        var suffix = new ConfigurationLink?[body.Entries.Count];
        ConfigurationLink? next = null;
        for (var j = body.Entries.Count - 1; j >= 0; j--)
        {
            next = body.Entries[j] switch
            {
                // The removal on its own path: a removal under a condition is decided by the condition.
                EventEntry { Event: { Kind: LinkKind.Removal } removal } eventEntry when removal.Options == kind =>
                    LinkProof.Better(LinkProof.Decisive(eventEntry.Links), removal.Link),
                CallEntry { Body: { HasEvents: true } callee } call when FirstIn(callee, kind) is { } inner =>
                    LinkProof.Better(LinkProof.Decisive(call.Links), inner),
                _ => next,
            };
            suffix[j] = next;
        }
        _removals[(body, kind)] = suffix;
        return suffix;
    }

    private ConfigurationLink? FirstIn(TracedBody body, OptionsKind kind)
    {
        var suffix = Suffix(body, kind);
        return suffix.Length > 0 ? suffix[0] : null;
    }

    private static IEnumerable<ConfigurationEvent> CollectEvents(TracedBody root)
    {
        var seen = new HashSet<ConfigurationEvent>();
        var visited = new HashSet<TracedBody>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<IEnumerator<TraceEntry>>();
        stack.Push(root.Entries.GetEnumerator());
        visited.Add(root);
        while (stack.Count > 0)
        {
            var entries = stack.Peek();
            if (!entries.MoveNext())
            {
                stack.Pop();
                continue;
            }

            switch (entries.Current)
            {
                case EventEntry { Event: var e } when seen.Add(e):
                    yield return e;
                    break;
                case CallEntry { Body: { HasEvents: true } callee } when visited.Add(callee):
                    stack.Push(callee.Entries.GetEnumerator());
                    break;
            }
        }
    }

    private static HashSet<SyntaxNode> CollectNodes(TracedBody root, HashSet<TracedBody> visited)
    {
        var nodes = new HashSet<SyntaxNode>();
        var pending = new Stack<TracedBody>();
        pending.Push(root);
        visited.Add(root);
        while (pending.Count > 0)
        {
            foreach (var entry in pending.Pop().Entries)
            {
                switch (entry)
                {
                    case ActionEntry { Action: var action }:
                        nodes.Add(action.Node);
                        break;
                    case CallEntry { Body: var callee } when visited.Add(callee):
                        pending.Push(callee);
                        break;
                }
            }
        }

        return nodes;
    }

    private sealed class BodyKindComparer : IEqualityComparer<(TracedBody Body, OptionsKind Kind)>
    {
        public bool Equals((TracedBody Body, OptionsKind Kind) x, (TracedBody Body, OptionsKind Kind) y) =>
            ReferenceEquals(x.Body, y.Body) && x.Kind == y.Kind;

        public int GetHashCode((TracedBody Body, OptionsKind Kind) obj) =>
            HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj.Body), obj.Kind);
    }
}
