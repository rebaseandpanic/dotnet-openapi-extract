using System.Collections.Immutable;
using DotNetOpenApiExtract.Core.Diagnostics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DotNetOpenApiExtract.Core.SourceAnalysis.Configuration;

/// <summary>
/// The one emitter of the warnings of ПР-9: the unit, the decisive link and the priority of one reason.
/// It turns the trace into the warnings the build delivers, one per unit.
/// </summary>
/// <remarks>
/// <para>
/// The decisive link of an action is the link of its path with the reason of the highest priority — an
/// inactive <c>#if</c> branch (given by another reader), then a condition, then binding, then every other
/// link of ПР-2, ПР-4, ПР-5 and ПР-7 — and among equals the first from the entry point (an outer condition
/// before a nested one, a link of the path before the removal or the read that affects it from outside).
/// </para>
/// <para>
/// A unit is the decisive node and the area of the action (for <c>ApiExplorerOptions</c>, the field): the
/// actions with one key give one warning naming all their calls, one action counts in one unit only. One
/// link that stops actions of two areas gives two warnings at one place. The message names the kind of
/// the decisive node and its <c>file:line:column</c>, so the warnings of two units never read the same and
/// the build's bag, which delivers equal warnings once, keeps each; the <c>SourceLocation</c> stays
/// <c>file:line</c>.
/// </para>
/// <para>
/// An action whose decisive reason is binding gives no warning of its own: its name goes to the one
/// <c>source.references-incomplete</c> of the extraction, which is given whenever an input of binding is
/// established, even when no action is left unproved.
/// </para>
/// </remarks>
internal static class ConfigurationDiagnostics
{
    /// <summary>The warnings of the configuration of <paramref name="context"/>, in a fixed order, for the build to deliver.</summary>
    public static IReadOnlyList<ExtractionDiagnostic> Of(SourceAnalysisContext context)
    {
        if (!context.IsAvailable)
            return [];

        // The slot of US-7, first by priority: a call in an inactive branch of #if is not in the compiled
        // tree, so the walk never meets it and it has no other warning.
        var inactive = InactiveBranchDiagnostics(context);

        var trace = context.Trace;
        var collector = new Collector(trace);
        var contributions = collector.Visit(trace.Root, prefix: null, After.None);

        var units = new Dictionary<UnitKey, Unit>();
        var bindingNames = new List<string>();
        foreach (var contribution in contributions.OrderBy(c => c.Order))
        {
            if (contribution.Key == null)
            {
                if (!bindingNames.Contains(contribution.Name, StringComparer.Ordinal))
                    bindingNames.Add(contribution.Name);
                continue;
            }

            if (!units.TryGetValue(contribution.Key, out var unit))
                units[contribution.Key] = unit = new Unit(contribution.Key, contribution.Link, contribution.Field);
            if (!unit.Names.Contains(contribution.Name, StringComparer.Ordinal))
                unit.Names.Add(contribution.Name);
            if (contribution.Setting is { } setting)
                unit.Settings.Add(setting);
        }

        var diagnostics = units.Values
            .OrderBy(u => u.Key.Place.SyntaxTree.FilePath, StringComparer.Ordinal)
            .ThenBy(u => u.Key.Place.SpanStart)
            .ThenBy(u => u.Key.Feature, StringComparer.Ordinal)
            .ThenBy(u => u.Key.Field, StringComparer.Ordinal)
            .Select(u => Diagnostic(u, context))
            .ToList();
        diagnostics.InsertRange(0, inactive);

        if (ReferencesIncomplete(context, trace, bindingNames) is { } aggregate)
            diagnostics.Add(aggregate);
        return diagnostics;
    }

    // =========================================================================
    // Units
    // =========================================================================

    /// <summary>The key of a unit: the decisive node, the area, the field of <c>ApiExplorerOptions</c>.</summary>
    private sealed record UnitKey(SyntaxNode Place, string? Feature, string? Field);

    private sealed class Unit(UnitKey key, ConfigurationLink link, string? field)
    {
        public UnitKey Key { get; } = key;

        public ConfigurationLink Link { get; } = link;

        public string? Field { get; } = field;

        public List<string> Names { get; } = [];

        /// <summary>The settings (JSON members) the actions of the unit write.</summary>
        public HashSet<string> Settings { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>
    /// What one action gives: its unit (<see langword="null"/> for the aggregate of binding), the decisive
    /// link, its name and its order in the trace.
    /// </summary>
    private sealed record Contribution(UnitKey? Key, ConfigurationLink Link, string Name, string? Field, (string File, int Position) Order, string? Setting = null);

    /// <summary>The first removal of each options type after a body, from its callers.</summary>
    private sealed class After
    {
        public static After None { get; } = new(ImmutableDictionary<OptionsKind, ConfigurationLink>.Empty);

        private After(ImmutableDictionary<OptionsKind, ConfigurationLink> removals) => Removals = removals;

        public ImmutableDictionary<OptionsKind, ConfigurationLink> Removals { get; }

        public static After Of(IEnumerable<KeyValuePair<OptionsKind, ConfigurationLink>> removals) =>
            new(removals.ToImmutableDictionary());

        public override bool Equals(object? obj) =>
            obj is After other && Removals.Count == other.Removals.Count
            && Removals.All(r => other.Removals.TryGetValue(r.Key, out var link) && Equals(link, r.Value));

        public override int GetHashCode()
        {
            var hash = 0;
            foreach (var (kind, link) in Removals)
                hash ^= HashCode.Combine(kind, link);
            return hash;
        }
    }

    /// <summary>
    /// Folds the trace into contributions without expanding it: a body replayed at many calls is visited
    /// once per prefix (the decisive link of the path before it) and per later removals; equal
    /// contributions merge, so a call graph that repeats a body many times costs one visit per key.
    /// </summary>
    private sealed class Collector(ConfigurationTrace trace)
    {
        private readonly Dictionary<(TracedBody, ConfigurationLink?, After), HashSet<Contribution>> _visited =
            new(new VisitKeyComparer());

        public HashSet<Contribution> Visit(TracedBody body, ConfigurationLink? prefix, After after)
        {
            var relevant = After.Of(after.Removals.Where(r => body.OptionsKinds.Contains(r.Key)));
            var key = (body, prefix, relevant);
            if (_visited.TryGetValue(key, out var known))
                return known;

            var contributions = new HashSet<Contribution>();
            for (var i = 0; i < body.Entries.Count; i++)
            {
                var index = i;
                ConfigurationLink? RemovalAfter(OptionsKind kind) =>
                    trace.RemovalAfter(body, index, kind) ?? relevant.Removals.GetValueOrDefault(kind);

                switch (body.Entries[i])
                {
                    case ActionEntry { Action: { Kind: not ActionKind.Filter } action }:
                    {
                        var decisive = LinkProof.Better(prefix, LinkProof.Decisive(action.Links));
                        if (action.Options is { } options)
                        {
                            decisive = LinkProof.Better(decisive, RemovalAfter(options.Kind));
                            decisive = LinkProof.Better(decisive, trace.EarlyReadOf(action));
                        }
                        if (decisive != null)
                        {
                            foreach (var contribution in Contribute(action, decisive))
                                contributions.Add(contribution);
                        }
                        break;
                    }

                    case CallEntry call:
                    {
                        var inner = LinkProof.Better(prefix, LinkProof.Decisive(call.Links));
                        var later = call.Body.OptionsKinds
                            .Select(kind => (Kind: kind, Link: RemovalAfter(kind)))
                            .Where(r => r.Link != null)
                            .Select(r => new KeyValuePair<OptionsKind, ConfigurationLink>(r.Kind, r.Link!));
                        contributions.UnionWith(Visit(call.Body, inner, After.Of(later)));
                        break;
                    }
                }
            }

            _visited[key] = contributions;
            return contributions;
        }

        private static IEnumerable<Contribution> Contribute(ConfigurationAction action, ConfigurationLink decisive)
        {
            var order = (action.Node.SyntaxTree.FilePath, action.Node.SpanStart);

            // Binding first, for every area: the name of the configuration call goes to the aggregate — for a
            // field of ApiExplorerOptions, the registration it is set in.
            if (decisive.Failure == LinkReason.Binding)
            {
                var name = action.Field != null && action.Options?.Registration is InvocationExpressionSyntax registration
                    ? ConfigurationSurface.MethodName(registration.Expression) ?? action.Name
                    : action.Name;
                yield return new Contribution(null, decisive, name, null, order);
                yield break;
            }

            if (action.Field is { } field && action.Areas is [ConfigurationArea.Paths])
            {
                // ApiExplorerOptions keep their unit: the field, at its assignment — at the read for an early read, and at
                // the call for a call past the walk's bound, whose registration, removal and read are one unit (Н5).
                var place = decisive.Kind == LinkKind.Read || decisive.Failure == LinkReason.Repetition ? decisive.Node : action.Node;
                yield return new Contribution(new UnitKey(place, Feature(ConfigurationArea.Paths), field), decisive, field, field, order);
                yield break;
            }

            if (action.Areas.Count == 0)
            {
                yield return new Contribution(new UnitKey(decisive.Node, null, null), decisive, action.Name, null, order);
                yield break;
            }

            // A registration whose writes are not seen may set any setting of its area: for JSON, the naming
            // policy among them (US-4), so its warning names --naming-policy.
            foreach (var area in action.Areas)
            {
                var setting = action.Field ?? (action.Kind == ActionKind.Registration && area == ConfigurationArea.Json ? "PropertyNamingPolicy" : null);
                yield return new Contribution(new UnitKey(decisive.Node, Feature(area), null), decisive, action.Name, null, order, setting);
            }
        }

        private sealed class VisitKeyComparer : IEqualityComparer<(TracedBody, ConfigurationLink?, After)>
        {
            public bool Equals((TracedBody, ConfigurationLink?, After) x, (TracedBody, ConfigurationLink?, After) y) =>
                ReferenceEquals(x.Item1, y.Item1) && Equals(x.Item2, y.Item2) && x.Item3.Equals(y.Item3);

            public int GetHashCode((TracedBody, ConfigurationLink?, After) obj) =>
                HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj.Item1), obj.Item2, obj.Item3);
        }
    }

    // =========================================================================
    // US-7: inactive branches of #if
    // =========================================================================

    /// <summary>
    /// The warnings of US-7: with the symbols of the build known, one <c>source.inactive-preprocessor-branch</c>
    /// per configuration call in an inactive branch, at the name of the call, with its name and its area; with
    /// them unknown, one <c>source.preprocessor-symbols-unknown</c> when the configuration may depend on the
    /// directives (<see cref="InactiveBranchScan.MayDependOnSymbols"/>).
    /// </summary>
    private static IReadOnlyList<ExtractionDiagnostic> InactiveBranchDiagnostics(SourceAnalysisContext context)
    {
        var scan = context.InactiveBranches;
        if (!scan.SymbolsKnown)
        {
            return scan.MayDependOnSymbols
                ?
                [
                    new ExtractionDiagnostic
                    {
                        Code    = ExtractionDiagnosticCodes.SourcePreprocessorSymbolsUnknown,
                        Message = "The PDB of the assembly does not record the preprocessor symbols it was built with (no readable Compilation " +
                                  "Options record), and the configuration may depend on #if directives: the sources are read without symbols, " +
                                  "so a branch the build took may be left out and a branch it left out may be read. Keep the application's PDB " +
                                  "next to its assembly, or write the configuration outside #if.",
                    },
                ]
                : [];
        }

        var symbols = context.BuildRecord?.PreprocessorSymbols is { Count: > 0 } defined ? string.Join(", ", defined) : "none";
        var root = context.CompilationResult?.SourceRoot;
        return scan.Calls
            .OrderBy(c => c.Tree.FilePath, StringComparer.Ordinal)
            .ThenBy(c => c.Position)
            .Select(call =>
            {
                var line = call.Tree.GetText().Lines.GetLinePosition(call.Position);
                var where = SourceLocations.Of(call.Tree, call.Position, root);
                // A registration of a class whose options are not known has no area.
                var feature = call.Area is { } area ? Feature(area) : null;
                var named = feature != null ? $"{call.Name} ({feature})" : call.Name;
                return new ExtractionDiagnostic
                {
                    Code           = ExtractionDiagnosticCodes.SourceInactivePreprocessorBranch,
                    Message        = $"{where}:{line.Character + 1}: {named} stands in a branch of #if that is inactive under the " +
                                     $"preprocessor symbols the assembly was built with ({symbols}), so its configuration is not in the document.",
                    SourceLocation = where,
                    Feature        = feature,
                    Subjects       = [call.Name],
                };
            })
            .ToList();
    }

    // =========================================================================
    // Warnings
    // =========================================================================

    private static string Feature(ConfigurationArea area) => area switch
    {
        ConfigurationArea.Info     => "info",
        ConfigurationArea.Security => "security",
        ConfigurationArea.Json     => "json",
        _                          => "paths",
    };

    private static ExtractionDiagnostic Diagnostic(Unit unit, SourceAnalysisContext context)
    {
        // A call is shown at its name: a call ending a fluent chain starts lines before it.
        var place = unit.Key.Place is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member } ? member.Name : unit.Key.Place;
        var where = SourceLocations.Of(place, context);
        var reason = unit.Link.Failure!.Value;

        if (unit.Field is { } field)
            return ApiExplorerDiagnostic(field, reason, where);

        var precise = $"{where}:{place.GetLocation().GetLineSpan().StartLinePosition.Character + 1}";
        var names = unit.Link.Subjects is { Count: > 0 } subjects && unit.Key.Feature == null ? subjects.ToList() : unit.Names;
        var area = unit.Key.Feature is { } feature ? $" ({feature})" : string.Empty;
        var flags = Flags(unit);
        var remedy = flags.Count > 0
            ? $"write the configuration so it runs at every start, or set the values with {string.Join(", ", flags)}."
            : "write the configuration so it runs at every start.";
        return new ExtractionDiagnostic
        {
            Code           = ExtractionDiagnosticCodes.DocumentConfigurationNotApplied,
            Message        = $"{precise}: {KindText(unit.Link)} {ReasonText(reason)}, so the configuration it leads to — {string.Join(", ", names)}{area} — " +
                             $"is not applied to the document. The tool does not run the code: {remedy}",
            SourceLocation = where,
            Feature        = unit.Key.Feature,
            Subjects       = [ReasonToken(reason), .. names],
        };
    }

    /// <summary>
    /// The warning of a consumer whose result depends on the order of every run of its actions (the
    /// converters of a JSON context, the global security requirements), given when an action of it runs more
    /// times than the bodies of the trace hold entries (<see cref="ActionRunsFold.InExecutionOrder"/>): the
    /// exact order is not unfolded and the result of the area is left out — <paramref name="what"/> says
    /// which. <c>Feature</c> is the area; <c>Subjects</c>: <c>repetition</c>, then the configuration call.
    /// The place is the call from which the number of runs exceeds that size.
    /// </summary>
    public static ExtractionDiagnostic Repetition(ExecutionOrder order, string feature, string what, SourceAnalysisContext context)
    {
        var action = order.Exceeded!.Action;
        var node = order.Place ?? action.Node;
        var place = node is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member } ? member.Name : node;
        var where = SourceLocations.Of(place, context);
        var precise = $"{where}:{place.GetLocation().GetLineSpan().StartLinePosition.Character + 1}";
        return new ExtractionDiagnostic
        {
            Code           = ExtractionDiagnosticCodes.DocumentConfigurationNotApplied,
            Message        = $"{precise}: the call repeats {action.Name} ({feature}) more times than the configuration the tool reads holds " +
                             $"entries, so the exact order of its runs is not followed and {what}. The tool does not run the code: " +
                             "write the configuration without repeating it through nested calls.",
            SourceLocation = where,
            Feature        = feature,
            Subjects       = [RepetitionToken, action.Name],
        };
    }

    /// <summary>The first subject of the warning of <see cref="Repetition"/>.</summary>
    internal const string RepetitionToken = "repetition";

    /// <summary>The CLI options that set the values of the area of a unit, where the tool has them.</summary>
    private static IReadOnlyList<string> Flags(Unit unit) => unit.Key.Feature switch
    {
        "info" => InfoFlags,
        "json" when unit.Settings.Any(s => s.EndsWith("PropertyNamingPolicy", StringComparison.Ordinal)) => ["--naming-policy"],
        _ => [],
    };

    /// <summary>The CLI options of the document info.</summary>
    private static readonly IReadOnlyList<string> InfoFlags =
    [
        "--title", "--version", "--description", "--summary", "--contact-name", "--contact-email", "--contact-url",
        "--license-name", "--license-url", "--license-identifier", "--terms-of-service",
    ];

    /// <summary>
    /// The warning of an <c>ApiExplorerOptions</c> field: <c>api-version.setting-conditional</c> for a
    /// condition, <c>api-version.setting-not-static</c> for every other reason, with the field in
    /// <c>Subjects</c> and the flag that sets it, in the text the reader of these options gives.
    /// </summary>
    private static ExtractionDiagnostic ApiExplorerDiagnostic(string field, LinkReason reason, string where)
    {
        var flag = field == "SubstituteApiVersionInUrl" ? "--substitute-api-version-in-url" : "--api-version-format";
        var conditional = reason == LinkReason.Conditional;
        var what = conditional
            ? "is set under a condition the tool does not evaluate"
            : reason == LinkReason.EarlyRead
                ? "is read while the configuration is still running, so the value it is observed with is not known"
                : $"is set where the tool cannot prove it applies ({ReasonToken(reason)})";
        return new ExtractionDiagnostic
        {
            Code           = conditional ? ExtractionDiagnosticCodes.ApiVersionSettingConditional : ExtractionDiagnosticCodes.ApiVersionSettingNotStatic,
            Message        = $"{where}: ApiExplorerOptions.{field} {what}; the tool does not run the code and leaves it unknown. Set it with {flag}.",
            SourceLocation = where,
            Feature        = "paths",
            Subjects       = [field],
        };
    }

    /// <summary>
    /// The one <c>source.references-incomplete</c> of the extraction: given when an input of binding is
    /// established — an input of <see cref="BindingStatus"/>, or a compiler error of the binding class the
    /// walk attributed to a configuration node — even when no action is left unproved. <c>Subjects</c>: the
    /// inputs, then the names of the configuration calls not applied for that reason.
    /// </summary>
    private static ExtractionDiagnostic? ReferencesIncomplete(SourceAnalysisContext context, ConfigurationTrace trace, IReadOnlyList<string> names)
    {
        var inputs = context.Binding.Inputs.Select(i => i.Name).Distinct(StringComparer.Ordinal).ToList();
        if (inputs.Count == 0)
            inputs = [.. trace.AttributedInputs];
        if (inputs.Count == 0 && names.Count == 0)
            return null;

        var notApplied = names.Count > 0
            ? $" Not applied for that reason: {string.Join(", ", names)}."
            : " No configuration call was left unapplied for that reason.";
        return new ExtractionDiagnostic
        {
            Code     = ExtractionDiagnosticCodes.SourceReferencesIncomplete,
            Message  = $"The source compilation lacks inputs the configuration types need to bind ({string.Join(", ", inputs)}): the configuration is read by the " +
                       "names of its calls, and a call that cannot be proved to run without binding is not applied." + notApplied +
                       " Keep the application's build output (its assemblies, its PDB and obj/) next to the sources it was built from.",
            Subjects = [.. inputs, .. names],
        };
    }

    private static string KindText(ConfigurationLink link) => link.Kind switch
    {
        LinkKind.IfBranch          => "the if branch",
        LinkKind.ElseBranch        => "the else branch",
        LinkKind.CaseLabel         => "the case label",
        LinkKind.SwitchArm         => "the arm of the switch expression",
        LinkKind.ConditionalArm    => "the arm of the conditional operator",
        LinkKind.LoopBody          => "the loop body",
        LinkKind.Catch             => "the catch block",
        LinkKind.LogicalRight      => "the right operand of the logical operator",
        LinkKind.CoalesceRight     => "the right operand of ??",
        LinkKind.ConditionalAccess => "the conditional access",
        LinkKind.AfterExit         => $"the code after the conditional {ExitText(link.Node)}",
        LinkKind.ArgumentChoice    => "the argument chosen by a condition",
        LinkKind.Call              => "the call",
        LinkKind.Registration      => "the registration",
        LinkKind.Read              => "the read of the options",
        _                          => "the removal",
    };

    private static string ExitText(SyntaxNode node) => node switch
    {
        ReturnStatementSyntax   => "return",
        ThrowStatementSyntax    => "throw",
        BreakStatementSyntax    => "break",
        ContinueStatementSyntax => "continue",
        _                       => "goto",
    };

    private static string ReasonText(LinkReason reason) => reason switch
    {
        LinkReason.Conditional               => "runs only under a condition the tool does not evaluate",
        LinkReason.Binding                   => "cannot be proved without the missing inputs of binding",
        LinkReason.NotCompiled               => "leads into code that is not in the compilation of the sources",
        LinkReason.UnknownReceiver           => "is a virtual call on a receiver whose exact type is not known",
        LinkReason.AmbiguousDeclarations     => "does not bind, and not exactly one declaration of the project fits it",
        LinkReason.UnreadableDelegate        => "passes a delegate the tool does not read",
        LinkReason.StartupEnvironmentMethods => "names a startup type whose services method the host chooses by the environment",
        LinkReason.StartupByName             => "names the startup type by a string, found at run time",
        LinkReason.ForeignCollection         => "registers on a service collection that is not the host's",
        LinkReason.ForeignName               => "registers for another options name than the default one the document is built from",
        LinkReason.UnknownApplicability      => "registers on a collection or for a name the tool cannot trace to the host's options",
        LinkReason.Removed                   => "removes or replaces the registrations of these options",
        LinkReason.TryAdd                    => "registers with TryAdd, which applies only when nothing is registered yet",
        LinkReason.SectionBinding            => "binds the options to a configuration section, whose values are not static",
        LinkReason.UnreadableTransformer     => "is a form of transformer the tool does not read",
        LinkReason.UnknownBody               => "registers an options class whose running body cannot be decided without binding",
        LinkReason.Repetition                => "calls a method in more distinct states than the tool follows for one method, so this call is not read",
        _                                    => "reads the options while the configuration is still running, so the moment they are observed is not known",
    };

    /// <summary>The reason as the first subject of <c>document.configuration-not-applied</c>.</summary>
    internal static string ReasonToken(LinkReason reason) => reason switch
    {
        LinkReason.Conditional               => "conditional",
        LinkReason.Binding                   => "binding",
        LinkReason.NotCompiled               => "not-compiled",
        LinkReason.UnknownReceiver           => "unknown-receiver",
        LinkReason.AmbiguousDeclarations     => "ambiguous-declarations",
        LinkReason.UnreadableDelegate        => "unreadable-delegate",
        LinkReason.StartupEnvironmentMethods => "environment-methods",
        LinkReason.StartupByName             => "startup-by-name",
        LinkReason.ForeignCollection         => "foreign-collection",
        LinkReason.ForeignName               => "foreign-name",
        LinkReason.UnknownApplicability      => "unknown-applicability",
        LinkReason.Removed                   => "removed",
        LinkReason.TryAdd                    => "try-add",
        LinkReason.SectionBinding            => "section-binding",
        LinkReason.UnreadableTransformer     => "unreadable-transformer",
        LinkReason.UnknownBody               => "unknown-body",
        LinkReason.Repetition                => RepetitionToken,
        _                                    => "early-read",
    };
}
