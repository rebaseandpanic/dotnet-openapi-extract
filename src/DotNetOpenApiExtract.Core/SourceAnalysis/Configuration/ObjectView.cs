using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DotNetOpenApiExtract.Core.SourceAnalysis.Configuration;

/// <summary>Which version of the value of an object a <see cref="ObjectView"/> gives.</summary>
internal enum ObjectViewVersion
{
    /// <summary>The expression written at the call: the object as its initializer creates it.</summary>
    Initializer,

    /// <summary>
    /// The value the walk computed (US-5): an object as every write before the end of the configuration left it,
    /// a variable in its value at the call, a captured variable in its last value (ПР-7).
    /// </summary>
    AccumulatedWrites,
}

/// <summary>
/// The value of an object a configuration action receives, as its readers parse it, in either version: the
/// expression written at the call (<see cref="ObjectViewVersion.Initializer"/>) — the object creation with its
/// initializer, a literal, a variable — or the value the walk computed from several statements
/// (<see cref="ObjectViewVersion.AccumulatedWrites"/>). A reader asks the view for the expression of a scalar,
/// the creation, the members and the entries, and for where a value is not computed; it reads both versions
/// the same way.
/// </summary>
/// <param name="Expression">The argument expression without parentheses and casts: where the value stands at the action.</param>
/// <param name="Version">The version of the value.</param>
internal sealed record ObjectView(ExpressionSyntax Expression, ObjectViewVersion Version)
{
    /// <summary>The value the walk computed, for <see cref="ObjectViewVersion.AccumulatedWrites"/>.</summary>
    public TracedValue? Stored { get; init; }

    /// <summary>The view of <paramref name="argument"/> as written.</summary>
    public static ObjectView Of(ExpressionSyntax argument) => new(Strip(argument), ObjectViewVersion.Initializer);

    /// <summary>The view of the value <paramref name="stored"/> the walk computed for <paramref name="expression"/>.</summary>
    public static ObjectView Accumulated(ExpressionSyntax expression, TracedValue stored) =>
        new(Strip(expression), ObjectViewVersion.AccumulatedWrites) { Stored = stored };

    /// <summary>
    /// This view at the place of an action whose call path is <paramref name="callPath"/>: the initializer
    /// version with a parameter of a helper replaced by the argument of its call; a computed value is already
    /// the one of its call.
    /// </summary>
    public ObjectView On(IReadOnlyList<SyntaxNode> callPath) =>
        Version == ObjectViewVersion.Initializer ? Of(ArgumentValues.Resolve(Expression, callPath)) : this;

    private TracedValue? Final => Stored == null ? null : ValueStore.Deref(Stored);

    private TrackedObject? Tracked => (Final as ReferenceValue)?.Object;

    /// <summary>
    /// The expression the value is read from: as written; for a computed value the expression it holds, the
    /// creation of its object; the expression at the action when it is not computed.
    /// </summary>
    public ExpressionSyntax Value => Final switch
    {
        ExpressionValue expression => Strip(expression.Expression),
        ReferenceValue { Object.Creation: { } creation } => creation,
        _ => Expression,
    };

    /// <summary>Where the whole value stopped being computed (US-5, «отказ»), or <see langword="null"/>.</summary>
    public FailedValue? Failure => Final as FailedValue;

    /// <summary>
    /// For an object that went to code the tool does not read: where. Every member <see cref="Members"/> does not
    /// list is unknown from there; the ones it lists were written after.
    /// </summary>
    public FailedValue? UnwrittenFailure => Tracked?.State.Failure;

    /// <summary>Whether the value is an object whose members are read: a creation, or an object the walk followed.</summary>
    public bool IsObject => Tracked != null || Failure == null && Creation != null;

    /// <summary>The object creation behind the value, or <see langword="null"/>.</summary>
    public BaseObjectCreationExpressionSyntax? Creation => Tracked is { } tracked ? tracked.Creation : Failure == null ? ObjectCreations.Of(Value) : null;

    /// <summary>
    /// The members of the object, each with its value: those of the initializer as written; for an object the
    /// walk followed, every member written before the end of the configuration in its last value.
    /// </summary>
    public IReadOnlyList<ViewMember> Members
    {
        get
        {
            if (Tracked is { } tracked)
                return tracked.State.Members.Select(m => new ViewMember(m.Name, Accumulated(m.Written, m.Value), m.Place)).ToList();
            if (Failure != null || Creation?.Initializer is not { } initializer)
                return [];
            var computed = Version == ObjectViewVersion.AccumulatedWrites;
            return initializer.Expressions.OfType<AssignmentExpressionSyntax>()
                .Where(a => a.Left is IdentifierNameSyntax)
                .Select(a => new ViewMember(((IdentifierNameSyntax)a.Left).Identifier.Text,
                    computed ? Accumulated(a.Right, new ExpressionValue(a.Right)) : Of(a.Right), a))
                .ToList();
        }
    }

    /// <summary>The value of the member <paramref name="name"/>, or <see langword="null"/> when none is written.</summary>
    public ViewMember? Member(string name) => Members.LastOrDefault(m => string.Equals(m.Name, name, StringComparison.Ordinal));

    /// <summary>
    /// The entries of a dictionary: those of the initializer as written (<c>["k"] = v</c>, <c>{ "k", v }</c>); for a
    /// dictionary the walk followed, every entry written before the end of the configuration. An entry of a form
    /// the readers do not take apart is an entry whose key and value are not known.
    /// </summary>
    public IReadOnlyList<ViewEntry> Entries
    {
        get
        {
            if (Tracked is { } tracked)
                return tracked.State.Entries.Select(e => new ViewEntry(Accumulated(e.KeyWritten, e.Key), Accumulated(e.Written, e.Value))).ToList();
            if (Failure != null || Creation?.Initializer is not { } initializer)
                return [];
            return initializer.Expressions.Select(entry => entry switch
            {
                AssignmentExpressionSyntax { Left: ImplicitElementAccessSyntax { ArgumentList.Arguments: [var key] } } indexed =>
                    new ViewEntry(Of(key.Expression), Of(indexed.Right)),
                InitializerExpressionSyntax { Expressions: [var key, var value] } => new ViewEntry(Of(key), Of(value)),
                _ => new ViewEntry(null, null),
            }).ToList();
        }
    }

    /// <summary>Where the entries of a dictionary the walk followed stopped being known, or <see langword="null"/>.</summary>
    public FailedValue? EntriesFailure => Tracked?.State.EntriesFailure;

    /// <summary><paramref name="expression"/> without enclosing parentheses and casts.</summary>
    public static ExpressionSyntax Strip(ExpressionSyntax expression)
    {
        while (true)
        {
            switch (expression)
            {
                case ParenthesizedExpressionSyntax paren:
                    expression = paren.Expression;
                    continue;
                case CastExpressionSyntax cast:
                    expression = cast.Expression;
                    continue;
                case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AsExpression } asCast:
                    expression = asCast.Left;
                    continue;
                case PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression } bang:
                    expression = bang.Operand;
                    continue;
                default:
                    return expression;
            }
        }
    }
}

/// <summary>A member of an object a <see cref="ObjectView"/> reads, its value and the write that gave it.</summary>
/// <param name="Name">The member.</param>
/// <param name="Value">Its value.</param>
/// <param name="Place">The write.</param>
internal sealed record ViewMember(string Name, ObjectView Value, SyntaxNode Place);

/// <summary>An entry of a dictionary a <see cref="ObjectView"/> reads; <see langword="null"/> key and value for a form not taken apart.</summary>
/// <param name="Key">The key.</param>
/// <param name="Value">The value.</param>
internal sealed record ViewEntry(ObjectView? Key, ObjectView? Value);
