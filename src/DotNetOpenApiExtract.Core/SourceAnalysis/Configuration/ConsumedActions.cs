using System.Collections.Immutable;
using System.Numerics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DotNetOpenApiExtract.Core.SourceAnalysis.Configuration;

/// <summary>
/// An action of the trace as the consumers fold it: one representative on its full path, how many times
/// the code runs it with that value and that verdict, and the first and the last of those times in the
/// execution order of the whole configuration.
/// </summary>
/// <param name="Traced">The action on the path of its first run.</param>
/// <param name="Count">How many times it runs with that value and that verdict: the number of paths, which nested calls multiply, so unbounded.</param>
/// <param name="First">The position of its first run in the execution order.</param>
/// <param name="Last">The position of its last run in the execution order.</param>
/// <remarks>
/// A rule of a consumer reads the runs it needs: a value the last run wins takes the action at
/// <see cref="Last"/>, a value the first run wins at <see cref="First"/>. A consumer whose result depends on
/// the order of every run (the converters, the security requirements) reads them in the exact execution
/// order from <see cref="ActionRunsFold.InExecutionOrder"/>.
/// </remarks>
internal sealed record ActionRuns(TracedAction Traced, BigInteger Count, BigInteger First, BigInteger Last)
{
    /// <summary>The action.</summary>
    public ConfigurationAction Action => Traced.Action;

    /// <summary>The verdict of the action.</summary>
    public ConfigurationVerdict Verdict => Traced.Verdict;

    /// <summary>The calls from the entry point to the body of its first run.</summary>
    public IReadOnlyList<SyntaxNode> CallPath => Traced.CallPath;
}

/// <summary>
/// Folds the trace into <see cref="ActionRuns"/> on the graph of the summaries of bodies: a body is visited
/// once per class of the verdict of the path before it and per set of options types removed after it, and
/// the runs of its actions are composed at each call, so a body called many times costs one visit (ИНВ-5).
/// </summary>
/// <remarks>
/// Two runs of one action are one entry when they share the verdict and the values of their parameters: the
/// arguments the calls on their paths pass to the parameters the values of the action read, compared by what
/// they bind to — a constant by its value, a member or a variable by its symbol — and, when no value is
/// established, by the argument itself (one expression of the source, read alike at each of its runs), never by
/// its text. A helper called with other values gives entries of its own.
/// </remarks>
internal sealed class ActionRunsBuilder(ConfigurationTrace trace)
{
    /// <summary>What a value of an action reads: a parameter still to bind, or the value it was bound to.</summary>
    internal abstract record ValueRef;

    private sealed record Pending(SyntaxNode Method, ParameterSyntax Parameter) : ValueRef;

    /// <summary>A bound argument: <paramref name="Key"/> is its value, its symbol, or the argument expression itself.</summary>
    private sealed record Bound(string Key) : ValueRef;

    internal sealed record Run(
        ConfigurationAction Action,
        ImmutableList<SyntaxNode> CallPath,
        ImmutableList<SyntaxNode> Bodies,
        ImmutableList<ConfigurationLink> Links,
        ConfigurationLink? Removal,
        ImmutableArray<ValueRef> Values,
        BigInteger Count,
        BigInteger First,
        BigInteger Last);

    private sealed record RunKey(ConfigurationAction Action, (LinkReason? Reason, bool Foreign) Verdict, LinkReason? Removal, bool Removed, string Values);

    /// <summary>An entry of the sequence of a visited body: one of its runs, or the runs of a body it calls.</summary>
    internal abstract record Item;

    /// <summary>An action of the body itself: the run at <paramref name="Index"/>.</summary>
    internal sealed record Direct(int Index) : Item;

    /// <summary>A call: the sequence of <paramref name="Child"/>, whose run <c>j</c> is the run <c>Map[j]</c> of the caller.</summary>
    internal sealed record Nested(Visited Child, int[] Map, SyntaxNode Call) : Item;

    /// <summary>A visited body: the length of its execution, its runs and the sequence that gives their exact order.</summary>
    internal sealed record Visited(BigInteger Length, IReadOnlyList<Run> Runs, ImmutableArray<Item> Items);

    private readonly Dictionary<(TracedBody Body, (LinkReason?, bool) Prefix, string After), Visited> _memo = new(new MemoComparer());

    /// <summary>The runs of the actions of the trace, with the sequence of their exact order.</summary>
    public ActionRunsFold Build()
    {
        var root = Visit(trace.Root, (null, false), ImmutableDictionary<OptionsKind, ConfigurationLink>.Empty);
        var runs = root.Runs.Select(r => new ActionRuns(Materialize(r), r.Count, r.First, r.Last)).ToList();
        // An unconditional RemoveAll / Replace after a run takes it out of the options (ПР-5): it cannot run,
        // so it neither wins nor makes a value unknown (ПР-6). A removal under a condition keeps it, unapplied.
        var removed = root.Runs.Select(r => r.Removal?.Failure == LinkReason.Removed).ToList();
        return new ActionRunsFold(root, runs, removed, SizeOf(trace.Root));
    }

    /// <summary>The number of entries of every body the trace holds, each body counted once.</summary>
    private static long SizeOf(TracedBody root)
    {
        var seen = new HashSet<TracedBody>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<TracedBody>([root]);
        long size = 0;
        while (pending.TryPop(out var body))
        {
            if (!seen.Add(body))
                continue;
            size += body.Entries.Count;
            foreach (var call in body.Entries.OfType<CallEntry>())
                pending.Push(call.Body);
        }
        return size;
    }

    private TracedAction Materialize(Run run)
    {
        var links = run.Links;
        var verdict = LinkProof.VerdictOf(links, run.Removal, trace.EarlyReadOf(run.Action));
        return new TracedAction(run.Action, run.CallPath, links, verdict, Occurrence(run));
    }

    private RegistrationOccurrence? Occurrence(Run run)
    {
        if (run.Action.Options?.Registration is not { } registration)
            return null;
        var bodies = run.Bodies.Insert(0, trace.Root.Node);
        for (var i = bodies.Count - 1; i >= 0; i--)
        {
            if (bodies[i].SyntaxTree == registration.SyntaxTree && bodies[i].Span.Contains(registration.Span))
                return new RegistrationOccurrence(registration, run.CallPath.Take(i).ToList());
        }
        return new RegistrationOccurrence(registration, run.CallPath);
    }

    private Visited Visit(TracedBody body, (LinkReason? Reason, bool Foreign) prefix, ImmutableDictionary<OptionsKind, ConfigurationLink> after)
    {
        var relevant = after.Where(r => body.OptionsKinds.Contains(r.Key)).ToImmutableDictionary();
        var key = (body, prefix, string.Join(",", relevant.OrderBy(r => r.Key).Select(r => $"{r.Key}:{r.Value.Failure}")));
        if (_memo.TryGetValue(key, out var known))
            return known;

        var runs = new Dictionary<RunKey, int>();
        var order = new List<Run>();
        var items = ImmutableArray.CreateBuilder<Item>();
        int Add(Run run)
        {
            // The removal after the run by its reason: a certain removal takes the run out, one under a condition does not.
            var runKey = new RunKey(run.Action, VerdictClass(run.Links), run.Removal?.Failure, run.Removal != null, Fingerprint(run.Values));
            if (runs.TryGetValue(runKey, out var index))
            {
                var existing = order[index];
                order[index] = existing with
                {
                    Count = existing.Count + run.Count,
                    First = BigInteger.Min(existing.First, run.First),
                    Last = BigInteger.Max(existing.Last, run.Last),
                };
                return index;
            }
            runs[runKey] = order.Count;
            order.Add(run);
            return order.Count - 1;
        }

        BigInteger offset = 0;
        for (var i = 0; i < body.Entries.Count; i++)
        {
            var index = i;
            ConfigurationLink? RemovalAfter(OptionsKind kind) => trace.RemovalAfter(body, index, kind) ?? relevant.GetValueOrDefault(kind);

            switch (body.Entries[i])
            {
                case ActionEntry { Action: var action }:
                    items.Add(new Direct(Add(new Run(action, [], [], action.Links, action.Options is { } options ? RemovalAfter(options.Kind) : null,
                        ValuesOf(action), 1, offset, offset))));
                    offset += 1;
                    break;

                case CallEntry call:
                {
                    var later = call.Body.OptionsKinds
                        .Select(kind => (Kind: kind, Link: RemovalAfter(kind)))
                        .Where(r => r.Link != null)
                        .ToImmutableDictionary(r => r.Kind, r => r.Link!);
                    var inner = Visit(call.Body, Combine(prefix, call.Links), later);
                    var method = call.Body.Node.Parent;
                    var map = new int[inner.Runs.Count];
                    for (var j = 0; j < inner.Runs.Count; j++)
                    {
                        var run = inner.Runs[j];
                        map[j] = Add(run with
                        {
                            CallPath = run.CallPath.Insert(0, call.Call),
                            Bodies = run.Bodies.Insert(0, call.Body.Node),
                            Links = call.Links.AddRange(run.Links),
                            Values = [.. run.Values.Select(v => BindAt(v, call.Call, method, trace.Compilation))],
                            First = run.First + offset,
                            Last = run.Last + offset,
                        });
                    }
                    items.Add(new Nested(inner, map, call.Call));
                    offset += inner.Length;
                    break;
                }
            }
        }

        var visited = new Visited(offset, order, items.ToImmutable());
        _memo[key] = visited;
        return visited;
    }

    /// <summary>The class of the verdict a list of links gives: the reason of its decisive link, whether one proves the action belongs elsewhere.</summary>
    private static (LinkReason? Reason, bool Foreign) VerdictClass(IReadOnlyList<ConfigurationLink> links) =>
        (LinkProof.Decisive(links)?.Failure, links.Any(l => l is { Failure: not null, Foreign: true }));

    private static (LinkReason? Reason, bool Foreign) Combine((LinkReason? Reason, bool Foreign) prefix, IReadOnlyList<ConfigurationLink> links)
    {
        var (reason, foreign) = VerdictClass(links);
        var stronger = prefix.Reason is not { } earlier ? reason
            : reason is not { } later ? earlier
            : LinkProof.Priority(later) < LinkProof.Priority(earlier) ? later : earlier;
        return (stronger, prefix.Foreign || foreign);
    }

    /// <summary>The parameters the values of <paramref name="action"/> read, each still to bind, and the other names as written.</summary>
    private static ImmutableArray<ValueRef> ValuesOf(ConfigurationAction action)
    {
        IEnumerable<ExpressionSyntax> values = action.Node switch
        {
            AssignmentExpressionSyntax assignment when action.View.Count == 0 => [assignment.Right],
            _ => action.View.Select(v => v.Expression),
        };
        // An action of a transformer belongs to the document its registration names: the arguments of the
        // registration are values of it, so the runs under two registrations of other names stay two entries.
        if (action is { Kind: ActionKind.Transformer, Options.Registration: InvocationExpressionSyntax registration })
            values = values.Concat(registration.ArgumentList.Arguments.Select(a => a.Expression));
        return [.. values
            .SelectMany(v => v.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
            .Select(id => ArgumentValues.ParameterOf(id) is { } parameter ? (ValueRef)new Pending(parameter.Method, parameter.Parameter) : null)
            .OfType<ValueRef>()];
    }

    /// <summary>A value still to bind to a parameter of the callee, bound to the argument <paramref name="call"/> passes.</summary>
    private static ValueRef BindAt(ValueRef value, SyntaxNode call, SyntaxNode? method, Microsoft.CodeAnalysis.CSharp.CSharpCompilation? compilation)
    {
        if (value is not Pending pending || pending.Method != method || call is not InvocationExpressionSyntax invocation)
            return value;
        if (ArgumentValues.ArgumentFor(invocation, pending.Method, pending.Parameter) is not { } argument)
            return new Bound($"missing\u0002{NodeKey(pending.Parameter)}");
        var stripped = ObjectView.Strip(argument);
        return stripped is IdentifierNameSyntax identifier && ArgumentValues.ParameterOf(identifier) is { } parameter
            ? new Pending(parameter.Method, parameter.Parameter)
            : new Bound(ValueKey(stripped, compilation));
    }

    /// <summary>
    /// What an argument binds to: a constant by its type and value (a string the readers compute from
    /// constants included), a member or a variable by its symbol; otherwise the expression itself.
    /// </summary>
    private static string ValueKey(ExpressionSyntax argument, Microsoft.CodeAnalysis.CSharp.CSharpCompilation? compilation)
    {
        if (compilation != null && compilation.ContainsSyntaxTree(argument.SyntaxTree))
        {
            var model = compilation.GetSemanticModel(argument.SyntaxTree);
            if (model.GetConstantValue(argument) is { HasValue: true, Value: var constant })
                return $"const\u0002{constant?.GetType().FullName}\u0002{constant}";
            if (model.GetSymbolInfo(argument).Symbol is { Kind: SymbolKind.Field or SymbolKind.Property or SymbolKind.Local or SymbolKind.Method } symbol)
                return $"symbol\u0002{symbol.ToDisplayString()}\u0002{string.Join(",", symbol.Locations.Select(l => $"{l.SourceTree?.FilePath}:{l.SourceSpan.Start}"))}";
        }

        // Without binding, a string the readers compute from literals and the constants of the project.
        if (InvocationMatcher.GetStringValue(argument, compilation) is { } text)
            return $"const\u0002{typeof(string).FullName}\u0002{text}";
        return $"node\u0002{NodeKey(argument)}";
    }

    private static string NodeKey(SyntaxNode node) => $"{node.SyntaxTree.FilePath}:{node.SpanStart}:{node.Span.Length}";

    private static string Fingerprint(ImmutableArray<ValueRef> values) =>
        string.Join("\u0001", values.Select(v => v switch
        {
            Bound bound => bound.Key,
            Pending pending => $"@{pending.Parameter.SpanStart}:{pending.Parameter.SyntaxTree.FilePath}",
            _ => string.Empty,
        }));

    private sealed class MemoComparer : IEqualityComparer<(TracedBody Body, (LinkReason?, bool) Prefix, string After)>
    {
        public bool Equals((TracedBody Body, (LinkReason?, bool) Prefix, string After) x, (TracedBody Body, (LinkReason?, bool) Prefix, string After) y) =>
            ReferenceEquals(x.Body, y.Body) && x.Prefix.Equals(y.Prefix) && x.After == y.After;

        public int GetHashCode((TracedBody Body, (LinkReason?, bool) Prefix, string After) obj) =>
            HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj.Body), obj.Prefix, obj.After);
    }
}

/// <summary>
/// The fold of the trace: its runs, and the exact execution order of the runs a consumer selects, unfolded
/// from the sequence of the visited bodies without expanding the bodies that hold none of them.
/// </summary>
internal sealed class ActionRunsFold
{
    private readonly ActionRunsBuilder.Visited _root;
    private readonly IReadOnlyList<ActionRuns> _runs;
    private readonly IReadOnlyList<bool> _removed;
    private readonly long _size;

    internal ActionRunsFold(ActionRunsBuilder.Visited root, IReadOnlyList<ActionRuns> runs, IReadOnlyList<bool> removed, long size)
    {
        _root = root;
        _runs = runs;
        _removed = removed;
        _size = size;
        Runs = runs.Where((_, i) => !removed[i]).OrderBy(r => r.First).ToList();
    }

    /// <summary>
    /// The runs of the actions of the trace a consumer reads, ordered by their first run: every run but those
    /// an unconditional removal of their options after them takes out (ПР-5), which cannot run at all.
    /// </summary>
    public IReadOnlyList<ActionRuns> Runs { get; }

    /// <summary>Whether <paramref name="runs"/> runs at most as many times as the bodies of the trace hold entries all together.</summary>
    public bool IsWithinSize(ActionRuns runs) => runs.Count <= _size;

    /// <summary>
    /// Every run of the actions <paramref name="select"/> takes, in the exact execution order of the whole
    /// configuration — one element per run, the same <see cref="ActionRuns"/> repeated for each run of it.
    /// The order is given only when no selected action runs more times than the bodies of the trace hold
    /// entries all together (each body counted once): the sequence is then at most that size per action, and
    /// unfolding it stays polynomial in the sources. Otherwise <see cref="ExecutionOrder.Exceeded"/> names the
    /// action and the call from which the number of its runs exceeds that size.
    /// </summary>
    public ExecutionOrder InExecutionOrder(Func<ActionRuns, bool> select)
    {
        var selected = new HashSet<int>();
        for (var i = 0; i < _runs.Count; i++)
        {
            if (_removed[i] || !select(_runs[i]))
                continue;
            if (_runs[i].Count > _size)
                return new ExecutionOrder(null, _runs[i], PlaceOf(i));
            selected.Add(i);
        }

        return new ExecutionOrder([.. Expand(_root, selected).Select(i => _runs[i])], null, null);
    }

    private static IEnumerable<int> Expand(ActionRunsBuilder.Visited visited, HashSet<int> selected)
    {
        foreach (var item in visited.Items)
        {
            switch (item)
            {
                case ActionRunsBuilder.Direct direct when selected.Contains(direct.Index):
                    yield return direct.Index;
                    break;
                case ActionRunsBuilder.Nested nested:
                    var inner = new HashSet<int>();
                    for (var j = 0; j < nested.Map.Length; j++)
                    {
                        if (selected.Contains(nested.Map[j]))
                            inner.Add(j);
                    }
                    if (inner.Count == 0)
                        break;
                    foreach (var j in Expand(nested.Child, inner))
                        yield return nested.Map[j];
                    break;
            }
        }
    }

    /// <summary>
    /// The call, on the path of the first run of the run <paramref name="index"/>, from which the number of
    /// its runs exceeds the size of the trace: the call of the deepest body in which it runs more times.
    /// </summary>
    private SyntaxNode? PlaceOf(int index)
    {
        SyntaxNode? place = null;
        var visited = _root;
        var position = visited.Runs[index].First;
        while (true)
        {
            BigInteger offset = 0;
            ActionRunsBuilder.Nested? into = null;
            var inner = -1;
            foreach (var item in visited.Items)
            {
                if (item is ActionRunsBuilder.Nested nested && position >= offset && position < offset + nested.Child.Length)
                {
                    for (var j = 0; j < nested.Map.Length; j++)
                    {
                        if (nested.Map[j] == index && nested.Child.Runs[j].First == position - offset)
                        {
                            inner = j;
                            break;
                        }
                    }
                    into = nested;
                    break;
                }
                offset += item is ActionRunsBuilder.Nested n ? n.Child.Length : 1;
            }

            if (into == null || inner < 0)
                return place;
            if (visited.Runs[index].Count > _size)
                place = into.Call;
            visited = into.Child;
            index = inner;
            position -= offset;
        }
    }
}

/// <summary>
/// The runs a consumer selected in their exact execution order, or, when an action of them runs more times
/// than the trace holds entries, that action and the call from which it does (<see cref="Place"/>).
/// </summary>
internal sealed record ExecutionOrder(IReadOnlyList<ActionRuns>? Runs, ActionRuns? Exceeded, SyntaxNode? Place)
{
    /// <summary>
    /// <see cref="Runs"/> in the order the options apply them: every <c>Configure</c>, then every
    /// <c>PostConfigure</c>, each in the execution order.
    /// </summary>
    public IReadOnlyList<ActionRuns>? InApplicationOrder() => Runs == null
        ? null
        : [.. Runs.Where(r => r.Action.Phase != OptionsPhase.PostConfigure), .. Runs.Where(r => r.Action.Phase == OptionsPhase.PostConfigure)];
}
