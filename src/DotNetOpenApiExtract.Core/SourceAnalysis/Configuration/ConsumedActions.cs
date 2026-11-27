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
/// <param name="Count">How many times it runs with that value and that verdict.</param>
/// <param name="First">The position of its first run in the execution order.</param>
/// <param name="Last">The position of its last run in the execution order.</param>
/// <remarks>
/// A rule of a consumer reads the runs it needs: a value the last run wins takes the action at
/// <see cref="Last"/>, a value the first run wins at <see cref="First"/>; an effect that adds (a security
/// requirement, a converter, a repeated definition) is applied <see cref="Count"/> times. The runs of one
/// action are equal, so this gives what reading every run in order gives, without expanding the call graph.
/// </remarks>
internal sealed record ActionRuns(TracedAction Traced, long Count, BigInteger First, BigInteger Last)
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
/// arguments the calls on their paths pass to the parameters the values of the action read, written alike
/// in one file. A helper called with other arguments gives entries of its own.
/// </remarks>
internal sealed class ActionRunsBuilder(ConfigurationTrace trace)
{
    /// <summary>What a value of an action reads: a parameter still to bind, or the text it was bound to.</summary>
    private abstract record ValueRef;

    private sealed record Pending(SyntaxNode Method, ParameterSyntax Parameter) : ValueRef;

    private sealed record Bound(string File, string Text) : ValueRef;

    private sealed record Run(
        ConfigurationAction Action,
        ImmutableList<SyntaxNode> CallPath,
        ImmutableList<SyntaxNode> Bodies,
        ImmutableList<ConfigurationLink> Links,
        ConfigurationLink? Removal,
        ImmutableArray<ValueRef> Values,
        long Count,
        BigInteger First,
        BigInteger Last);

    private sealed record RunKey(ConfigurationAction Action, (LinkReason? Reason, bool Foreign) Verdict, bool Removed, string Values);

    private sealed record Visited(BigInteger Length, IReadOnlyList<Run> Runs);

    private readonly Dictionary<(TracedBody Body, (LinkReason?, bool) Prefix, string After), Visited> _memo = new(new MemoComparer());

    /// <summary>The runs of the actions of the trace, ordered by their first run.</summary>
    public IReadOnlyList<ActionRuns> Build()
    {
        var root = Visit(trace.Root, (null, false), ImmutableDictionary<OptionsKind, ConfigurationLink>.Empty);
        return root.Runs
            .Select(r => new ActionRuns(Materialize(r), r.Count, r.First, r.Last))
            .OrderBy(r => r.First)
            .ToList();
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
        var key = (body, prefix, string.Join(",", relevant.Keys.Order()));
        if (_memo.TryGetValue(key, out var known))
            return known;

        var runs = new Dictionary<RunKey, Run>();
        var order = new List<RunKey>();
        void Add(Run run)
        {
            var runKey = new RunKey(run.Action, VerdictClass(run.Links), run.Removal != null, Fingerprint(run.Values));
            if (runs.TryGetValue(runKey, out var existing))
            {
                runs[runKey] = existing with
                {
                    Count = existing.Count + run.Count,
                    First = BigInteger.Min(existing.First, run.First),
                    Last = BigInteger.Max(existing.Last, run.Last),
                };
                return;
            }
            runs[runKey] = run;
            order.Add(runKey);
        }

        BigInteger offset = 0;
        for (var i = 0; i < body.Entries.Count; i++)
        {
            var index = i;
            ConfigurationLink? RemovalAfter(OptionsKind kind) => trace.RemovalAfter(body, index, kind) ?? relevant.GetValueOrDefault(kind);

            switch (body.Entries[i])
            {
                case ActionEntry { Action: var action }:
                    Add(new Run(action, [], [], action.Links, action.Options is { } options ? RemovalAfter(options.Kind) : null,
                        ValuesOf(action), 1, offset, offset));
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
                    foreach (var run in inner.Runs)
                    {
                        Add(run with
                        {
                            CallPath = run.CallPath.Insert(0, call.Call),
                            Bodies = run.Bodies.Insert(0, call.Body.Node),
                            Links = call.Links.AddRange(run.Links),
                            Values = [.. run.Values.Select(v => BindAt(v, call.Call, method))],
                            First = run.First + offset,
                            Last = run.Last + offset,
                        });
                    }
                    offset += inner.Length;
                    break;
                }
            }
        }

        var visited = new Visited(offset, order.Select(k => runs[k]).ToList());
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
        return [.. values
            .SelectMany(v => v.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
            .Select(id => ArgumentValues.ParameterOf(id) is { } parameter ? (ValueRef)new Pending(parameter.Method, parameter.Parameter) : null)
            .OfType<ValueRef>()];
    }

    /// <summary>A value still to bind to a parameter of the callee, bound to the argument <paramref name="call"/> passes.</summary>
    private static ValueRef BindAt(ValueRef value, SyntaxNode call, SyntaxNode? method)
    {
        if (value is not Pending pending || pending.Method != method || call is not InvocationExpressionSyntax invocation)
            return value;
        if (ArgumentValues.ArgumentFor(invocation, pending.Method, pending.Parameter) is not { } argument)
            return new Bound(string.Empty, $"?{pending.Parameter.Identifier.ValueText}");
        var stripped = ObjectView.Strip(argument);
        return stripped is IdentifierNameSyntax identifier && ArgumentValues.ParameterOf(identifier) is { } parameter
            ? new Pending(parameter.Method, parameter.Parameter)
            : new Bound(stripped.SyntaxTree.FilePath, stripped.ToString());
    }

    private static string Fingerprint(ImmutableArray<ValueRef> values) =>
        string.Join("\u0001", values.Select(v => v switch
        {
            Bound bound => $"{bound.File}\u0002{bound.Text}",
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
