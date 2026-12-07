using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DotNetOpenApiExtract.Core.SourceAnalysis.Configuration;

/// <summary>Why the walk does not compute a value (US-5, «отказ»).</summary>
internal enum ValueFailureKind
{
    /// <summary>A write that does not run on every path (ПР-3), with no unconditional write after it.</summary>
    ConditionalWrite,

    /// <summary>A variable given another object by a choice (<c>?:</c>, <c>switch</c>, <c>??</c>, <c>?.</c>).</summary>
    NotStraight,

    /// <summary>The object went to code the tool does not read: a method without a body in the project, a delegate it does not read.</summary>
    Escaped,

    /// <summary>The variable was passed by <c>ref</c> or <c>out</c>: it may hold another object after the call.</summary>
    ByReference,
}

/// <summary>A value read as written at its own place: a literal, a constant, a read of configuration, a call.</summary>
/// <param name="Expression">The expression, without parentheses and casts.</param>
internal sealed record ExpressionValue(ExpressionSyntax Expression) : TracedValue;

/// <summary>An object of the document metadata the walk follows: every variable and field that holds it is this object.</summary>
/// <param name="Object">The object.</param>
internal sealed record ReferenceValue(TrackedObject Object) : TracedValue;

/// <summary>A value the walk does not compute, and where it stopped computing it.</summary>
/// <param name="Place">The node that made it unknown: the write, the call, the reassignment.</param>
/// <param name="Kind">Why.</param>
internal sealed record FailedValue(SyntaxNode Place, ValueFailureKind Kind) : TracedValue;

/// <summary>
/// A variable a delegate of a registration reads from the code around it: the host runs the delegate when it
/// creates the options, after the whole configuration, so the variable is read in its last value (ПР-7).
/// </summary>
/// <param name="Cell">The variable.</param>
internal sealed record CapturedValue(VariableCell Cell) : TracedValue
{
    /// <summary>The last value of the variable, through any variable it holds.</summary>
    public TracedValue Final => ValueStore.Deref(this);
}

/// <summary>
/// A member of an object read through a variable a delegate of a registration captures: the host runs the delegate
/// after the configuration, so the member is read in the state the configuration leaves the object in (ПР-7).
/// </summary>
/// <param name="Owner">The captured variable, or a member read through it.</param>
/// <param name="Member">The member.</param>
internal sealed record DeferredMemberValue(TracedValue Owner, string Member) : TracedValue
{
    /// <summary>Equal by the members read and the root, compared without recursion and within a bound (Н1).</summary>
    public bool Equals(DeferredMemberValue? other) => other is not null && ValueStore.PathEquals(this, other);

    /// <inheritdoc/>
    public override int GetHashCode() => ValueStore.PathHash(this);
}

/// <summary>
/// A member read through a captured variable, taken at a call in a delegate and frozen by a write the delegate makes after
/// the call: <paramref name="Value"/>, the member before that write, as the configuration leaves it. It holds only while
/// <paramref name="Path"/> leads to <paramref name="Object"/>, the object the write was made in: the delegate runs after
/// the configuration (ПР-7), and a variable on the path may hold another object by then — then the value is not computed
/// at <paramref name="Place"/>, the write that froze it.
/// </summary>
/// <param name="Path">The read the call took.</param>
/// <param name="Object">The object the path led to at the write.</param>
/// <param name="Value">The member before the write, as the configuration leaves it.</param>
/// <param name="Place">The write that froze it.</param>
internal sealed record FrozenMemberValue(DeferredMemberValue Path, TrackedObject Object, TracedValue Value, SyntaxNode Place) : TracedValue
{
    /// <summary>Equal by the path, the object, the value and the place, compared without recursion and within a bound (Н1).</summary>
    public bool Equals(FrozenMemberValue? other) => other is not null && ValueStore.PathEquals(this, other);

    /// <inheritdoc/>
    public override int GetHashCode() => ValueStore.PathHash(this);
}

/// <summary>A local variable a delegate captures: its value follows every write until the configuration ends.</summary>
internal sealed class VariableCell(TracedValue value)
{
    /// <summary>The latest value written to the variable before the end of the configuration.</summary>
    public TracedValue Value { get; set; } = value;

    /// <summary>The key of the variable in the frame that declares it: its symbol, or its name when it does not bind.</summary>
    public object? Key { get; init; }

    /// <summary>
    /// For the value an argument passes at a call in a delegate (ПР-7): the delegate, whose writes after the call
    /// this cell does not take; <see langword="null"/> for the variable itself.
    /// </summary>
    public AnonymousFunctionExpressionSyntax? Owner { get; init; }
}

/// <summary>
/// The state of a <see cref="TrackedObject"/> at one moment: the value of each member written, in the order of the
/// first write; the entries of a dictionary; and, when the object went to code the tool does not read, where —
/// every member not written after that is unknown. A state is never changed: a write makes a new one. Two states
/// are equal when they hold the same values written at the same places.
/// </summary>
internal sealed class ObjectState
{
    /// <summary>The state of an object whose creation sets nothing.</summary>
    public static ObjectState Empty { get; } = new([], [], null, null);

    private ObjectState(
        ImmutableList<ObjectMember> members, ImmutableList<ObjectEntry> entries, FailedValue? failure, FailedValue? entriesFailure)
    {
        Members = members;
        Entries = entries;
        Failure = failure;
        EntriesFailure = entriesFailure;
    }

    /// <summary>The members written, in the order of their first write, each with its latest value and the place of that write.</summary>
    public ImmutableList<ObjectMember> Members { get; }

    /// <summary>The entries of a dictionary, in the order of their first write.</summary>
    public ImmutableList<ObjectEntry> Entries { get; }

    /// <summary>Where the object went to code the tool does not read: every member not written since is unknown.</summary>
    public FailedValue? Failure { get; }

    /// <summary>Where the entries stopped being known: a change of the dictionary the tool does not follow.</summary>
    public FailedValue? EntriesFailure { get; }

    /// <summary>Whether <paramref name="obj"/> is a state with the same members, entries and failures, in the same order.</summary>
    public override bool Equals(object? obj) =>
        obj is ObjectState other
        && (ReferenceEquals(this, other)
            || Members.SequenceEqual(other.Members) && Entries.SequenceEqual(other.Entries)
               && Equals(Failure, other.Failure) && Equals(EntriesFailure, other.EntriesFailure));

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var member in Members)
            hash.Add(member);
        foreach (var entry in Entries)
            hash.Add(entry);
        hash.Add(Failure);
        hash.Add(EntriesFailure);
        return hash.ToHashCode();
    }

    /// <summary>The value of the member <paramref name="name"/>, or <see langword="null"/> when it was not written.</summary>
    public ObjectMember? Member(string name) => Members.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.Ordinal));

    /// <summary>This state with <paramref name="name"/> set to <paramref name="value"/> by <paramref name="place"/>.</summary>
    public ObjectState With(string name, TracedValue value, SyntaxNode place, ExpressionSyntax written)
    {
        var member = new ObjectMember(name, value, place, written);
        var index = Members.FindIndex(m => string.Equals(m.Name, name, StringComparison.Ordinal));
        return new ObjectState(index < 0 ? Members.Add(member) : Members.SetItem(index, member), Entries, Failure, EntriesFailure);
    }

    /// <summary>This state with <paramref name="entry"/>: it replaces the entry of the same constant key, if any.</summary>
    public ObjectState WithEntry(ObjectEntry entry)
    {
        var index = entry.KeyText == null ? -1 : Entries.FindIndex(e => string.Equals(e.KeyText, entry.KeyText, StringComparison.Ordinal));
        return new ObjectState(Members, index < 0 ? Entries.Add(entry) : Entries.SetItem(index, entry), Failure, EntriesFailure);
    }

    /// <summary>This state with its entries unknown from <paramref name="failure"/>.</summary>
    public ObjectState WithEntriesFailed(FailedValue failure) => new(Members, [], Failure, failure);

    /// <summary>The state after the object went to code the tool does not read at <paramref name="failure"/>: nothing written so far is known.</summary>
    public ObjectState Escaped(FailedValue failure) => new([], [], failure, failure);

    /// <summary>This state with every value of its members and entries passed through <paramref name="map"/>.</summary>
    public ObjectState Map(Func<TracedValue, TracedValue> map) => new(
        [.. Members.Select(m => m with { Value = map(m.Value) })],
        [.. Entries.Select(e => e with { Key = map(e.Key), Value = map(e.Value) })],
        Failure, EntriesFailure);

    /// <summary>
    /// The state after code that may or may not have run changed this one into <paramref name="after"/> (ПР-3):
    /// a member it wrote is unknown at its write, the entries it changed are unknown, an escape stays.
    /// </summary>
    public ObjectState Conditionally(ObjectState after)
    {
        if (ReferenceEquals(this, after))
            return this;
        var members = after.Members.Select(m => Member(m.Name) is { } before && Equals(before.Value, m.Value)
            ? m
            : m with { Value = new FailedValue(m.Place, ValueFailureKind.ConditionalWrite) }).ToImmutableList();
        // A member written before and not after an escape inside the condition: it may be what it was or unknown.
        if (after.Failure != null && Failure == null)
            members = [];
        // An entry of a constant key the condition wrote is unknown at its write; one of a key that is not known may be
        // any entry: the entries are unknown from it.
        var entriesFailure = after.EntriesFailure;
        var entries = new List<ObjectEntry>();
        foreach (var entry in entriesFailure == null ? after.Entries : [])
        {
            if (Entries.Contains(entry))
                entries.Add(entry);
            else if (entry.KeyText != null)
                entries.Add(entry with { Value = new FailedValue(entry.Place, ValueFailureKind.ConditionalWrite) });
            else
            {
                entriesFailure = new FailedValue(entry.Place, ValueFailureKind.ConditionalWrite);
                break;
            }
        }
        return new ObjectState(members, entriesFailure == null ? [.. entries] : [], after.Failure ?? Failure, entriesFailure);
    }
}

/// <summary>A member of a tracked object and the write that gave it its value.</summary>
/// <param name="Name">The member.</param>
/// <param name="Value">Its value.</param>
/// <param name="Place">The write: the assignment, in an initializer or a statement.</param>
/// <param name="Written">The expression of the value as written at the write.</param>
internal sealed record ObjectMember(string Name, TracedValue Value, SyntaxNode Place, ExpressionSyntax Written);

/// <summary>An entry of a tracked dictionary and the write that gave it.</summary>
/// <param name="Key">The key.</param>
/// <param name="Value">The value.</param>
/// <param name="Place">The write: the indexed assignment, the <c>Add</c> call, the entry of the initializer.</param>
/// <param name="KeyWritten">The key as written.</param>
/// <param name="Written">The value as written.</param>
/// <param name="KeyText">The key when it is a constant string: a later entry of the same key replaces this one.</param>
internal sealed record ObjectEntry(TracedValue Key, TracedValue Value, SyntaxNode Place, ExpressionSyntax KeyWritten, ExpressionSyntax Written, string? KeyText = null);

/// <summary>
/// An object of the document metadata created straight in the walk — an <c>OpenApiInfo</c>, a security scheme,
/// their nested objects, a dictionary of scopes (US-5). A registration that receives it keeps this object: its
/// members are read in their state at the end of the configuration (ПР-7). A variable that names it, an alias,
/// a parameter of a method of the project are the same object.
/// </summary>
internal sealed class TrackedObject(BaseObjectCreationExpressionSyntax? creation)
{
    /// <summary>The creation, or <see langword="null"/> for an object the tool knows the type holds without one.</summary>
    public BaseObjectCreationExpressionSyntax? Creation { get; } = creation;

    /// <summary>The order of its creation in the walk: an object created later has a greater one.</summary>
    public long Serial { get; init; }

    /// <summary>The current state. A write replaces it; a state already read stays as it was.</summary>
    public ObjectState State { get; set; } = ObjectState.Empty;

    /// <summary>
    /// Where the object went where the walk does not follow it (US-5 «уход»), or <see langword="null"/>: from there to the
    /// end of the extraction nothing of it is known, and no later write makes it known again.
    /// </summary>
    public FailedValue? Gone { get; private set; }

    /// <summary>The object goes where the walk does not follow it at <paramref name="failure"/>: the first such place stays.</summary>
    public void Escape(FailedValue failure)
    {
        Gone ??= failure;
        State = ObjectState.Empty.Escaped(Gone);
    }

    /// <summary>The members a write through a path refused when the walk ended (Н7), with the refusal.</summary>
    private Dictionary<string, FailedValue>? _refusedMembers;

    /// <summary>The refusal of every member: the object went to code the tool does not read through a path that led elsewhere (Н7).</summary>
    private FailedValue? _refused;

    /// <summary>The write of <paramref name="member"/> a delegate made through a path is refused (Н7): a value read of it is not computed.</summary>
    public void Refuse(string member, FailedValue failure) => (_refusedMembers ??= new(StringComparer.Ordinal)).TryAdd(member, failure);

    /// <summary>Every member is refused (Н7): the object went where the walk does not follow it.</summary>
    public void RefuseAll(FailedValue failure) => _refused ??= failure;

    /// <summary>The refusal of <paramref name="member"/>, or <see langword="null"/>.</summary>
    public FailedValue? RefusalOf(string member) => _refused ?? _refusedMembers?.GetValueOrDefault(member);
}

/// <summary>The rules of the values the walk follows (US-5), shared by the walk and the readers.</summary>
internal static class ValueStore
{
    /// <summary>The names of the types whose objects the walk follows: the document metadata and the security schemes.</summary>
    private static readonly HashSet<string> TrackedTypes = new(StringComparer.Ordinal)
    {
        "OpenApiInfo", "OpenApiContact", "OpenApiLicense", "OpenApiExternalDocs",
        "OpenApiSecurityScheme", "OpenApiOAuthFlows", "OpenApiOAuthFlow", "Dictionary",
    };

    /// <summary>
    /// Whether the walk follows the object <paramref name="creation"/> creates: its type, bound or as written, is
    /// one of the document metadata, or it is a target-typed <c>new()</c> with an initializer (whose type is
    /// the member or the parameter it is given to).
    /// </summary>
    public static bool IsTracked(BaseObjectCreationExpressionSyntax creation, INamedTypeSymbol? type)
    {
        if (type is { TypeKind: not TypeKind.Error })
            return TrackedTypes.Contains(type.Name);
        return creation switch
        {
            ObjectCreationExpressionSyntax explicitCreation => TrackedTypes.Contains(TypeSyntaxHelper.GetUnqualifiedTypeName(explicitCreation.Type)),
            _ => creation.Initializer != null,
        };
    }

    /// <summary>Whether <paramref name="type"/> is one whose values the walk follows when a variable of it is assigned.</summary>
    public static bool IsTrackedType(ITypeSymbol? type) => type is INamedTypeSymbol { TypeKind: not TypeKind.Error } named && TrackedTypes.Contains(named.Name);

    /// <summary>Whether <paramref name="value"/> is one the store computes (an expression, an object, a failure, a captured variable).</summary>
    public static bool IsStored(TracedValue? value) => value is ExpressionValue or ReferenceValue or FailedValue or CapturedValue or DeferredMemberValue or FrozenMemberValue;

    /// <summary>
    /// <paramref name="value"/> through the captured variables it names, their last value, and the members read
    /// through them, in the state the object is in.
    /// </summary>
    public static TracedValue Deref(TracedValue value) => Deref(value, out _);

    /// <summary>
    /// <see cref="Deref(TracedValue)"/>, and whether the resolution stopped short of the value — at a cycle, or past its
    /// steps (<paramref name="broken"/>): the value is then not computed, whatever the way leads to (Н10).
    /// </summary>
    public static TracedValue Deref(TracedValue value, out bool broken)
    {
        var steps = 0;
        broken = false;
        return Resolve(value, ref steps, ref broken, [], null);
    }

    /// <summary>The most pairs of nodes one comparison of two values walks (ИНВ-5, Н1): past it, they are not equal.</summary>
    private const int EqualityBudget = 1024;

    /// <summary>The most nodes of a value its hash reads, along the owner of a member and the value of a frozen member (Н1).</summary>
    private const int HashDepth = 8;

    /// <summary>The deepest value a frozen member holds (ИНВ-5, Н1): a deeper one is a value not computed at its write.</summary>
    private const int MaxNesting = 64;

    /// <summary>The most nodes the measure of the nesting of one value visits (Н1).</summary>
    private const int NestingBudget = 1024;

    /// <summary>
    /// Whether two values read through members are equal: the same members, the same objects and places, and leaves that
    /// are equal. The comparison goes over a stack of its own, not the call stack, and walks at most
    /// <see cref="EqualityBudget"/> pairs: past it, the values are not equal — every user of the equality takes
    /// «not equal» as the way that keeps nothing (a walk anew, a cell anew, a member written), never a wrong value (Н1).
    /// </summary>
    internal static bool PathEquals(TracedValue left, TracedValue right)
    {
        var pending = new Stack<(TracedValue Left, TracedValue Right)>();
        pending.Push((left, right));
        var pairs = 0;
        while (pending.TryPop(out var pair))
        {
            var (a, b) = pair;
            if (ReferenceEquals(a, b))
                continue;
            if (++pairs > EqualityBudget)
                return false;
            switch (a)
            {
                case DeferredMemberValue deferred:
                    if (b is not DeferredMemberValue otherDeferred || !string.Equals(deferred.Member, otherDeferred.Member, StringComparison.Ordinal))
                        return false;
                    pending.Push((deferred.Owner, otherDeferred.Owner));
                    break;
                case FrozenMemberValue frozen:
                    if (b is not FrozenMemberValue otherFrozen || !ReferenceEquals(frozen.Object, otherFrozen.Object) || !Equals(frozen.Place, otherFrozen.Place))
                        return false;
                    pending.Push((frozen.Path, otherFrozen.Path));
                    pending.Push((frozen.Value, otherFrozen.Value));
                    break;
                default:
                    // A leaf: it holds no value read through a member, so its own equality does not come back here deeper.
                    if (b is DeferredMemberValue or FrozenMemberValue || !a.Equals(b))
                        return false;
                    break;
            }
        }
        return true;
    }

    /// <summary>
    /// The hash of a value read through members: of its first <see cref="HashDepth"/> nodes along the owner of each
    /// member and the value of each frozen member. Equal values have equal first nodes, so equal hashes (Н1).
    /// </summary>
    internal static int PathHash(TracedValue value)
    {
        var hash = new HashCode();
        for (var depth = 0; depth < HashDepth; depth++)
        {
            switch (value)
            {
                case DeferredMemberValue deferred:
                    hash.Add(1);
                    hash.Add(deferred.Member, StringComparer.Ordinal);
                    value = deferred.Owner;
                    continue;
                case FrozenMemberValue frozen:
                    hash.Add(2);
                    hash.Add(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(frozen.Object));
                    hash.Add(frozen.Place);
                    value = frozen.Value;
                    continue;
                default:
                    hash.Add(value);
                    return hash.ToHashCode();
            }
        }
        return hash.ToHashCode();
    }

    /// <summary>
    /// A frozen member: <paramref name="value"/> before the write at <paramref name="place"/> while
    /// <paramref name="path"/> leads to <paramref name="tracked"/> — or, when that value is nested deeper than
    /// <see cref="MaxNesting"/>, a value not computed at the write (ИНВ-5, Н1): a chain of calls each freezing the
    /// value of the one before does not make a value of a depth the input sets.
    /// </summary>
    internal static TracedValue Frozen(DeferredMemberValue path, TrackedObject tracked, TracedValue value, SyntaxNode place) =>
        NestedDeeper(value) || NestedDeeper(path)
            ? new FailedValue(place, ValueFailureKind.NotStraight)
            : new FrozenMemberValue(path, tracked, value, place);

    /// <summary>Whether <paramref name="value"/> nests values read through members deeper than <see cref="MaxNesting"/>, or too many to measure.</summary>
    private static bool NestedDeeper(TracedValue value)
    {
        var seen = new HashSet<TracedValue>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<(TracedValue Value, int Depth)>();
        pending.Push((value, 0));
        while (pending.TryPop(out var item))
        {
            if (item.Depth > MaxNesting || seen.Count >= NestingBudget)
                return true;
            if (!seen.Add(item.Value))
                continue;
            switch (item.Value)
            {
                case DeferredMemberValue deferred:
                    pending.Push((deferred.Owner, item.Depth + 1));
                    break;
                case FrozenMemberValue frozen:
                    pending.Push((frozen.Path, item.Depth + 1));
                    pending.Push((frozen.Value, item.Depth + 1));
                    break;
            }
        }
        return false;
    }

    /// <summary>The most steps the resolution of one value takes, its owners included (ИНВ-5, Л1).</summary>
    private const int ResolveBudget = 256;

    /// <summary>
    /// The resolution of <paramref name="value"/> with the steps of the whole resolution it is part of and the nodes on
    /// its way — the cells, the frozen members, the members of objects — in <paramref name="path"/>. A node met again on
    /// the way is a cycle, and the steps run out only on a graph as large: either gives a value not computed at the last
    /// place on the way (<paramref name="place"/>), never a deeper recursion (Л1).
    /// </summary>
    private static TracedValue Resolve(TracedValue value, ref int steps, ref bool broken, List<object> path, SyntaxNode? place)
    {
        var start = path.Count;
        try
        {
            while (true)
            {
                if (++steps > ResolveBudget)
                    return Broken(ref broken, place);
                switch (value)
                {
                    case CapturedValue captured:
                        if (path.Contains(captured.Cell))
                            return Broken(ref broken, place);
                        path.Add(captured.Cell);
                        value = captured.Cell.Value;
                        continue;

                    case DeferredMemberValue deferred:
                    {
                        var owner = Resolve(deferred.Owner, ref steps, ref broken, path, place);
                        if (broken)
                            return owner;
                        if (owner is not ReferenceValue { Object: var tracked })
                            return TracedValue.Unknown;
                        var at = (tracked, deferred.Member);
                        if (path.Contains(at))
                            return Broken(ref broken, place);
                        path.Add(at);
                        var member = tracked.State.Member(deferred.Member);
                        place = member?.Place ?? place;
                        value = member?.Value ?? (TracedValue?)tracked.State.Failure ?? TracedValue.Unknown;
                        continue;
                    }

                    case FrozenMemberValue frozen:
                    {
                        // By identity: a frozen value is never changed, so a cycle through it passes a cell or an object (Н1).
                        if (path.Exists(p => ReferenceEquals(p, frozen)))
                            return Broken(ref broken, place);
                        path.Add(frozen);
                        place = frozen.Place;
                        var owner = Resolve(frozen.Path.Owner, ref steps, ref broken, path, place);
                        if (broken)
                            return owner;
                        // A value of a write through a path the end of the walk refused is not computed (Н7).
                        value = owner is ReferenceValue { Object: var tracked } && ReferenceEquals(tracked, frozen.Object)
                            ? frozen.Object.RefusalOf(frozen.Path.Member) ?? frozen.Value
                            : new FailedValue(frozen.Place, ValueFailureKind.NotStraight);
                        continue;
                    }

                    default:
                        return value;
                }
            }
        }
        finally
        {
            path.RemoveRange(start, path.Count - start);
        }
    }

    private static TracedValue Broken(ref bool broken, SyntaxNode? place)
    {
        broken = true;
        return place == null ? TracedValue.Unknown : new FailedValue(place, ValueFailureKind.NotStraight);
    }

    /// <summary>
    /// The objects <paramref name="values"/> reach through their members and the keys and values of their entries, each
    /// once, in a fixed order (Н6).
    /// </summary>
    public static IEnumerable<TrackedObject> Reached(IEnumerable<TracedValue> values)
    {
        var seen = new HashSet<TrackedObject>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<TracedValue>(values.Reverse());
        while (pending.Count > 0)
        {
            if (Deref(pending.Pop()) is not ReferenceValue { Object: var tracked } || !seen.Add(tracked))
                continue;
            yield return tracked;
            foreach (var member in tracked.State.Members.Reverse())
                pending.Push(member.Value);
            foreach (var entry in tracked.State.Entries.Reverse())
            {
                pending.Push(entry.Value);
                pending.Push(entry.Key);
            }
        }
    }
}
