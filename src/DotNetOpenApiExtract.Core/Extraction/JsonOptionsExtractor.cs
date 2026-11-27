using DotNetOpenApiExtract.Core.Diagnostics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using DotNetOpenApiExtract.Core.SourceAnalysis;
using DotNetOpenApiExtract.Core.SourceAnalysis.Configuration;
using static DotNetOpenApiExtract.Core.SourceAnalysis.TypeSyntaxHelper;

namespace DotNetOpenApiExtract.Core.Extraction;

/// <summary>
/// JSON serializer options detected for one serialization context of ASP.NET Core.
/// </summary>
/// <remarks>
/// Every property is <see langword="null"/> (or empty) when the source does not set it; the
/// caller then applies the ASP.NET Core default (<c>JsonSerializerDefaults.Web</c>:
/// camelCase names, nothing ignored, strict numbers, no extra converters).
/// </remarks>
public sealed class JsonContextOptions
{
    /// <summary>The property naming policy, if detected.</summary>
    public JsonNamingPolicy? PropertyNamingPolicy { get; init; }

    /// <summary>The dictionary key policy, if detected.</summary>
    public JsonNamingPolicy? DictionaryKeyPolicy { get; init; }

    /// <summary>The default ignore condition, if detected.</summary>
    public JsonIgnoreCondition? DefaultIgnoreCondition { get; init; }

    /// <summary>The number handling flags, if detected.</summary>
    public JsonNumberHandling? NumberHandling { get; init; }

    /// <summary>
    /// Converter type names (short or fully qualified) collected from
    /// <c>Converters.Add(new XxxConverter())</c> calls, in source order.
    /// </summary>
    public IReadOnlyList<string> GlobalConverterTypeNames { get; init; } = [];

    /// <summary>
    /// The enum naming policy passed to each converter of <see cref="GlobalConverterTypeNames"/>, by
    /// position: System.Text.Json's <c>new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)</c>
    /// (also the generic form), Newtonsoft's <c>new StringEnumConverter(camelCaseText: true)</c> or a
    /// <c>NamingStrategy</c> (<c>CamelCaseNamingStrategy</c>, <c>SnakeCaseNamingStrategy</c>,
    /// <c>KebabCaseNamingStrategy</c>). <see langword="null"/> when none is passed or it is not
    /// recognised (that gives a warning).
    /// </summary>
    public IReadOnlyList<EnumConverterNaming?> GlobalConverterEnumNamingPolicies { get; init; } = [];

    /// <summary>
    /// <see langword="true"/> when at least one of the options above was detected for this context.
    /// </summary>
    public bool IsConfigured =>
        PropertyNamingPolicy != null
        || DictionaryKeyPolicy != null
        || DefaultIgnoreCondition != null
        || NumberHandling != null
        || GlobalConverterTypeNames.Count > 0;

    /// <summary>
    /// Whether the configuration applies at least one setting of the JSON options of this context — any
    /// setting, of the options or of their serializer options, wherever it is written, whatever its value:
    /// kept apart from the values above, which may be unknown although a setting was applied.
    /// </summary>
    internal bool HasAppliedSetting { get; init; }

}

/// <summary>
/// Result of scanning Roslyn source for JSON serializer option registrations.
/// </summary>
/// <remarks>
/// ASP.NET Core keeps two independent option sets: MVC controllers serialize with
/// <c>AddControllers().AddJsonOptions(...)</c> (<see cref="Mvc"/>), while typed <c>IResult</c>
/// bodies and server-sent events serialize with <c>ConfigureHttpJsonOptions(...)</c>
/// (<see cref="Http"/>). One never affects the other.
/// </remarks>
public sealed class JsonOptionsExtractionResult
{
    /// <summary>
    /// Options of the MVC context, from <c>AddJsonOptions</c> calls. Never <see langword="null"/>.
    /// </summary>
    public JsonContextOptions Mvc { get; init; } = new();

    /// <summary>
    /// Options of the HTTP context (minimal APIs, <c>IResult</c>, server-sent events), from
    /// <c>ConfigureHttpJsonOptions</c> calls. Never <see langword="null"/>.
    /// </summary>
    public JsonContextOptions Http { get; init; } = new();

    /// <summary>
    /// Both contexts merged into one, as earlier versions reported them: the
    /// <c>AddJsonOptions</c> value wins over the <c>ConfigureHttpJsonOptions</c> value.
    /// </summary>
    [Obsolete("The two contexts are serialized independently; use Mvc or Http.")]
    public JsonNamingPolicy? PropertyNamingPolicy { get; init; }

    /// <summary>
    /// Both contexts merged into one, as earlier versions reported them: the
    /// <c>AddJsonOptions</c> value wins over the <c>ConfigureHttpJsonOptions</c> value.
    /// </summary>
    [Obsolete("The two contexts are serialized independently; use Mvc or Http.")]
    public JsonNamingPolicy? DictionaryKeyPolicy { get; init; }

    /// <summary>
    /// Both contexts merged into one, as earlier versions reported them: the
    /// <c>AddJsonOptions</c> value wins over the <c>ConfigureHttpJsonOptions</c> value.
    /// </summary>
    [Obsolete("The two contexts are serialized independently; use Mvc or Http.")]
    public JsonIgnoreCondition? DefaultIgnoreCondition { get; init; }

    /// <summary>
    /// Both contexts merged into one, as earlier versions reported them: the
    /// <c>AddJsonOptions</c> value wins over the <c>ConfigureHttpJsonOptions</c> value.
    /// </summary>
    [Obsolete("The two contexts are serialized independently; use Mvc or Http.")]
    public JsonNumberHandling? NumberHandling { get; init; }

    /// <summary>
    /// Converter type names of both contexts in one list, as earlier versions reported them:
    /// <c>ConfigureHttpJsonOptions</c> converters first, then <c>AddJsonOptions</c> converters.
    /// </summary>
    [Obsolete("The two contexts are serialized independently; use Mvc or Http.")]
    public IReadOnlyList<string> GlobalConverterTypeNames { get; init; } = [];
}

/// <summary>
/// Reads the JSON serializer options of the two serialization contexts of ASP.NET Core from the one trace
/// of the configuration (<see cref="SourceAnalysisContext"/>): the entry point, the methods of the project
/// it calls, a startup type and the options classes it registers.
/// </summary>
/// <remarks>
/// <para>
/// The settings are the writes of the serializer options of <c>Microsoft.AspNetCore.Mvc.JsonOptions</c>
/// (<c>AddJsonOptions</c>, <c>Configure&lt;Mvc.JsonOptions&gt;</c>, …: the controllers) and of
/// <c>Microsoft.AspNetCore.Http.Json.JsonOptions</c> (<c>ConfigureHttpJsonOptions</c>,
/// <c>Configure&lt;Http.Json.JsonOptions&gt;</c>, …: typed <c>IResult</c> bodies), wherever the options object
/// or its serializer options are passed. The context is chosen by the bound type of the options, not by
/// a name; options whose type does not bind give <c>json-options.non-literal-setting</c> and are applied
/// to neither context.
/// </para>
/// <para>
/// Writes apply in the order the options run them — every <c>Configure</c> in execution order, then every
/// <c>PostConfigure</c>: a scalar setting takes the last applied value; converters are added, inserted
/// and cleared in that order. A write the trace does not apply leaves the setting unknown until the next
/// applied one, and an unapplied converter is not added; its warning comes from the emitter of the
/// configuration. A write proved to configure other options (another name, another collection) takes no
/// part. A value that is not a literal is reported (<c>json-options.non-literal-setting</c>).
/// </para>
/// </remarks>
public static class JsonOptionsExtractor
{
    // ──────────────────────────────────────────────────────────────────────────
    // Public API
    // ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Extracts the JSON serializer options the configuration of <paramref name="context"/> applies.
    /// Returns an empty result when the context is unavailable or no options are registered.
    /// </summary>
    public static JsonOptionsExtractionResult Extract(SourceAnalysisContext context)
        => Extract(context, onDiagnostic: null);

    /// <summary>
    /// Same as <see cref="Extract(SourceAnalysisContext)"/>, but delivers warnings to
    /// <paramref name="onDiagnostic"/> instead of printing them to <c>Console.Error</c>.
    /// </summary>
    /// <param name="context">The source analysis context of the entry point.</param>
    /// <param name="onDiagnostic">
    /// Receives each warning. When <see langword="null"/>, warnings are printed to
    /// <c>Console.Error</c>, as <see cref="Extract(SourceAnalysisContext)"/> does.
    /// </param>
    public static JsonOptionsExtractionResult Extract(
        SourceAnalysisContext context, Action<ExtractionDiagnostic>? onDiagnostic)
    {
        if (!context.IsAvailable || context.EntryPointNode == null)
            return new JsonOptionsExtractionResult();

        var mvc = new ContextReader();
        var http = new ContextReader();
        // A scalar setting takes the value of the last run of its writes; the converters of a context change at
        // every run of their changes, in the exact order of execution (below).
        var scalars = context.Trace.InApplicationOrder(byLastRun: true, OptionsKind.MvcJson, OptionsKind.HttpJson, OptionsKind.JsonUnknownContext)
            .Where(r => !IsConverterChange(r, OptionsKind.MvcJson) && !IsConverterChange(r, OptionsKind.HttpJson));
        foreach (var traced in scalars)
        {
            // A registration the trace does not apply and whose writes are not seen may set any scalar setting
            // of its context (ПР-6): they are unknown from here; of both contexts when its type does not bind.
            if (traced is { Action: { Kind: ActionKind.Registration, Options: { } registered }, Verdict.Kind: VerdictKind.NotApplied })
            {
                if (registered.Kind != OptionsKind.HttpJson)
                    mvc.Forget();
                if (registered.Kind != OptionsKind.MvcJson)
                    http.Forget();
                continue;
            }

            if (traced.Action is not { Kind: ActionKind.FieldWrite, Field: { } field } action || traced.Verdict.Kind == VerdictKind.Foreign)
                continue;

            // Any applied write of the options counts as a setting of JSON for --naming-policy (US-4), a property
            // of JsonOptions itself included; only those of the serializer options are read as values.
            if (SettingOf(field) is not { } setting)
            {
                if (traced.Verdict.Kind == VerdictKind.Applied)
                {
                    if (action.Options!.Kind == OptionsKind.MvcJson) mvc.MarkApplied();
                    else if (action.Options.Kind == OptionsKind.HttpJson) http.MarkApplied();
                }
                continue;
            }

            if (action.Options!.Kind == OptionsKind.JsonUnknownContext)
            {
                if (traced.Verdict.Kind == VerdictKind.Applied)
                    WarnUnknownContext(onDiagnostic, setting, action);
                continue;
            }

            var reader = action.Options.Kind == OptionsKind.MvcJson ? mvc : http;
            reader.Apply(setting, traced, context, onDiagnostic);
        }

        foreach (var (kind, reader) in new[] { (OptionsKind.MvcJson, mvc), (OptionsKind.HttpJson, http) })
        {
            // With them, in their order, the unapplied registrations of the context whose writes are not seen: such a
            // registration may change the converters (ПР-6), so the list is unknown after it until a Clear.
            var order = context.Trace.InExecutionOrder(r => r.Verdict.Kind == VerdictKind.Applied && IsConverterChange(r, kind) || IsUnreadRegistration(r, kind));
            if (order.InApplicationOrder() is not { } changes)
            {
                // The order of the changes is not followed: the converters of the context are left out.
                reader.LeaveConvertersOut();
                DiagnosticBag.Deliver(onDiagnostic, ConfigurationDiagnostics.Repetition(order, "json",
                    $"the converters of the {(kind == OptionsKind.MvcJson ? "MVC" : "HTTP")} JSON options are left out", context));
                continue;
            }

            // Every run reports to the one subscriber (the build's bag gives equal warnings once): a run never
            // falls back to Console.Error, and a warning only a later run gives is not lost.
            foreach (var change in changes)
            {
                if (change.Action.Kind == ActionKind.Registration)
                    reader.ForgetConverters();
                else
                    reader.Apply("Converters", change, context, onDiagnostic);
            }
        }

        var mvcOptions = mvc.Result();
        var httpOptions = http.Result();
#pragma warning disable CS0618 // the merged view is kept for compatibility
        return new JsonOptionsExtractionResult
        {
            Mvc  = mvcOptions,
            Http = httpOptions,
            PropertyNamingPolicy     = mvcOptions.PropertyNamingPolicy ?? httpOptions.PropertyNamingPolicy,
            DictionaryKeyPolicy      = mvcOptions.DictionaryKeyPolicy ?? httpOptions.DictionaryKeyPolicy,
            DefaultIgnoreCondition   = mvcOptions.DefaultIgnoreCondition ?? httpOptions.DefaultIgnoreCondition,
            NumberHandling           = mvcOptions.NumberHandling ?? httpOptions.NumberHandling,
            GlobalConverterTypeNames = [.. httpOptions.GlobalConverterTypeNames, .. mvcOptions.GlobalConverterTypeNames],
        };
#pragma warning restore CS0618
    }

    /// <summary>
    /// Whether <paramref name="traced"/> is an unapplied registration whose writes are not seen that may configure
    /// the options <paramref name="kind"/>: of that context, or of options whose type does not bind.
    /// </summary>
    private static bool IsUnreadRegistration(ActionRuns traced, OptionsKind kind) =>
        traced is { Action: { Kind: ActionKind.Registration, Options: { } options }, Verdict.Kind: VerdictKind.NotApplied }
        && (options.Kind == kind || options.Kind == OptionsKind.JsonUnknownContext);

    /// <summary>Whether <paramref name="traced"/> changes the converters of the options <paramref name="kind"/>.</summary>
    private static bool IsConverterChange(ActionRuns traced, OptionsKind kind) =>
        traced.Action is { Kind: ActionKind.FieldWrite, Field: { } field, Options: { } options } && options.Kind == kind && SettingOf(field) == "Converters";

    /// <summary>The serializer options member of each options type: <c>o.JsonSerializerOptions</c>, <c>o.SerializerOptions</c>.</summary>
    private static readonly string[] SerializerMembers = ["JsonSerializerOptions", "SerializerOptions"];

    /// <summary>The setting a write of <paramref name="field"/> (the member path from the options) sets: the member of the serializer options.</summary>
    private static string? SettingOf(string field) =>
        field.Split('.') is [var member, var setting] && SerializerMembers.Contains(member, StringComparer.Ordinal) ? setting : null;

    /// <summary>The settings of one context as its writes apply, in the order the options run them.</summary>
    private sealed class ContextReader
    {
        private JsonNamingPolicy? _propertyNamingPolicy;
        private JsonNamingPolicy? _dictionaryKeyPolicy;
        private JsonIgnoreCondition? _defaultIgnoreCondition;
        private JsonNumberHandling? _numberHandling;
        /// <summary>The converters in order; <c>Reference</c> is the variable a converter was added through, if any.</summary>
        private readonly List<(string Type, EnumConverterNaming? Policy, ISymbol? Reference)> _converters = [];
        /// <summary>The list cannot be told: an operation the tool cannot follow came, and no Clear since.</summary>
        private bool _convertersUnknown;
        private bool _applied;

        public JsonContextOptions Result() => new()
        {
            PropertyNamingPolicy     = _propertyNamingPolicy,
            DictionaryKeyPolicy      = _dictionaryKeyPolicy,
            DefaultIgnoreCondition   = _defaultIgnoreCondition,
            NumberHandling           = _numberHandling,
            GlobalConverterTypeNames = _convertersUnknown ? [] : _converters.Select(c => c.Type).ToList(),
            GlobalConverterEnumNamingPolicies = _convertersUnknown ? [] : _converters.Select(c => c.Policy).ToList(),
            HasAppliedSetting        = _applied,
        };

        public void Apply(string setting, ActionRuns traced, SourceAnalysisContext context, Action<ExtractionDiagnostic>? onDiagnostic)
        {
            var applied = traced.Verdict.Kind == VerdictKind.Applied;
            if (setting == "Converters")
            {
                // An unapplied change of the converters is not made; an applied one is made at this run of it.
                if (applied && traced.Action.Node is InvocationExpressionSyntax invocation)
                {
                    _applied = true;
                    var view = traced.Action.View.Select(v => ObjectView.Of(ArgumentValues.Resolve(v.Expression, traced.CallPath))).ToList();
                    ChangeConverters(invocation, view, context, onDiagnostic);
                }
                return;
            }

            if (traced.Action.Node is not AssignmentExpressionSyntax assignment)
                return;
            if (!applied)
            {
                // It may run: the setting is unknown until the next applied write.
                Set(setting, null);
                return;
            }

            _applied = true;
            // The value the walk computed for the write (US-5: a variable in its value, a captured one in its last
            // value, ПР-7); a value written at it with a parameter of a helper resolved by the call path.
            var written = traced.Action.View is [var writtenView] ? writtenView.On(traced.CallPath) : ObjectView.Of(ArgumentValues.Resolve(assignment.Right, traced.CallPath));
            if (written.Failure is { } failure)
            {
                // A value the walk did not compute: the setting is unknown, reported where it stopped being known.
                Set(setting, null);
                WarnNotComputed(onDiagnostic, setting, written, failure, context);
                return;
            }

            var value = written.Value;
            switch (setting)
            {
                case "PropertyNamingPolicy":
                    _propertyNamingPolicy = ParseNamingPolicy(value);
                    if (_propertyNamingPolicy == null)
                        WarnNonLiteral(onDiagnostic, setting, value);
                    break;
                case "DictionaryKeyPolicy":
                    _dictionaryKeyPolicy = ParseNamingPolicy(value);
                    if (_dictionaryKeyPolicy == null)
                        WarnNonLiteral(onDiagnostic, setting, value);
                    break;
                case "DefaultIgnoreCondition":
                    _defaultIgnoreCondition = ParseIgnoreCondition(value);
                    if (_defaultIgnoreCondition == null)
                        WarnNonLiteral(onDiagnostic, setting, value);
                    break;
                case "NumberHandling":
                    _numberHandling = ParseNumberHandling(value);
                    if (_numberHandling == null)
                        WarnNonLiteral(onDiagnostic, setting, value);
                    break;
            }
        }

        /// <summary>The converters are applied, but in an order the tool does not follow: they are left out.</summary>
        public void LeaveConvertersOut()
        {
            _applied = true;
            _converters.Clear();
            _convertersUnknown = true;
        }

        /// <summary>A registration whose writes are not seen may change the converters: unknown until a Clear (its warning is the emitter's).</summary>
        public void ForgetConverters()
        {
            _converters.Clear();
            _convertersUnknown = true;
        }

        /// <summary>The context applies a setting of JSON whose value is not read.</summary>
        public void MarkApplied() => _applied = true;

        /// <summary>Every scalar setting becomes unknown.</summary>
        public void Forget()
        {
            _propertyNamingPolicy = null;
            _dictionaryKeyPolicy = null;
            _defaultIgnoreCondition = null;
            _numberHandling = null;
        }

        private void Set(string setting, object? value)
        {
            switch (setting)
            {
                case "PropertyNamingPolicy":   _propertyNamingPolicy = (JsonNamingPolicy?)value; break;
                case "DictionaryKeyPolicy":    _dictionaryKeyPolicy = (JsonNamingPolicy?)value; break;
                case "DefaultIgnoreCondition": _defaultIgnoreCondition = (JsonIgnoreCondition?)value; break;
                case "NumberHandling":         _numberHandling = (JsonNumberHandling?)value; break;
            }
        }

        /// <summary>
        /// <c>Converters.Add(new X())</c> appends, <c>Insert(i, new X())</c> inserts at a constant index,
        /// <c>Clear()</c> empties, <c>Remove(new X())</c> removes the first converter of that type,
        /// <c>RemoveAt(i)</c> the one at a constant index.
        /// </summary>
        private void ChangeConverters(InvocationExpressionSyntax invocation, IReadOnlyList<ObjectView> view, SourceAnalysisContext context, Action<ExtractionDiagnostic>? onDiagnostic)
        {
            var method = InvocationMatcher.GetSimpleMethodName(invocation.Expression);
            // Once the list cannot be told, only Clear makes it known again (empty): a later Add is not its first.
            if (_convertersUnknown && method != "Clear")
                return;
            switch (method)
            {
                case "Add" when view is [var added]:
                    switch (Added(added.Expression, context, onDiagnostic))
                    {
                        case { Unknown: true }:
                            Unknown(invocation, added.Expression, context, onDiagnostic);
                            break;
                        case { Converter: { } converter }:
                            _converters.Add(converter);
                            break;
                    }
                    break;
                case "Insert" when view is [var index, var inserted]:
                    switch (Added(inserted.Expression, context, onDiagnostic))
                    {
                        case { Unknown: true }:
                            Unknown(invocation, inserted.Expression, context, onDiagnostic);
                            break;
                        case { Converter: { } converter }:
                            _converters.Insert(Math.Clamp(Index(index.Expression) ?? _converters.Count, 0, _converters.Count), converter);
                            break;
                    }
                    break;
                case "Clear":
                    _converters.Clear();
                    _convertersUnknown = false;
                    break;
                case "Remove" when view is [var removed]:
                    // A converter is removed by reference: the one added through the same object. A new instance, or
                    // an object the tool did not see added, removes a converter it cannot tell.
                    var reference = ReferenceOf(removed.Expression, context);
                    var at = reference is { Object: { } removedObject }
                        ? _converters.FindIndex(c => SymbolEqualityComparer.Default.Equals(c.Reference, removedObject))
                        : -1;
                    if (at >= 0)
                        _converters.RemoveAt(at);
                    else
                        Unknown(invocation, removed.Expression, context, onDiagnostic);
                    break;
                case "RemoveAt" when view is [var position] && Index(position.Expression) is { } removeAt && removeAt >= 0 && removeAt < _converters.Count:
                    _converters.RemoveAt(removeAt);
                    break;
            }
        }

        /// <summary>
        /// The converter an argument of <c>Add</c> / <c>Insert</c> adds, with the object it is: a <c>new X(…)</c>,
        /// or a local variable whose value at the call is proved to be one; <c>Unknown</c> for a local variable
        /// whose value at the call is not proved (it is written again, or by reference).
        /// </summary>
        private static ((string Type, EnumConverterNaming? Policy, ISymbol? Reference)? Converter, bool Unknown) Added(
            ExpressionSyntax expression, SourceAnalysisContext context, Action<ExtractionDiagnostic>? onDiagnostic)
        {
            var reference = ReferenceOf(expression, context);
            if (reference is { Object: null, Local: true })
                return (null, true);
            var creation = reference?.Creation ?? expression;
            return (Converter(creation, context, onDiagnostic) is { } converter ? (converter.Type, converter.Policy, reference?.Object) : null, false);
        }

        /// <summary>
        /// The object a local variable names at its use: the variable whose only write is its initializer, through
        /// straight aliases (<c>var d = c;</c>) to the one initialized with an object creation — that variable
        /// stands for the object, and the creation gives it. <c>Object</c> is <see langword="null"/> for a local
        /// whose value is not proved (written again, passed by reference, initialized otherwise);
        /// <see langword="null"/> altogether for an expression that is not a local.
        /// </summary>
        private static (ISymbol? Object, ExpressionSyntax? Creation, bool Local)? ReferenceOf(ExpressionSyntax expression, SourceAnalysisContext context)
        {
            if (expression is not IdentifierNameSyntax identifier
                || context.CompilationResult?.Compilation is not { } compilation || !compilation.ContainsSyntaxTree(identifier.SyntaxTree))
                return null;
            var model = compilation.GetSemanticModel(identifier.SyntaxTree);
            if (model.GetSymbolInfo(identifier).Symbol is not ILocalSymbol local)
                return null;

            for (var seen = new HashSet<ISymbol>(SymbolEqualityComparer.Default); seen.Add(local);)
            {
                if (local.DeclaringSyntaxReferences is not [var declared]
                    || declared.GetSyntax() is not VariableDeclaratorSyntax { Initializer.Value: var initializer } declarator
                    || local.IsRef || WrittenAgain(local, declarator, model))
                    return (null, null, true);
                var value = ObjectView.Strip(initializer);
                if (value is BaseObjectCreationExpressionSyntax)
                    return (local, value, true);
                if (value is not IdentifierNameSyntax alias || model.GetSymbolInfo(alias).Symbol is not ILocalSymbol aliased)
                    return (null, null, true);
                local = aliased;
            }
            return (null, null, true);
        }

        /// <summary>Whether <paramref name="local"/> is written anywhere but its initializer, or handed out by reference.</summary>
        private static bool WrittenAgain(ILocalSymbol local, VariableDeclaratorSyntax declarator, SemanticModel model)
        {
            var scope = declarator.Ancestors().FirstOrDefault(a => a is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax
                            or AnonymousFunctionExpressionSyntax or CompilationUnitSyntax or AccessorDeclarationSyntax) ?? declarator.SyntaxTree.GetRoot();
            bool Names(ExpressionSyntax e) => SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(ObjectView.Strip(e)).Symbol, local);
            return scope.DescendantNodes().Any(node => node switch
            {
                AssignmentExpressionSyntax assignment => Names(assignment.Left),
                ArgumentSyntax { RefKindKeyword.RawKind: not 0 } argument => Names(argument.Expression),
                RefExpressionSyntax reference => Names(reference.Expression),
                _ => false,
            });
        }

        /// <summary>
        /// The converters can no longer be told: they are left out, with one warning at the operation, until a
        /// <c>Clear</c> makes the list known (empty) again.
        /// </summary>
        private void Unknown(InvocationExpressionSyntax operation, ExpressionSyntax argument, SourceAnalysisContext context, Action<ExtractionDiagnostic>? onDiagnostic)
        {
            _converters.Clear();
            _convertersUnknown = true;
            var where = SourceLocations.Of(operation, context);
            var name = InvocationMatcher.GetSimpleMethodName(operation.Expression);
            DiagnosticBag.Deliver(onDiagnostic, new ExtractionDiagnostic
            {
                Code           = ExtractionDiagnosticCodes.JsonOptionsNonLiteralSetting,
                Message        = $"{where}: JsonOptions.Converters.{name}({argument}) — which converter it {(name == "Remove" ? "removes" : "adds")} cannot be " +
                                 "determined statically; the converters are left out.",
                SourceLocation = where,
                Subjects       = ["Converters"],
            });
        }

        private static int? Index(ExpressionSyntax expression) =>
            expression is LiteralExpressionSyntax { Token.Value: int value } ? value : null;
    }

    /// <summary>The converter a <c>new XxxConverter(…)</c> creates: its type name and the enum naming policy it is given.</summary>
    private static (string Type, EnumConverterNaming? Policy)? Converter(
        ExpressionSyntax argument, SourceAnalysisContext context, Action<ExtractionDiagnostic>? onDiagnostic)
    {
        if (argument is ObjectCreationExpressionSyntax objCreation)
        {
            // Try semantic model first for FQN
            var converterTypeName = ConverterTypeName(objCreation.Type, context);
            if (string.IsNullOrEmpty(converterTypeName))
                return null;
            var converterPolicy = ParseConverterEnumNamingPolicy(objCreation, converterTypeName!, out var unknown);
            if (unknown != null)
            {
                DiagnosticBag.Deliver(onDiagnostic, new ExtractionDiagnostic
                {
                    Code     = ExtractionDiagnosticCodes.JsonOptionsUnknownConverterNamingPolicy,
                    Message  = $"JsonOptions.Converters.Add({converterTypeName}): the naming policy {unknown} cannot be " +
                               "determined statically; enum members are described by their names.",
                    Subjects = [converterTypeName!, unknown],
                });
            }
            return (converterTypeName!, converterPolicy);
        }

        if (argument is ImplicitObjectCreationExpressionSyntax)
        {
            // new() — cannot determine type without semantic model
            DiagnosticBag.Deliver(onDiagnostic, new ExtractionDiagnostic
            {
                Code    = ExtractionDiagnosticCodes.JsonOptionsUntypedConverter,
                Message = "JsonOptions.Converters.Add(new()) — cannot determine converter type statically, skipped.",
            });
        }

        return null;
    }

    /// <summary>A write of options whose type does not bind: which of the two contexts it sets is not known.</summary>
    private static void WarnUnknownContext(Action<ExtractionDiagnostic>? onDiagnostic, string setting, ConfigurationAction action)
    {
        DiagnosticBag.Deliver(onDiagnostic, new ExtractionDiagnostic
        {
            Code     = ExtractionDiagnosticCodes.JsonOptionsNonLiteralSetting,
            Message  = $"JsonOptions.{setting} is set on options whose type does not bind ({action.Name}): whether they are the " +
                       "controllers' or the minimal APIs' JSON options is not known, so the setting is applied to neither.",
            Subjects = [setting],
        });
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Value parsers
    // ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The enum naming policy given to a string-enum converter's constructor or initializer:
    /// System.Text.Json's <c>JsonStringEnumConverter(namingPolicy)</c>; Newtonsoft's
    /// <c>StringEnumConverter(camelCaseText: true)</c>, a <c>NamingStrategy</c> instance or type, or
    /// <c>{ NamingStrategy = …, CamelCaseText = true }</c>. <see langword="null"/> when none is given,
    /// for other converters, and when the expression is not recognised — then
    /// <paramref name="unknown"/> holds its text.
    /// </summary>
    private static EnumConverterNaming? ParseConverterEnumNamingPolicy(
        ObjectCreationExpressionSyntax creation, string converterTypeName, out string? unknown)
    {
        unknown = null;
        var shortName = converterTypeName.Split('[')[0].Split('`')[0];
        shortName = shortName[(shortName.LastIndexOf('.') + 1)..];
        var arguments = creation.ArgumentList?.Arguments ?? default;

        if (shortName == "JsonStringEnumConverter")
        {
            var policyArgument = arguments.FirstOrDefault(a => a.NameColon?.Name.Identifier.Text == "namingPolicy")
                ?? arguments.FirstOrDefault(a => a.NameColon == null);
            if (policyArgument == null)
                return null;

            var policy = ParseNamingPolicy(policyArgument.Expression);
            if (policy == null)
                unknown = policyArgument.Expression.ToString();
            return policy is null or JsonNamingPolicy.Preserve ? null : new EnumConverterNaming(policy.Value);
        }

        if (shortName != "StringEnumConverter")
            return null;

        // Newtonsoft 13 keeps one NamingStrategy; the constructor sets it, then each initializer
        // assignment in order, with the setters' semantics: the last one wins. "Unknown" is a strategy
        // the extractor cannot read — it names the members in some unknown way.
        var state = new StrategyState(null, false, null);
        for (var i = 0; i < arguments.Count; i++)
        {
            var argument = arguments[i];
            var name = argument.NameColon?.Name.Identifier.Text;
            if (name is "allowIntegerValues" or "namingStrategyParameters")
                continue;
            if (argument.Expression is LiteralExpressionSyntax literal
                && (literal.IsKind(SyntaxKind.TrueLiteralExpression) || literal.IsKind(SyntaxKind.FalseLiteralExpression)))
            {
                // StringEnumConverter(bool camelCaseText): only a leading bool; a later one is allowIntegerValues.
                if (name == "camelCaseText" || (name == null && i == 0))
                    state = literal.IsKind(SyntaxKind.TrueLiteralExpression)
                        ? new StrategyState(JsonNamingPolicy.CamelCase, false, null)
                        : state;
                continue;
            }

            // typeof(X) with namingStrategyParameters: the strategy's constructor arguments.
            var parameters = arguments.FirstOrDefault(a => a.NameColon?.Name.Identifier.Text == "namingStrategyParameters")
                ?? (argument.Expression is TypeOfExpressionSyntax && i + 1 < arguments.Count && arguments[i + 1].NameColon == null
                    ? arguments[i + 1] : null);
            state = NamingStrategy(argument.Expression, parameters?.Expression);
            if (parameters != null && parameters == (i + 1 < arguments.Count ? arguments[i + 1] : null))
                i++;
        }

        foreach (var assignment in creation.Initializer?.Expressions.OfType<AssignmentExpressionSyntax>() ?? [])
        {
            switch ((assignment.Left as IdentifierNameSyntax)?.Identifier.Text)
            {
                case "NamingStrategy":
                    state = NamingStrategy(assignment.Right, null);
                    break;

                // CamelCaseText = true sets a camelCase strategy unless one is set; false clears a
                // camelCase strategy and leaves any other (an unknown one stays unknown).
                case "CamelCaseText" when assignment.Right is LiteralExpressionSyntax flag
                                          && flag.IsKind(SyntaxKind.TrueLiteralExpression):
                    if (state.Policy != JsonNamingPolicy.CamelCase)
                        state = new StrategyState(JsonNamingPolicy.CamelCase, false, null);
                    break;
                case "CamelCaseText" when assignment.Right is LiteralExpressionSyntax flag
                                          && flag.IsKind(SyntaxKind.FalseLiteralExpression):
                    if (state.Policy == JsonNamingPolicy.CamelCase)
                        state = new StrategyState(null, false, null);
                    break;
                case "CamelCaseText":
                    state = new StrategyState(null, false, assignment.Right.ToString());
                    break;
            }
        }

        unknown = state.Unknown;
        return state.Policy is null or JsonNamingPolicy.Preserve
            ? null
            : new EnumConverterNaming(state.Policy.Value, state.OverrideSpecifiedNames);
    }

    /// <summary>
    /// The naming strategy of a Newtonsoft converter: its policy (<see cref="JsonNamingPolicy.Preserve"/>
    /// for <c>DefaultNamingStrategy</c>), none, or — when it cannot be read — the expression text.
    /// </summary>
    private readonly record struct StrategyState(JsonNamingPolicy? Policy, bool OverrideSpecifiedNames, string? Unknown);

    /// <summary>
    /// A Newtonsoft naming strategy given as <c>new XNamingStrategy(…) { … }</c>, <c>typeof(XNamingStrategy)</c>
    /// (with <paramref name="typeParameters"/>, its constructor arguments as <c>new object[] { … }</c>) or
    /// <c>null</c> (no strategy); any other expression is unknown. <c>OverrideSpecifiedNames</c> is read
    /// from the constructor (<c>(processDictionaryKeys, overrideSpecifiedNames, …)</c>) and the
    /// initializer; a value that is not a literal makes the strategy unknown.
    /// </summary>
    private static StrategyState NamingStrategy(ExpressionSyntax expression, ExpressionSyntax? typeParameters)
    {
        if (expression is LiteralExpressionSyntax nullLiteral && nullLiteral.IsKind(SyntaxKind.NullLiteralExpression))
            return new StrategyState(null, false, null);

        var type = expression switch
        {
            ObjectCreationExpressionSyntax created => created.Type,
            TypeOfExpressionSyntax typeOf => typeOf.Type,
            _ => null,
        };
        var name = type?.ToString();
        name = name?[(name.LastIndexOf('.') + 1)..];
        JsonNamingPolicy? policy = name switch
        {
            "CamelCaseNamingStrategy" => JsonNamingPolicy.CamelCase,
            "SnakeCaseNamingStrategy" => JsonNamingPolicy.SnakeCaseLower,
            "KebabCaseNamingStrategy" => JsonNamingPolicy.KebabCaseLower,
            "DefaultNamingStrategy"   => JsonNamingPolicy.Preserve,
            _                         => null,
        };
        if (policy == null)
            return new StrategyState(null, false, expression.ToString());

        // The strategy's constructor arguments: from new X(…), or the parameters array of typeof(X).
        IEnumerable<(string? Name, ExpressionSyntax Value)> constructorArguments = expression switch
        {
            ObjectCreationExpressionSyntax created => created.ArgumentList?.Arguments.Select(a => (a.NameColon?.Name.Identifier.Text, a.Expression)) ?? [],
            _ when typeParameters is ArrayCreationExpressionSyntax { Initializer: { } values } =>
                values.Expressions.Select(e => ((string?)null, e)),
            _ when typeParameters is ImplicitArrayCreationExpressionSyntax { Initializer: { } implicitValues } =>
                implicitValues.Expressions.Select(e => ((string?)null, e)),
            _ when typeParameters is CollectionExpressionSyntax collection =>
                collection.Elements.OfType<ExpressionElementSyntax>().Select(e => ((string?)null, e.Expression)),
            _ when typeParameters != null => [(null, typeParameters)],
            _ => [],
        };

        var overrideSpecified = false;
        var position = 0;
        foreach (var (argName, value) in constructorArguments)
        {
            var isOverride = argName == "overrideSpecifiedNames" || (argName == null && position == 1);
            position++;
            if (argName != null && !isOverride)
                continue;
            if (value is not LiteralExpressionSyntax flag
                || !(flag.IsKind(SyntaxKind.TrueLiteralExpression) || flag.IsKind(SyntaxKind.FalseLiteralExpression)))
            {
                if (isOverride || argName == null)
                    return new StrategyState(null, false, value.ToString());
                continue;
            }
            if (isOverride)
                overrideSpecified = flag.IsKind(SyntaxKind.TrueLiteralExpression);
        }

        if (expression is ObjectCreationExpressionSyntax { Initializer: { } initializer })
        {
            foreach (var assignment in initializer.Expressions.OfType<AssignmentExpressionSyntax>())
            {
                if ((assignment.Left as IdentifierNameSyntax)?.Identifier.Text != "OverrideSpecifiedNames")
                    continue;
                if (assignment.Right is LiteralExpressionSyntax flag
                    && (flag.IsKind(SyntaxKind.TrueLiteralExpression) || flag.IsKind(SyntaxKind.FalseLiteralExpression)))
                    overrideSpecified = flag.IsKind(SyntaxKind.TrueLiteralExpression);
                else
                    return new StrategyState(null, false, assignment.Right.ToString());
            }
        }

        return new StrategyState(policy, overrideSpecified, null);
    }

    /// <summary>
    /// Parses a naming policy from a member-access or null-literal expression.
    /// Returns null when the expression is not a recognisable literal pattern.
    /// </summary>
    private static JsonNamingPolicy? ParseNamingPolicy(ExpressionSyntax expr)
    {
        // null literal → Preserve
        if (expr is LiteralExpressionSyntax lit &&
            lit.Kind() == SyntaxKind.NullLiteralExpression)
        {
            return JsonNamingPolicy.Preserve;
        }

        // JsonNamingPolicy.CamelCase — or just CamelCase
        if (expr is MemberAccessExpressionSyntax mae)
        {
            return mae.Name.Identifier.Text switch
            {
                "CamelCase"      => JsonNamingPolicy.CamelCase,
                "SnakeCaseLower" => JsonNamingPolicy.SnakeCaseLower,
                "SnakeCaseUpper" => JsonNamingPolicy.SnakeCaseUpper,
                "KebabCaseLower" => JsonNamingPolicy.KebabCaseLower,
                "KebabCaseUpper" => JsonNamingPolicy.KebabCaseUpper,
                _                => (JsonNamingPolicy?)null,
            };
        }

        return null;
    }

    /// <summary>
    /// Parses a <see cref="JsonIgnoreCondition"/> from a member-access expression.
    /// Returns null when the expression is not a recognisable literal pattern.
    /// </summary>
    private static JsonIgnoreCondition? ParseIgnoreCondition(ExpressionSyntax expr)
    {
        if (expr is MemberAccessExpressionSyntax mae)
        {
            return mae.Name.Identifier.Text switch
            {
                "Never"              => JsonIgnoreCondition.Never,
                "Always"             => JsonIgnoreCondition.Always,
                "WhenWritingDefault" => JsonIgnoreCondition.WhenWritingDefault,
                "WhenWritingNull"    => JsonIgnoreCondition.WhenWritingNull,
                _                   => (JsonIgnoreCondition?)null,
            };
        }

        return null;
    }

    /// <summary>
    /// Parses a (possibly bitwise-OR-combined) <see cref="JsonNumberHandling"/> from an expression.
    /// Recursively unwraps <c>A | B | C</c> patterns.
    /// Returns null when the expression is not a recognisable literal pattern.
    /// </summary>
    private static JsonNumberHandling? ParseNumberHandling(ExpressionSyntax expr)
    {
        // Bitwise OR: A | B
        if (expr is BinaryExpressionSyntax binaryExpr
            && binaryExpr.Kind() == SyntaxKind.BitwiseOrExpression)
        {
            var left = ParseNumberHandling(binaryExpr.Left);
            var right = ParseNumberHandling(binaryExpr.Right);

            if (left == null && right == null) return null;
            if (left == null) return right;
            if (right == null) return left;
            return left.Value | right.Value;
        }

        if (expr is MemberAccessExpressionSyntax mae)
        {
            return mae.Name.Identifier.Text switch
            {
                "Strict"                         => JsonNumberHandling.Strict,
                "AllowReadingFromString"          => JsonNumberHandling.AllowReadingFromString,
                "WriteAsString"                   => JsonNumberHandling.WriteAsString,
                "AllowNamedFloatingPointLiterals" => JsonNumberHandling.AllowNamedFloatingPointLiterals,
                _                                => (JsonNumberHandling?)null,
            };
        }

        return null;
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Converter type name resolution
    // ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Attempts to resolve the fully-qualified type name of a converter using the semantic model.
    /// Returns null when the semantic model is not available or resolution fails.
    /// </summary>
    /// <summary>
    /// The converter's type name for <see cref="Schema.JsonConverterRegistry"/>: its full name when the
    /// semantic model resolves it, else the name as written. A closed generic converter keeps its type
    /// argument in the CLR form <c>Name`1[[Target]]</c> (the target's full name when it resolves, else
    /// as written), so a converter for one type is not applied to another:
    /// <c>JsonStringEnumConverter&lt;Colour&gt;</c> converts <c>Colour</c> only.
    /// </summary>
    private static string? ConverterTypeName(TypeSyntax type, SourceAnalysisContext context)
    {
        var generic = type switch
        {
            GenericNameSyntax g => g,
            QualifiedNameSyntax { Right: GenericNameSyntax g } => g,
            AliasQualifiedNameSyntax { Name: GenericNameSyntax g } => g,
            _ => null,
        };
        if (generic is not { TypeArgumentList.Arguments: [var argument] })
            return TryGetFqnFromSemanticModel(type, context) ?? GetUnqualifiedTypeName(type);

        var definition = ResolvedSymbol(type, context) is { } symbol
            ? $"{symbol.ContainingNamespace.ToDisplayString()}.{symbol.MetadataName}"
            : GetUnqualifiedTypeName(type) + "`1";
        var target = ResolvedSymbol(argument, context) is { } targetSymbol
            ? targetSymbol.ToDisplayString(Microsoft.CodeAnalysis.SymbolDisplayFormat.FullyQualifiedFormat
                .WithGlobalNamespaceStyle(Microsoft.CodeAnalysis.SymbolDisplayGlobalNamespaceStyle.Omitted))
            : argument.ToString();
        return $"{definition}[[{target}]]";
    }

    /// <summary>The named type <paramref name="typeSyntax"/> binds to, or <see langword="null"/> when it does not resolve.</summary>
    private static Microsoft.CodeAnalysis.INamedTypeSymbol? ResolvedSymbol(TypeSyntax typeSyntax, SourceAnalysisContext context)
    {
        if (context.CompilationResult == null)
            return null;
        try
        {
            var model = context.CompilationResult.Compilation.GetSemanticModel(typeSyntax.SyntaxTree);
            return model.GetSymbolInfo(typeSyntax).Symbol is Microsoft.CodeAnalysis.INamedTypeSymbol { TypeKind: not Microsoft.CodeAnalysis.TypeKind.Error } symbol
                ? symbol
                : null;
        }
        catch (ArgumentException)
        {
            return null; // the node is not in the compilation
        }
    }

    private static string? TryGetFqnFromSemanticModel(
        Microsoft.CodeAnalysis.CSharp.Syntax.TypeSyntax typeSyntax,
        SourceAnalysisContext context)
    {
        if (context.CompilationResult == null)
            return null;

        try
        {
            // Find the semantic model for the syntax tree containing this node
            var syntaxTree = typeSyntax.SyntaxTree;
            var semanticModel = context.CompilationResult.Compilation.GetSemanticModel(syntaxTree);
            var symbolInfo = semanticModel.GetSymbolInfo(typeSyntax);

            if (symbolInfo.Symbol is Microsoft.CodeAnalysis.INamedTypeSymbol typeSymbol)
            {
                var format = Microsoft.CodeAnalysis.SymbolDisplayFormat.FullyQualifiedFormat
                    .WithGlobalNamespaceStyle(
                        Microsoft.CodeAnalysis.SymbolDisplayGlobalNamespaceStyle.Omitted);
                return typeSymbol.ToDisplayString(format);
            }
        }
        catch
        {
            // Semantic resolution is best-effort — fall back to syntactic
        }

        return null;
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Helpers
    // ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A JSON setting whose value the walk did not compute from several statements (US-5): a captured variable
    /// written again under a condition, a variable chosen by a condition. Reported at the place that made it
    /// unknown, with the flag that sets it instead, if any.
    /// </summary>
    private static void WarnNotComputed(
        Action<ExtractionDiagnostic>? onDiagnostic, string setting, ObjectView value, FailedValue failure, SourceAnalysisContext context)
    {
        var where = SourceLocations.Of(failure.Place, context);
        string[] flags = setting == "PropertyNamingPolicy" ? ["--naming-policy"] : [];
        var hint = flags.Length == 0 ? "" : $" Set it with {string.Join(" / ", flags)}.";
        DiagnosticBag.Deliver(onDiagnostic, new ExtractionDiagnostic
        {
            Code           = ExtractionDiagnosticCodes.JsonOptionsNonLiteralSetting,
            Message        = $"{where}: JsonOptions.{setting} = {value.Expression} — the value is not one the extractor can follow " +
                             $"(it may be written on some paths only), skipped.{hint}",
            SourceLocation = where,
            Subjects       = [setting, .. flags],
        });
    }

    private static void WarnNonLiteral(
        Action<ExtractionDiagnostic>? onDiagnostic, string propName, ExpressionSyntax expr)
    {
        DiagnosticBag.Deliver(onDiagnostic, new ExtractionDiagnostic
        {
            Code     = ExtractionDiagnosticCodes.JsonOptionsNonLiteralSetting,
            Message  = $"JsonOptions.{propName} = {expr} — non-literal assignment cannot be resolved statically, skipped.",
            Subjects = [propName],
        });
    }
}
