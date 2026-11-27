using Microsoft.CodeAnalysis;

namespace DotNetOpenApiExtract.Core.SourceAnalysis.Configuration;

/// <summary>What one way of proving a link found: proved, proved to lead elsewhere, or not proved for a reason.</summary>
/// <param name="Proved">The link is proved.</param>
/// <param name="Reason">Why it is not proved; <see langword="null"/> when proved.</param>
/// <param name="Foreign">The link is proved to lead elsewhere (ПР-5).</param>
/// <param name="Subjects">Names the warning gives instead of the names of the affected calls.</param>
internal sealed record LinkOutcome(bool Proved, LinkReason? Reason = null, bool Foreign = false, IReadOnlyList<string>? Subjects = null)
{
    /// <summary>The link is proved.</summary>
    public static LinkOutcome Yes { get; } = new(true);

    /// <summary>The link is not proved, for <paramref name="reason"/>.</summary>
    public static LinkOutcome No(LinkReason reason, IReadOnlyList<string>? subjects = null) => new(false, reason, Subjects: subjects);

    /// <summary>The link is proved to lead elsewhere, for <paramref name="reason"/>.</summary>
    public static LinkOutcome Elsewhere(LinkReason reason) => new(false, reason, Foreign: true);
}

/// <summary>
/// The one definition of the predicate «the link is proved» (ПР-1…ПР-5, ПР-8), of the priority of the
/// reasons of one action and of its verdict. The walk asks it for every link it builds; the emitter and
/// the consumers read the verdicts it gives.
/// </summary>
/// <remarks>
/// The order for one link:
/// <list type="number">
/// <item>The link binds to a symbol: the semantic decision for its kind stands, and nothing revises it.</item>
/// <item>The link has no symbol: a positive syntactic proof by the rules of its kind (the surface by its
/// name on a traced receiver, one declaration of the project for a call, the traced origin of options).
/// A link proved so — or proved so to lead elsewhere — is decided whatever the binding status.</item>
/// <item>The rest is not proved. Its reason is «binding» when a compiler error of the binding class is
/// attributed to its place (the link, its receiver chain, the provenance of its receiver) or the
/// compilation with the full references was not built; otherwise the reason of its kind.</item>
/// </list>
/// The condition of a link is decided apart from this order and has priority when the warning is chosen.
/// </remarks>
internal static class LinkProof
{
    /// <summary>
    /// The priority of a reason for one action, the smaller the stronger: an inactive <c>#if</c> branch
    /// (US-7, given by another reader) is 0, then a condition (ПР-3), then binding, then every other
    /// link of ПР-2, ПР-4, ПР-5 and ПР-7.
    /// </summary>
    public static int Priority(LinkReason reason) => reason switch
    {
        LinkReason.Conditional => 1,
        LinkReason.Binding     => 2,
        _                      => 3,
    };

    /// <summary>A conditional link of <paramref name="kind"/> at <paramref name="node"/>: decided apart from proof.</summary>
    public static ConfigurationLink Conditional(LinkKind kind, SyntaxNode node) => new(kind, node, LinkReason.Conditional);

    /// <summary>A link proved by construction (a branch-free step whose kind needs no proof).</summary>
    public static ConfigurationLink Proved(LinkKind kind, SyntaxNode node) => new(kind, node);

    /// <summary>
    /// The link of <paramref name="kind"/> at <paramref name="node"/> by the order of this class:
    /// <paramref name="bySymbol"/> when the link binds (<see langword="null"/> when it does not), else
    /// <paramref name="bySyntax"/> when it proves the link, else binding when <paramref name="bindingInput"/>
    /// attributes an input to the place, else the reason of <paramref name="bySyntax"/>.
    /// </summary>
    /// <param name="bindingInput">
    /// Called only for a link left unproved: whether an input of binding is attributed to its place, and
    /// the name of that input when it has one.
    /// </param>
    public static ConfigurationLink Prove(
        LinkKind kind,
        SyntaxNode node,
        LinkOutcome? bySymbol,
        LinkOutcome bySyntax,
        Func<(bool Attributed, string? Input)> bindingInput)
    {
        if (bySymbol is { } symbolic)
            return Of(kind, node, symbolic);
        // A positive syntactic decision stands: proved, or proved to lead elsewhere (new ServiceCollection(),
        // another constant options name). Binding explains only what the syntax could not decide.
        if (bySyntax.Proved || bySyntax.Foreign)
            return Of(kind, node, bySyntax);

        var (attributed, input) = bindingInput();
        return attributed
            ? new ConfigurationLink(kind, node, LinkReason.Binding, Input: input)
            : Of(kind, node, bySyntax);
    }

    private static ConfigurationLink Of(LinkKind kind, SyntaxNode node, LinkOutcome outcome) =>
        outcome.Proved
            ? Proved(kind, node)
            : new ConfigurationLink(kind, node, outcome.Reason, outcome.Foreign, Subjects: outcome.Subjects);

    /// <summary>
    /// The decisive link among <paramref name="links"/> (path order, from the entry point) and the links
    /// of events that affect the action from outside its path (<paramref name="extra"/>): the failing link
    /// of the highest priority, the first of them from the entry point (an outer condition before a nested
    /// one; a link of the path before an event). <see langword="null"/> when every link is proved.
    /// </summary>
    public static ConfigurationLink? Decisive(IEnumerable<ConfigurationLink> links, params ConfigurationLink?[] extra)
    {
        ConfigurationLink? decisive = null;
        foreach (var link in links.Concat(extra.OfType<ConfigurationLink>()))
        {
            if (link.Failure is not { } reason)
                continue;
            if (decisive == null || Priority(reason) < Priority(decisive.Failure!.Value))
                decisive = link;
        }
        return decisive;
    }

    /// <summary>
    /// The verdict of an action with <paramref name="links"/> on its path, a later removal of its options
    /// (<paramref name="removal"/>) and an early read of them (<paramref name="earlyRead"/>): applied when
    /// every link is proved; foreign when any failing link proves the action belongs elsewhere; otherwise
    /// not applied. The link of the verdict is the decisive one.
    /// </summary>
    public static ConfigurationVerdict VerdictOf(
        IReadOnlyList<ConfigurationLink> links, ConfigurationLink? removal, ConfigurationLink? earlyRead)
    {
        var decisive = Decisive(links, removal, earlyRead);
        if (decisive == null)
            return ConfigurationVerdict.Applied;
        var foreign = links.Any(l => l is { Failure: not null, Foreign: true });
        return new ConfigurationVerdict(foreign ? VerdictKind.Foreign : VerdictKind.NotApplied, decisive);
    }

    /// <summary>
    /// The better of two decisive candidates where <paramref name="earlier"/> stands before
    /// <paramref name="later"/> on the path: the stronger reason; the earlier one on a tie.
    /// </summary>
    public static ConfigurationLink? Better(ConfigurationLink? earlier, ConfigurationLink? later)
    {
        if (later?.Failure is not { } laterReason)
            return earlier?.Failure != null ? earlier : null;
        if (earlier?.Failure is not { } earlierReason)
            return later;
        return Priority(laterReason) < Priority(earlierReason) ? later : earlier;
    }
}
