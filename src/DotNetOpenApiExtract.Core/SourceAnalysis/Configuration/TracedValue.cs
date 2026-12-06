using Microsoft.CodeAnalysis;

namespace DotNetOpenApiExtract.Core.SourceAnalysis.Configuration;

/// <summary>Where a service collection or a builder comes from (ПР-5).</summary>
internal enum OriginKind
{
    /// <summary>The host's: <c>builder.Services</c>, the parameter of <c>ConfigureServices</c>, a straight alias of them.</summary>
    Host,

    /// <summary>Proved to be another collection: <c>new ServiceCollection()</c>.</summary>
    Foreign,

    /// <summary>Not traced: whether it is the host's is not known.</summary>
    Unknown,
}

/// <summary>The origin of a value and the node that established it.</summary>
internal sealed record Origin(OriginKind Kind, SyntaxNode? Node)
{
    /// <summary>The host's collection or builder.</summary>
    public static Origin Host { get; } = new(OriginKind.Host, null);
}

/// <summary>
/// The nodes a value came through, from the latest back to its creation: where the compiler errors that
/// explain an unbound receiver are looked for.
/// </summary>
internal sealed record Provenance(SyntaxNode Node, Provenance? Previous)
{
    /// <summary><paramref name="previous"/> extended with <paramref name="node"/>.</summary>
    public static Provenance Through(SyntaxNode node, Provenance? previous) => new(node, previous);

    /// <summary>The same nodes in the same order, compared along the list without recursion (ИНВ-5).</summary>
    public bool Equals(Provenance? other)
    {
        Provenance? left = this;
        var right = other;
        while (!ReferenceEquals(left, right))
        {
            if (left is null || right is null || !Equals(left.Node, right.Node))
                return false;
            (left, right) = (left.Previous, right.Previous);
        }
        return true;
    }

    /// <summary>The hash of the latest nodes: equal lists have equal latest nodes.</summary>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        Provenance? p = this;
        for (var i = 0; i < 8 && p != null; i++, p = p.Previous)
            hash.Add(p.Node);
        return hash.ToHashCode();
    }

    /// <summary>The nodes from the latest back.</summary>
    public IEnumerable<SyntaxNode> Nodes
    {
        get
        {
            for (var p = this; p != null; p = p.Previous)
                yield return p.Node;
        }
    }
}

/// <summary>The abstract value of an expression as the walk traces it.</summary>
internal abstract record TracedValue
{
    /// <summary>A value the walk does not trace.</summary>
    public static TracedValue Unknown { get; } = new UnknownValue();

    /// <summary>The nodes the value came through, if traced.</summary>
    public virtual Provenance? Provenance => null;
}

/// <summary>A value the walk does not trace.</summary>
internal sealed record UnknownValue : TracedValue;

/// <summary>
/// A service collection, a host builder or an intermediate builder: the receiver of registrations.
/// <paramref name="Options"/> is the options type of an <c>OptionsBuilder&lt;T&gt;</c> or of an options object
/// the walk did not get from a registration. <paramref name="Name"/> is the outcome of the options name
/// an <c>OptionsBuilder&lt;T&gt;</c> was created for (<c>AddOptions&lt;T&gt;("name")</c>): its
/// <c>Configure</c> and <c>PostConfigure</c> register for that name.
/// </summary>
internal sealed record ReceiverValue(ReceiverKind Kind, Origin Origin, Provenance? From, OptionsKind? Options = null, LinkOutcome? Name = null) : TracedValue
{
    /// <inheritdoc/>
    public override Provenance? Provenance => From;
}

/// <summary>The options object a registration hands to its delegate (Р-3): its origin is the registration.</summary>
internal sealed record OptionsValue(OptionsRef Ref, Provenance? From) : TracedValue
{
    /// <inheritdoc/>
    public override Provenance? Provenance => From;
}

/// <summary>A nested object of options (<c>o.JsonSerializerOptions</c>): it keeps the options it came from.</summary>
internal sealed record NestedOptionsValue(OptionsRef Ref, string Member, Provenance? From) : TracedValue
{
    /// <inheritdoc/>
    public override Provenance? Provenance => From;
}

/// <summary>An object of a type of the project created straight in the walk: its exact type is known.</summary>
internal sealed record ObjectValue(INamedTypeSymbol? Type, string TypeName, SyntaxNode Creation) : TracedValue;

/// <summary>A service provider built from a collection during the configuration.</summary>
internal sealed record ServiceProviderValue(Provenance? From) : TracedValue
{
    /// <inheritdoc/>
    public override Provenance? Provenance => From;
}

/// <summary>
/// An options accessor made from an object of its own (<c>Options.Create(…)</c>, <c>new OptionsWrapper&lt;T&gt;(…)</c>):
/// reading its value reads that object, not the options of the host.
/// </summary>
internal sealed record DetachedOptionsValue : TracedValue;

/// <summary>
/// The document a built-in document transformer of <c>AddOpenApi</c> receives: an assignment of its
/// <c>Info</c> is an action of the info of the document <paramref name="Ref"/> registers.
/// </summary>
internal sealed record TransformedDocumentValue(OptionsRef Ref) : TracedValue;
