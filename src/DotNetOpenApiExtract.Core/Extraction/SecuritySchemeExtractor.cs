using DotNetOpenApiExtract.Core.Diagnostics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.OpenApi;
using DotNetOpenApiExtract.Core.SourceAnalysis;
using DotNetOpenApiExtract.Core.SourceAnalysis.Configuration;
using static DotNetOpenApiExtract.Core.SourceAnalysis.TypeSyntaxHelper;

namespace DotNetOpenApiExtract.Core.Extraction;

/// <summary>
/// Result of scanning Roslyn source for security-scheme registrations.
/// </summary>
public sealed class SecuritySchemeExtractionResult
{
    /// <summary>
    /// Named security schemes detected from Program.cs-style registrations.
    /// Key is the scheme name as it would appear in <c>components/securitySchemes</c>.
    /// </summary>
    public IReadOnlyDictionary<string, OpenApiSecurityScheme> Schemes { get; init; }
        = new Dictionary<string, OpenApiSecurityScheme>(StringComparer.Ordinal);

    /// <summary>
    /// Document-level security requirements, one entry per <c>AddSecurityRequirement</c> call
    /// that yielded at least one scheme name, in source order. Each entry holds the scheme
    /// names of that call. Mirrors the OpenAPI <c>security</c> array: entries are
    /// alternatives (any one satisfies the requirement, OR); the names inside one entry must
    /// all be satisfied together (AND).
    /// </summary>
    public IReadOnlyList<IReadOnlyList<string>> GlobalRequirements { get; init; } = [];

    /// <summary>
    /// The document-level requirements with their scopes, in the order of
    /// <see cref="GlobalRequirements"/>: one entry per <c>AddSecurityRequirement</c> call, each a list
    /// of (scheme name, scopes) pairs — the scopes listed next to the scheme reference
    /// (<c>{ ref, ["read"] }</c> or <c>[ref] = ["read"]</c>); empty when none are listed. When set,
    /// <see cref="GlobalRequirements"/> holds the same names.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<SecurityRequirementEntry>> GlobalRequirementEntries
    {
        get => _entries ?? GlobalRequirements.Select(names => (IReadOnlyList<SecurityRequirementEntry>)names
            .Select(name => new SecurityRequirementEntry(name, [])).ToList()).ToList();
        init
        {
            _entries = value;
            GlobalRequirements = value.Select(entry => (IReadOnlyList<string>)entry.Select(e => e.SchemeName).ToList()).ToList();
        }
    }

    private readonly IReadOnlyList<IReadOnlyList<SecurityRequirementEntry>>? _entries;

    /// <summary>
    /// Names of <c>AddSecurityDefinition</c> declarations that are omitted because a value they
    /// need (OAuth2 flows and their URLs and scopes, the OpenID Connect URL, the OAuth2 metadata
    /// URL, <c>Deprecated</c>) cannot be resolved statically: a variable, a call, configuration.
    /// </summary>
    public IReadOnlyList<string> OmittedSchemes { get; init; } = [];

    /// <summary>
    /// For each of <see cref="OmittedSchemes"/>, the flags of the CLI that would set the addresses it does not
    /// compute (US-6): the warning names them. Empty for a scheme omitted for another value.
    /// </summary>
    internal IReadOnlyDictionary<string, IReadOnlyList<string>> OmittedSchemeFlags { get; init; } =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

    /// <summary>
    /// <c>AddSecurityDefinition</c> declarations omitted because a URL given as a literal or constant
    /// is not a URI reference: scheme name → the text.
    /// </summary>
    public IReadOnlyDictionary<string, string> SchemesWithInvalidUri { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// Where each <c>AddSecurityDefinition</c> with a resolved name stands in the source (<c>file:line</c>,
    /// see <see cref="ExtractionDiagnostic.SourceLocation"/>), by scheme name; the first declaration of a name.
    /// </summary>
    public IReadOnlyDictionary<string, string> DefinitionLocations { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// [DEPRECATED] All scheme names from <see cref="GlobalRequirements"/>, flattened in
    /// order. The flattening loses which names are alternatives and which must be combined.
    /// Setting it replaces <see cref="GlobalRequirements"/> with a single requirement that
    /// combines all given names (the former interpretation).
    /// </summary>
    [Obsolete("Flattens the requirements and loses their OR/AND grouping. Use GlobalRequirements instead.")]
    public IReadOnlyList<string> GlobalRequirementSchemeNames
    {
        get => GlobalRequirements.SelectMany(names => names).ToList();
        init => GlobalRequirements = value.Count > 0 ? [value] : [];
    }
}

/// <summary>One scheme of a security requirement and the scopes listed for it.</summary>
/// <param name="SchemeName">The scheme name.</param>
/// <param name="Scopes">The scopes (OAuth2 / OpenID Connect) listed next to the scheme reference.</param>
public sealed record SecurityRequirementEntry(string SchemeName, IReadOnlyList<string> Scopes);

/// <summary>
/// Reads the security schemes and the global security requirements the configuration of the application
/// sets, from the one trace of the configuration (<see cref="SourceAnalysisContext"/>): the entry point,
/// the methods of the project it calls, a startup type and the options classes it registers.
/// </summary>
/// <remarks>
/// <para>
/// The calls are <c>AddJwtBearer</c> on the authentication builder of the host and
/// <c>AddSecurityDefinition</c> / <c>AddSecurityRequirement</c> on the <c>SwaggerGenOptions</c> a
/// registration hands to its code. A scheme takes the first name that defines it: every
/// <c>AddJwtBearer</c> in execution order, then the definitions in the order the options apply them
/// (every <c>Configure</c> in execution order, then every <c>PostConfigure</c>); a later definition of the
/// name gives the warning of a duplicate scheme. The requirements accumulate in that order: the names of
/// one call are combined (AND), separate calls are alternatives (OR).
/// </para>
/// <para>
/// A call the trace does not apply (it runs under a condition, its link is not proved, the options are
/// read while the configuration still runs) takes no place: a definition of a name before the first
/// applied one leaves the name unknown (no scheme of it is written), after it changes nothing; an
/// unapplied requirement is not added. Its warning comes from the emitter of the configuration. A call
/// proved to configure other options does not take part. The values are read from the objects the
/// arguments create, as written at the call: scheme names given as <c>const string</c> members are folded
/// through the semantic model; a value that cannot be resolved statically is reported here, never guessed.
/// </para>
/// <para>
/// When no requirement is read, every document or operation filter and every transformer the walk
/// reached gives <c>security.requirements-may-come-from-filter</c>: it may set the requirements at run
/// time, which static reading does not see.
/// </para>
/// </remarks>
public static class SecuritySchemeExtractor
{
    // ──────────────────────────────────────────────────────────────────────────
    // Public API
    // ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Reads the security schemes and global requirements the configuration of <paramref name="context"/>
    /// applies. Returns an empty result when <paramref name="context"/> is unavailable.
    /// </summary>
    /// <remarks>
    /// Duplicate scheme registrations (same name from multiple <c>AddJwtBearer</c> /
    /// <c>AddSecurityDefinition</c> calls) are resolved first-wins; subsequent registrations
    /// are ignored with a warning to <c>Console.Error</c>.
    /// </remarks>
    public static SecuritySchemeExtractionResult Extract(SourceAnalysisContext context)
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
    public static SecuritySchemeExtractionResult Extract(
        SourceAnalysisContext context, Action<ExtractionDiagnostic>? onDiagnostic)
    {
        if (!context.IsAvailable || context.EntryPointNode == null)
            return new SecuritySchemeExtractionResult();

        return SecurityDrafts.Collect(context).Finalize([], onDiagnostic);
    }

    /// <summary>
    /// <see cref="Extract(SourceAnalysisContext, Action{ExtractionDiagnostic})"/> with the address flags of the
    /// CLI (US-6): each is applied to every candidate definition of its scheme before the schemes are decided;
    /// one that the scheme written does not take gives <c>security.url-flag-unused</c>.
    /// </summary>
    internal static SecuritySchemeExtractionResult Extract(
        SourceAnalysisContext context, IReadOnlyList<SecurityUrlFlag> flags, Action<ExtractionDiagnostic>? onDiagnostic)
    {
        if (!context.IsAvailable || context.EntryPointNode == null)
        {
            // No configuration is read: no flag names a scheme of the document.
            foreach (var flag in flags)
                WarnUnusedFlag(onDiagnostic, flag, UnusedFlagReason.NoScheme, inDocument: false);
            return new SecuritySchemeExtractionResult();
        }

        return SecurityDrafts.Collect(context).Finalize(flags, onDiagnostic);
    }

    /// <summary>
    /// The intermediate result of the security (US-6): for every scheme name the competing definitions in the
    /// order of the consumer — the registrations of <c>AddJwtBearer</c>, then the explicit definitions in the
    /// order the options apply them — each with the draft of its scheme, whose errors are not raised yet; and the
    /// requirements. <see cref="Finalize"/> is the one place the schemes are decided.
    /// </summary>
    internal sealed class SecurityDrafts
    {
        private readonly SourceAnalysisContext _context;
        private readonly IReadOnlyList<ActionRuns> _reached;
        private readonly IReadOnlyList<(ActionRuns Traced, string Name, bool NameUnknown)> _jwt;
        private readonly IReadOnlyList<(ActionRuns Traced, string? Name, SchemeDraft? Draft)> _definitions;
        private readonly ExecutionOrder _requirements;

        private SecurityDrafts(
            SourceAnalysisContext context, IReadOnlyList<ActionRuns> reached,
            IReadOnlyList<(ActionRuns, string, bool)> jwt, IReadOnlyList<(ActionRuns, string?, SchemeDraft?)> definitions, ExecutionOrder requirements)
        {
            _context = context;
            _reached = reached;
            _jwt = jwt;
            _definitions = definitions;
            _requirements = requirements;
        }

        /// <summary>The names the candidates define, each once, in the order of the consumer.</summary>
        public IReadOnlyList<string> Names =>
            _jwt.Select(j => j.Name).Concat(_definitions.Select(d => d.Name).OfType<string>()).Distinct(StringComparer.Ordinal).ToList();

        /// <summary>The drafts of the candidate definitions of <paramref name="name"/> that a flag may fill, in the order of the consumer.</summary>
        internal IEnumerable<SchemeDraft> DraftsOf(string name) =>
            _definitions.Where(d => string.Equals(d.Name, name, StringComparison.Ordinal) && d.Draft != null).Select(d => d.Draft!);

        /// <summary>
        /// Fills with <paramref name="flag"/> every candidate of its scheme that takes it — a scheme of its type with a
        /// flow that has the field, for an address of OAuth 2 — replacing what the code holds; the candidates that
        /// took it. A value that is not a URI reference fills none.
        /// </summary>
        private List<SchemeDraft> Fill(SecurityUrlFlag flag)
        {
            var taken = new List<SchemeDraft>();
            if (!flag.IsUriReference(out var uri))
                return taken;
            foreach (var draft in DraftsOf(flag.Scheme))
            {
                // A candidate takes the flag only when it has an address for it to fill.
                var slots = draft.Slots.Where(s => s.Flag == flag.Flag).ToList();
                if (MismatchOf(flag, draft) != null || slots.Count == 0)
                    continue;
                foreach (var slot in slots)
                {
                    slot.State = UrlState.Computed;
                    slot.Value = uri;
                    slot.Text = null;
                    slot.Place = null;
                }
                taken.Add(draft);
            }
            return taken;
        }

        /// <summary>Why <paramref name="draft"/> does not take <paramref name="flag"/>, or <see langword="null"/> when it does (or its type is not known).</summary>
        private static UnusedFlagReason? MismatchOf(SecurityUrlFlag flag, SchemeDraft draft)
        {
            if (draft.Scheme?.Type is not { } type)
                return null;
            var wanted = flag.Flag == OpenIdConnectUrlFlag ? SecuritySchemeType.OpenIdConnect : SecuritySchemeType.OAuth2;
            if (type != wanted)
                return UnusedFlagReason.OtherType;
            return draft.Slots.Any(s => s.Flag == flag.Flag) ? null : UnusedFlagReason.NoFlow;
        }

        /// <summary>
        /// Why <paramref name="flag"/> is not applied, or <see langword="null"/> when the scheme written took it: no
        /// candidate of the name; a value that is not a URI reference; the scheme written does not take it (another
        /// type, no flow with the field); or the scheme is not written although a candidate took it, or for a reason
        /// of its own.
        /// </summary>
        private UnusedFlagReason? ReasonOf(
            SecurityUrlFlag flag, IReadOnlyList<SchemeDraft> taken, Dictionary<string, OpenApiSecurityScheme?> decided, Dictionary<string, SchemeDraft?> winners)
        {
            var name = flag.Scheme;
            if (!Names.Contains(name, StringComparer.Ordinal))
                return UnusedFlagReason.NoScheme;
            if (!flag.IsUriReference(out _))
                return UnusedFlagReason.NotUri;
            if (decided.GetValueOrDefault(name) != null && winners.TryGetValue(name, out var winner))
            {
                if (winner != null && taken.Contains(winner))
                    return null;
                // A registration of AddJwtBearer is an http scheme.
                return winner == null ? UnusedFlagReason.OtherType : MismatchOf(flag, winner) ?? UnusedFlagReason.SchemeOmitted;
            }
            if (taken.Count > 0)
                return UnusedFlagReason.SchemeOmitted;
            return DraftsOf(name).Select(d => MismatchOf(flag, d)).FirstOrDefault(r => r != null)
                   ?? (_jwt.Any(j => j.Name == name) && !DraftsOf(name).Any() ? UnusedFlagReason.OtherType : UnusedFlagReason.SchemeOmitted);
        }

        /// <summary>
        /// Why the scheme of <paramref name="flag"/> is omitted, as the outcome of its candidate says — the candidate that
        /// took the flag, else the first one decided: the flags of the addresses still not computed, a value not
        /// computed, an invalid address, the member an error names; with none decided, the name left unknown by a
        /// definition that may run (ПР-6), or the extraction stopped before the candidates were reached.
        /// </summary>
        private string DetailOf(
            SecurityUrlFlag flag, IReadOnlyList<SchemeDraft> taken, Dictionary<SchemeDraft, DraftOutcome> outcomes, Dictionary<string, OpenApiSecurityScheme?> decided)
        {
            var draft = taken.FirstOrDefault(outcomes.ContainsKey) ?? DraftsOf(flag.Scheme).FirstOrDefault(outcomes.ContainsKey);
            if (draft == null)
                return decided.TryGetValue(flag.Scheme, out var known) && known == null ? "name-unknown" : "not-reached";
            var outcome = outcomes[draft];
            return outcome switch
            {
                { NotStatic: true, NotStaticFlags: { Count: > 0 } remaining } => string.Join(",", remaining),
                { NotStatic: true } => "value-not-computed",
                { InvalidUri: not null } => "invalid-uri",
                { Fatal: { MemberName: { } member } } => "missing-" + member,
                _ => "not-written",
            };
        }

        /// <summary>Reads every candidate of <paramref name="context"/> into its draft; nothing is decided and nothing is reported.</summary>
        public static SecurityDrafts Collect(SourceAnalysisContext context)
        {
            var reached = context.Trace.ConsumedActions.Where(a => a.Verdict.Kind != VerdictKind.Foreign).ToList();
            var calls = reached.Where(a => a.Action is { Kind: ActionKind.Call, Node: InvocationExpressionSyntax }).ToList();
            var compilation = context.CompilationResult?.Compilation;

            var jwt = new List<(ActionRuns, string, bool)>();
            // A registration whose writes are not seen that may add a scheme of any name stands among them (ПР-6): every
            // name not decided before it is unknown.
            foreach (var traced in reached.Where(a => a.Action is { Kind: ActionKind.Call, Node: InvocationExpressionSyntax, Name: "AddJwtBearer" }
                                                      || a is { Action.Kind: ActionKind.SchemeRegistration, Verdict.Kind: VerdictKind.NotApplied }))
            {
                if (traced.Action.Kind == ActionKind.SchemeRegistration)
                {
                    jwt.Add((traced, "Bearer", true));
                    continue;
                }

                // The overloads: AddJwtBearer(), AddJwtBearer(configure) — the name "Bearer" — and
                // AddJwtBearer(authenticationScheme, [displayName,] configure): a call with one argument passes the
                // delegate (a lambda, a method group, a variable), one with more passes the name first (or by name).
                var invocation = (InvocationExpressionSyntax)traced.Action.Node;
                var args = invocation.ArgumentList.Arguments;
                var nameArgument = args.Count < 2
                    ? null
                    : (args.FirstOrDefault(a => a.NameColon?.Name.Identifier.ValueText == "authenticationScheme")
                       ?? (args[0].NameColon == null ? args[0] : null))?.Expression;
                // A parameter of a helper is the argument of its call on the path of this registration.
                var givenName = nameArgument == null ? null : InvocationMatcher.GetStringValue(ArgumentValues.Resolve(nameArgument, traced.CallPath), compilation);
                jwt.Add((traced, string.IsNullOrWhiteSpace(givenName) ? "Bearer" : givenName!, nameArgument != null && string.IsNullOrWhiteSpace(givenName)));
            }

            // The definitions, and the unapplied registrations of SwaggerGenOptions whose writes are not seen (a
            // delegate the tool does not read, a section binding): such a registration may define any name.
            var definitions = new List<(ActionRuns, string?, SchemeDraft?)>();
            foreach (var traced in InApplicationOrder(calls.Where(a => a.Action.Name == "AddSecurityDefinition")
                         .Concat(reached.Where(a => a is { Action: { Kind: ActionKind.Registration, Options.Kind: OptionsKind.SwaggerGen }, Verdict.Kind: VerdictKind.NotApplied }))))
            {
                if (traced.Action.Kind == ActionKind.Registration)
                {
                    definitions.Add((traced, null, null));
                    continue;
                }

                // A parameter of a helper is the argument of its call on the path of this definition.
                var view = traced.Action.View.Select(v => v.On(traced.CallPath)).ToList();
                var name = view.Count > 0 && view[0].Failure == null ? InvocationMatcher.GetStringValue(view[0].Value, compilation) : null;
                var draft = traced.Verdict.Kind == VerdictKind.Applied && !string.IsNullOrWhiteSpace(name)
                    ? DraftOf(view, compilation, e => ArgumentValues.Resolve(e, traced.CallPath))
                    : null;
                definitions.Add((traced, string.IsNullOrWhiteSpace(name) ? null : name, draft));
            }

            // The requirements are written in the exact order of their runs: the array of the document keeps it.
            var requirements = context.Trace.InExecutionOrder(a => a is { Action: { Kind: ActionKind.Call, Name: "AddSecurityRequirement" }, Verdict.Kind: VerdictKind.Applied });
            return new SecurityDrafts(context, reached, jwt, definitions, requirements);
        }

        /// <summary>
        /// Decides the schemes and the requirements: by each name the candidates in order — a candidate not computed
        /// or with an invalid URI is passed over into the omitted ones, as before; the first one written wins; a
        /// repetition after it gives <c>security.duplicate-scheme</c>; an error no document can hold is raised when
        /// its candidate is reached, a winner written before or not.
        /// </summary>
        public SecuritySchemeExtractionResult Finalize(IReadOnlyList<SecurityUrlFlag> flags, Action<ExtractionDiagnostic>? onDiagnostic)
        {
            var context = _context;
            // Every flag fills each candidate of its scheme that takes it, before any is decided (US-6).
            var accepting = new Dictionary<SecurityUrlFlag, List<SchemeDraft>>(ReferenceEqualityComparer.Instance);
            foreach (var flag in flags)
                accepting[flag] = Fill(flag);
            // The candidate each name was written from: a definition's draft; none for a registration of AddJwtBearer.
            var winners = new Dictionary<string, SchemeDraft?>(StringComparer.Ordinal);
            var reached = _reached;
            var requirements = _requirements;

            // The first name decides the scheme; null: the name is unknown, an unapplied definition came first.
            var decided = new Dictionary<string, OpenApiSecurityScheme?>(StringComparer.Ordinal);
            var globalRequirements = new List<IReadOnlyList<SecurityRequirementEntry>>();
            var omitted = new List<string>();
            var omittedFlags = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            var invalidUris = new Dictionary<string, string>(StringComparer.Ordinal);

            // Set once an unapplied action that may define any name came: every name not decided before it is unknown (ПР-6).
            var anyNameUnknown = false;

            // The outcome of each candidate decided: what an unused flag of its scheme names as the cause.
            var outcomes = new Dictionary<SchemeDraft, DraftOutcome>(ReferenceEqualityComparer.Instance);
            void Warn(SecurityUrlFlag flag, UnusedFlagReason reason) =>
                WarnUnusedFlag(onDiagnostic, flag, reason, decided.GetValueOrDefault(flag.Scheme) != null,
                    reason == UnusedFlagReason.SchemeOmitted ? DetailOf(flag, accepting[flag], outcomes, decided) : null);

        // ── 1. AddJwtBearer registrations ─────────────────────────────────────
        foreach (var (traced, schemeName, nameUnknown) in _jwt)
        {
            if (traced.Verdict.Kind == VerdictKind.NotApplied)
            {
                // A name that is not a constant may be any name: every name not decided before it is unknown.
                if (nameUnknown)
                    anyNameUnknown = true;
                else
                    decided.TryAdd(schemeName, null);
                continue;
            }

            if (anyNameUnknown && !decided.ContainsKey(schemeName))
            {
                decided[schemeName] = null;
                continue;
            }

            if (decided.TryAdd(schemeName, new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "JWT",
                Description = "JWT Bearer authentication",
            }))
            {
                winners[schemeName] = null;
                // The same registration runs again: each of its later runs repeats the name.
                WarnDuplicateScheme(onDiagnostic, schemeName, traced.Count - 1, traced, context.Trace);
            }
            else if (decided[schemeName] != null)
            {
                // Every run repeats a name decided before.
                WarnDuplicateScheme(onDiagnostic, schemeName, traced.Count, traced, context.Trace);
            }
        }

        // ── 2. AddSecurityDefinition registrations ────────────────────────────
        var locations = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (traced, name, draft) in _definitions)
        {
            if (traced.Action.Kind == ActionKind.Registration)
            {
                anyNameUnknown = true;
                continue;
            }

            var invocation = (InvocationExpressionSyntax)traced.Action.Node;
            if (traced.Verdict.Kind == VerdictKind.NotApplied)
            {
                // It may run: a name it defines before the first applied definition is unknown; a name that is
                // not a constant may be any name, so every name not decided before it is unknown (ПР-6).
                if (!string.IsNullOrWhiteSpace(name))
                    decided.TryAdd(name!, null);
                else
                    anyNameUnknown = true;
                continue;
            }

            var where = SourceLocations.Of(invocation, context);
            if (string.IsNullOrWhiteSpace(name))
            {
                DiagnosticBag.Deliver(onDiagnostic, new ExtractionDiagnostic
                {
                    Code           = ExtractionDiagnosticCodes.SecurityDefinitionNonLiteralName,
                    Message        = $"{where}: AddSecurityDefinition call with non-literal name — skipped.",
                    SourceLocation = where,
                });
                continue;
            }

            if (anyNameUnknown && !decided.ContainsKey(name!))
            {
                decided[name!] = null;
                continue;
            }

            // A name ПР-6 already left unknown is not parsed: its scheme is not written, and an error of a
            // declaration that is not in the document must not stop the document.
            if (decided.TryGetValue(name!, out var known) && known == null)
                continue;

            locations.TryAdd(name!, where);
            var outcome = Evaluate(draft, name!);
            if (draft != null)
                outcomes[draft] = outcome;

            if (outcome.NotStatic)
            {
                if (!decided.ContainsKey(name!) && !omitted.Contains(name!))
                {
                    omitted.Add(name!);
                    omittedFlags[name!] = outcome.NotStaticFlags ?? [];
                    // A value the walk did not compute is reported where it stopped being known (US-5).
                    if (outcome.NotComputedAt != null)
                        locations[name!] = SourceLocations.Of(outcome.NotComputedAt, context);
                }
                continue;
            }

            if (outcome.InvalidUri != null)
            {
                invalidUris.TryAdd(name!, outcome.InvalidUri);
                continue;
            }

            // An error no OpenAPI document can hold stops the extraction, even after a scheme of the name is written.
            if (outcome.Fatal != null)
            {
                // The extraction stops: no flag not applied by now ever will be, and its warning comes before the error (US-6).
                foreach (var flag in flags)
                {
                    if (ReasonOf(flag, accepting[flag], decided, winners) is { } unused)
                        Warn(flag, unused);
                }
                throw outcome.Fatal;
            }

            if (outcome.Scheme is { } scheme)
            {
                if (!decided.TryAdd(name!, scheme))
                {
                    WarnDuplicateScheme(onDiagnostic, name!, traced.Count, traced, context.Trace);
                    continue;
                }
                winners[name!] = draft;

                // The same definition runs again (a helper called twice with the same arguments): each of its
                // later runs defines the name once more.
                WarnDuplicateScheme(onDiagnostic, name!, traced.Count - 1, traced, context.Trace);

                foreach (var (field, value, place) in outcome.SkippedFields ?? [])
                {
                    var valueWhere = SourceLocations.Of(place, context);
                    var pointer = $"{Validation.JsonPointerHelper.ForSecurityScheme(name!)}/{JsonFieldName(field)}";
                    DiagnosticBag.Deliver(onDiagnostic, new ExtractionDiagnostic
                    {
                        Code           = ExtractionDiagnosticCodes.SecuritySchemeFieldNotStatic,
                        Message        = $"{valueWhere}: security scheme '{name}': {field} = {value} cannot be resolved statically — " +
                                         "the scheme is written without it.",
                        Feature        = $"securityScheme.{JsonFieldName(field)}",
                        Location       = pointer,
                        SourceLocation = valueWhere,
                        Subjects       = [name!, field, value.ToString()],
                    });
                }
            }
        }

        // A flag is applied only when the scheme written is a candidate that took it (US-6).
        foreach (var flag in flags)
        {
            if (ReasonOf(flag, accepting[flag], decided, winners) is { } reason)
                Warn(flag, reason);
        }

        // ── 3. AddSecurityRequirement registrations ───────────────────────────
        // Their order is not followed when one runs more times than the trace holds entries: the global
        // requirements are not written, the schemes are.
        if (requirements.InApplicationOrder() == null)
            DiagnosticBag.Deliver(onDiagnostic, ConfigurationDiagnostics.Repetition(requirements, "security", "the global security requirements are not written", context));
        var seen = new HashSet<ActionRuns>(ReferenceEqualityComparer.Instance);
        foreach (var traced in requirements.InApplicationOrder() ?? [])
        {
            // A run repeats what the first run of the same call reported.
            var report = seen.Add(traced) ? onDiagnostic : Ignore;

            var invocation = (InvocationExpressionSyntax)traced.Action.Node;
            // A requirement that is not an object creation (a variable, a call, a lambda returning one)
            // cannot be read: reported, never guessed.
            foreach (var requirement in RequirementExpressions(invocation))
            {
                if (ObjectCreations.Of(requirement) != null)
                    continue;
                var where = SourceLocations.Of(requirement, context);
                DiagnosticBag.Deliver(report, new ExtractionDiagnostic
                {
                    Code           = ExtractionDiagnosticCodes.SecurityRequirementNotStatic,
                    Message        = $"{where}: AddSecurityRequirement: {requirement} is not an object creation the extractor can read — " +
                                     "the requirement is not written.",
                    Feature        = "security",
                    SourceLocation = where,
                    Subjects       = [requirement.ToString()],
                });
            }

            // One call = one Security Requirement Object: its names are combined (AND),
            // separate calls are alternatives (OR).
            var entries = TryExtractRequirementSchemeNames(invocation, context, report);
            if (entries.Count > 0)
                globalRequirements.Add(entries);
        }

        // ── 4. Filters that may set the requirements at run time ──────────────
        if (globalRequirements.Count == 0 && requirements.Runs != null)
            WarnFiltersWithoutRequirements(reached, context, onDiagnostic);

        var schemes = decided.Where(e => e.Value != null).ToDictionary(e => e.Key, e => e.Value!, StringComparer.Ordinal);
        return new SecuritySchemeExtractionResult
        {
            Schemes = schemes,
            GlobalRequirementEntries = globalRequirements,
            OmittedSchemes = omitted.Where(n => !decided.ContainsKey(n)).ToList(),
            OmittedSchemeFlags = omittedFlags.Where(e => !decided.ContainsKey(e.Key)).ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal),
            SchemesWithInvalidUri = invalidUris.Where(e => !decided.ContainsKey(e.Key))
                .ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal),
            DefinitionLocations = locations,
        };
    }
    }

    /// <summary>
    /// <paramref name="actions"/> in the order the options apply them: every <c>Configure</c> in execution
    /// order, then every <c>PostConfigure</c> in execution order.
    /// </summary>
    private static IReadOnlyList<ActionRuns> InApplicationOrder(IEnumerable<ActionRuns> actions) =>
        ConfigurationTrace.InApplicationOrder(actions, byLastRun: false);

    /// <summary>The OpenAPI name of a scheme field read from its C# property.</summary>
    private static string JsonFieldName(string field) => field switch
    {
        "BearerFormat" => "bearerFormat",
        _ => "description",
    };

    /// <summary>
    /// The expressions that give the requirement of an <c>AddSecurityRequirement</c> call: its argument,
    /// or for a lambda <c>document =&gt; …</c> its expression body or the value of every <c>return</c> in
    /// its block body (not those of nested lambdas).
    /// </summary>
    private static IEnumerable<ExpressionSyntax> RequirementExpressions(InvocationExpressionSyntax invocation)
    {
        if (invocation.ArgumentList.Arguments is not [var argument, ..])
            yield break;

        if (ObjectCreations.Unwrap(argument.Expression) is not LambdaExpressionSyntax lambda)
        {
            yield return argument.Expression;
            yield break;
        }

        if (lambda.ExpressionBody is { } body)
        {
            yield return body;
            yield break;
        }

        foreach (var ret in lambda.Block?.DescendantNodes(node => node is not AnonymousFunctionExpressionSyntax and not LocalFunctionStatementSyntax)
                     .OfType<ReturnStatementSyntax>() ?? [])
        {
            if (ret.Expression != null)
                yield return ret.Expression;
        }
    }

    /// <summary>Registrations of filters and transformers that run on the finished document or operation.</summary>
    private static readonly string[] FilterRegistrations =
    [
        "DocumentFilter", "OperationFilter", "AddDocumentFilterInstance", "AddOperationFilterInstance",
        "AddDocumentTransformer", "AddOperationTransformer",
    ];

    /// <summary>
    /// One warning per document or operation filter (or <c>AddOpenApi</c> transformer) the walk reached,
    /// when no security requirement is read: such a filter may set the requirements at run time, which
    /// static reading does not see.
    /// </summary>
    private static void WarnFiltersWithoutRequirements(
        IReadOnlyList<ActionRuns> reached, SourceAnalysisContext context, Action<ExtractionDiagnostic>? onDiagnostic)
    {
        var filters = reached
            .Where(a => a.Action is { Kind: ActionKind.Filter, Node: InvocationExpressionSyntax })
            .Select(a => (InvocationExpressionSyntax)a.Action.Node)
            .Distinct()
            .ToList();
        foreach (var method in FilterRegistrations)
        foreach (var invocation in filters.Where(i => InvocationMatcher.GetSimpleMethodName(i.Expression) == method))
        {
            var filter = invocation.Expression switch
            {
                MemberAccessExpressionSyntax { Name: GenericNameSyntax generic } => generic.TypeArgumentList.Arguments.ToString(),
                GenericNameSyntax generic => generic.TypeArgumentList.Arguments.ToString(),
                _ => invocation.ArgumentList.Arguments.FirstOrDefault()?.Expression.ToString() ?? string.Empty,
            };
            var where = SourceLocations.Of(invocation, context);
            DiagnosticBag.Deliver(onDiagnostic, new ExtractionDiagnostic
            {
                Code           = ExtractionDiagnosticCodes.SecurityRequirementsMayComeFromFilter,
                Message        = $"{where}: {method} registers {filter}, and no AddSecurityRequirement is read: if the filter sets " +
                                 "security requirements at run time, the document does not have them.",
                Feature        = "security",
                SourceLocation = where,
                Subjects       = [method, filter],
            });
        }
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Object-initializer parsing
    // ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The draft of an <c>OpenApiSecurityScheme</c> from the view of the arguments of an
    /// <c>AddSecurityDefinition("Name", scheme)</c> call, in either version of the view: the creation written
    /// at the call, or the object several statements built (US-5). Reading never throws: what the scheme lacks
    /// is kept in the draft and decided when it is evaluated. <see langword="null"/> when the second argument
    /// is not a scheme at all (no argument, a creation of another type).
    /// </summary>
    private static SchemeDraft? DraftOf(
        IReadOnlyList<ObjectView> args, CSharpCompilation? compilation, Func<ExpressionSyntax, ExpressionSyntax> resolve)
    {
        if (args.Count < 2)
            return null;

        // A value the walk did not compute — a variable passed by reference or chosen by a condition, an object
        // that went to code the tool does not read — keeps the scheme out, at the place it stopped being known.
        var view = args[1];
        if (view.Failure is { } failure)
            return SchemeDraft.NotComputed(failure.Place);

        // The second argument is new OpenApiSecurityScheme { … }, the target-typed new() { … } (the parameter is
        // an OpenApiSecurityScheme), or the object a variable holds; loose type check on the explicit form.
        // Anything else (a call) cannot be read: the scheme is omitted with a warning.
        if (view.Creation is not { } objCreation)
            return SchemeDraft.NotComputed(null);

        if (!ObjectCreations.Creates(objCreation, name => name.Contains("SecurityScheme", StringComparison.Ordinal)))
            return null;

        return ParseObjectInitializer(view, compilation, resolve);
    }

    /// <summary>A descriptive field left out of a scheme: its name, the value as written, and the place of the warning.</summary>
    internal sealed record SkippedField(string Field, ExpressionSyntax Value, SyntaxNode Place);

    /// <summary>The members of a scheme whose value decides what the scheme is, or that OpenAPI needs: one not known keeps the scheme out.</summary>
    private static readonly HashSet<string> RequiredMembers = new(StringComparer.Ordinal)
    {
        "Type", "In", "Scheme", "Name", "Flows", "OpenIdConnectUrl", "OAuth2MetadataUrl", "Deprecated",
    };

    /// <summary>
    /// Reads the members of an <c>OpenApiSecurityScheme</c> into a draft: those of its initializer, or those
    /// several statements wrote. Descriptive values that are not literals are skipped. The values an OAuth2 or
    /// OpenID Connect scheme needs — <c>Flows</c> (every flow, its URLs and scopes), <c>OpenIdConnectUrl</c> —
    /// and <c>OAuth2MetadataUrl</c> / <c>Deprecated</c> must be resolved statically; each address a flag can set
    /// (<c>authorizationUrl</c>, <c>tokenUrl</c>, <c>refreshUrl</c>, <c>openIdConnectUrl</c>) is kept as a slot
    /// with its state, so a flag can replace it before the draft is evaluated.
    /// </summary>
    private static SchemeDraft? ParseObjectInitializer(ObjectView view, CSharpCompilation? compilation, Func<ExpressionSyntax, ExpressionSyntax> resolve)
    {
        if (view.Version == ObjectViewVersion.Initializer && view.Creation?.Initializer == null)
            return null;

        var scheme = new OpenApiSecurityScheme();
        var issues = new ParseIssues { Resolve = resolve, Compilation = compilation };
        UrlSlot? openIdConnect = null;

        foreach (var member in view.Members)
        {
            var propName = member.Name;
            // A field the walk did not compute (written under a condition, US-5): a descriptive one is left out,
            // the address a flag can set is a slot not computed, any other keeps the scheme out.
            if (member.Value.Failure is { } failed && propName != "OpenIdConnectUrl")
            {
                if (propName is "BearerFormat" or "Description")
                    issues.SkippedFields.Add(new SkippedField(propName, member.Value.Expression, failed.Place));
                else if (RequiredMembers.Contains(propName))
                    issues.NotComputed(failed);
                continue;
            }

            // A parameter of a helper is the argument of its call on the path of the definition.
            var value = issues.Scalar(member.Value);

            switch (propName)
            {
                // Type, In, Name and Scheme decide what the scheme is: one that cannot be resolved
                // statically keeps the whole scheme out (a scheme without them is not the one served).
                case "Type":
                    scheme.Type = ParseSecuritySchemeType(value);
                    if (scheme.Type == null && !IsNoValue(value))
                        issues.Unresolved = true;
                    break;

                case "In":
                    scheme.In = ParseParameterLocation(value);
                    if (scheme.In == null && !IsNoValue(value))
                        issues.Unresolved = true;
                    break;

                case "Scheme":
                    scheme.Scheme = RequiredString(value, compilation, issues);
                    break;

                case "Name":
                    scheme.Name = RequiredString(value, compilation, issues);
                    break;

                // Descriptive values: one that cannot be resolved statically is left out with a warning.
                case "BearerFormat":
                    scheme.BearerFormat = DescriptiveString("BearerFormat", value, compilation, issues);
                    break;

                case "Description":
                    scheme.Description = DescriptiveString("Description", value, compilation, issues);
                    break;

                case "Flows":
                    scheme.Flows = ParseFlows(member.Value, compilation, issues);
                    break;

                case "OpenIdConnectUrl":
                    issues.Forget(s => s.Flow == null);
                    openIdConnect = ParseSlot(member.Value, OpenIdConnectUrlFlag, flow: null, propName, issues);
                    break;

                case "OAuth2MetadataUrl":
                    scheme.OAuth2MetadataUrl = ParseUri(member.Value, compilation, issues);
                    break;

                case "Deprecated":
                    if (IsNoValue(value))
                        scheme.Deprecated = false;
                    else if (value is LiteralExpressionSyntax deprecated
                        && (deprecated.IsKind(SyntaxKind.TrueLiteralExpression) || deprecated.IsKind(SyntaxKind.FalseLiteralExpression)))
                        scheme.Deprecated = deprecated.IsKind(SyntaxKind.TrueLiteralExpression);
                    else
                        issues.Unresolved = true;
                    break;
            }
        }

        // The address of OpenID Connect is a slot whether the declaration writes it or not: a flag may give it.
        if (openIdConnect == null)
            issues.Slots.Add(openIdConnect = new UrlSlot(OpenIdConnectUrlFlag, null, "OpenIdConnectUrl"));

        // After the object went to code the tool does not read, what was not written again is not known: a member the
        // scheme needs keeps it out, a descriptive one is left out with its warning, the address is a slot not
        // computed — a flag may still give it (US-5: the members written after are known).
        if (view.UnwrittenFailure is { } escaped)
        {
            var written = view.Members.Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
            string[] needed = scheme.Type switch
            {
                null                          => ["Type"],
                SecuritySchemeType.ApiKey     => ["Name", "In"],
                SecuritySchemeType.Http       => ["Scheme"],
                SecuritySchemeType.OAuth2     => ["Flows"],
                _                             => [],
            };
            if (needed.Any(m => !written.Contains(m)))
                issues.NotComputed(escaped);
            // The metadata address of OAuth 2 and Deprecated are values the scheme needs resolved (no flag sets them, and
            // a write of them the tool does not compute keeps the scheme out too): not written again, they are not
            // known — the unread code may have set them — and the scheme stays out.
            if (scheme.Type == SecuritySchemeType.OAuth2 && !written.Contains("OAuth2MetadataUrl"))
                issues.NotComputed(escaped);
            if (!written.Contains("Deprecated"))
                issues.NotComputed(escaped);
            foreach (var descriptive in new[] { "Description", "BearerFormat" }.Where(m => !written.Contains(m)))
                issues.SkippedFields.Add(new SkippedField(descriptive, view.Expression, escaped.Place));
            if (scheme.Type == SecuritySchemeType.OpenIdConnect && !written.Contains("OpenIdConnectUrl"))
            {
                openIdConnect.State = UrlState.NotComputed;
                openIdConnect.Place = escaped.Place;
            }
        }

        return new SchemeDraft(scheme, issues.Unresolved, issues.NotComputedAt, issues.Slots, issues.Invalids, issues.SkippedFields);
    }

    /// <summary>
    /// Why an address flag is not applied: the third subject of <c>security.url-flag-unused</c>; for
    /// <see cref="SchemeOmitted"/> a fourth gives the cause.
    /// </summary>
    internal enum UnusedFlagReason
    {
        /// <summary>No definition of the document has the name.</summary>
        NoScheme,

        /// <summary>The scheme is of another type: an address of OAuth 2 on a scheme that is not oauth2, <c>--openid-connect-url</c> on one that is not openIdConnect.</summary>
        OtherType,

        /// <summary>The OAuth 2 scheme has no flow that has the field.</summary>
        NoFlow,

        /// <summary>The value is not a URI reference.</summary>
        NotUri,

        /// <summary>The scheme is not in the document for another reason: a value it needs is not computed, its name is not known.</summary>
        SchemeOmitted,
    }

    /// <summary>The token of <paramref name="reason"/> in the subjects of the warning.</summary>
    private static string TokenOf(UnusedFlagReason reason) => reason switch
    {
        UnusedFlagReason.NoScheme      => "no-scheme",
        UnusedFlagReason.OtherType     => "other-type",
        UnusedFlagReason.NoFlow        => "no-flow",
        UnusedFlagReason.NotUri        => "not-uri",
        _                              => "scheme-omitted",
    };

    /// <summary>
    /// <c>security.url-flag-unused</c> for <paramref name="flag"/>: the flag, the scheme and the reason — for a scheme
    /// omitted for another reason, then its cause (<paramref name="detail"/>) — never the address; located at the
    /// scheme when the document has it.
    /// </summary>
    private static void WarnUnusedFlag(Action<ExtractionDiagnostic>? onDiagnostic, SecurityUrlFlag flag, UnusedFlagReason reason, bool inDocument, string? detail = null)
    {
        var why = reason switch
        {
            UnusedFlagReason.NoScheme  => "the document defines no security scheme of that name",
            UnusedFlagReason.OtherType => flag.Flag == OpenIdConnectUrlFlag ? "the scheme is not an OpenID Connect scheme" : "the scheme is not an OAuth 2 scheme",
            UnusedFlagReason.NoFlow    => "the scheme has no OAuth 2 flow with that address",
            UnusedFlagReason.NotUri    => "the value is not a URI reference",
            _                          => detail switch
            {
                "name-unknown"       => "the name of the scheme is not known (a definition that may run comes first)",
                "not-reached"        => "the extraction stopped at an earlier scheme before this one",
                "value-not-computed" => "the scheme needs a value that cannot be resolved statically",
                "invalid-uri"        => "the scheme has another address that is not a URI reference",
                { } missing when missing.StartsWith("missing-", StringComparison.Ordinal) => $"the scheme lacks {missing["missing-".Length..]}, which OpenAPI requires",
                { } flags when flags.StartsWith("--", StringComparison.Ordinal) => $"another address of the scheme is not computed (set it with {flags.Replace(",", " / ")})",
                _                    => "the scheme is omitted for another reason",
            },
        };
        DiagnosticBag.Deliver(onDiagnostic, new ExtractionDiagnostic
        {
            Code     = ExtractionDiagnosticCodes.SecurityUrlFlagUnused,
            Message  = $"{flag.Flag} for security scheme '{flag.Scheme}' is not applied: {why}.",
            Feature  = "security",
            Location = inDocument ? Validation.JsonPointerHelper.ForSecurityScheme(flag.Scheme) : null,
            Subjects = detail == null ? [flag.Flag, flag.Scheme, TokenOf(reason)] : [flag.Flag, flag.Scheme, TokenOf(reason), detail],
        });
    }

    /// <summary>The flag of the CLI that sets the address of an OpenID Connect scheme.</summary>
    internal const string OpenIdConnectUrlFlag = "--openid-connect-url";

    /// <summary>The flag of the CLI that sets <paramref name="member"/> of every OAuth2 flow that has it.</summary>
    internal static string? OAuthUrlFlag(string member) => member switch
    {
        "AuthorizationUrl" => "--oauth-authorization-url",
        "TokenUrl"         => "--oauth-token-url",
        "RefreshUrl"       => "--oauth-refresh-url",
        _                  => null,
    };

    /// <summary>The addresses each OAuth2 flow has by OpenAPI that a flag can set, by the member of the flows.</summary>
    internal static readonly IReadOnlyDictionary<string, string[]> FlowUrlMembers = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["Implicit"]            = ["AuthorizationUrl", "RefreshUrl"],
        ["Password"]            = ["TokenUrl", "RefreshUrl"],
        ["ClientCredentials"]   = ["TokenUrl", "RefreshUrl"],
        ["AuthorizationCode"]   = ["AuthorizationUrl", "TokenUrl", "RefreshUrl"],
        ["DeviceAuthorization"] = ["TokenUrl", "RefreshUrl"],
    };

    /// <summary>What an address of a scheme a flag can set holds in the code.</summary>
    internal enum UrlState
    {
        /// <summary>The code does not write it (or writes <c>null</c>).</summary>
        Absent,

        /// <summary>A literal or constant URI reference.</summary>
        Computed,

        /// <summary>A value that cannot be resolved statically.</summary>
        NotComputed,

        /// <summary>A literal or constant that is not a URI reference.</summary>
        Invalid,
    }

    /// <summary>
    /// An address of a scheme a flag of the CLI can set (US-6): the <c>authorizationUrl</c>, <c>tokenUrl</c> or
    /// <c>refreshUrl</c> of one flow, or the <c>openIdConnectUrl</c>, with what the code holds for it.
    /// </summary>
    internal sealed class UrlSlot(string flag, OpenApiOAuthFlow? flow, string member)
    {
        /// <summary>The flag that sets it.</summary>
        public string Flag { get; } = flag;

        /// <summary>The flow it belongs to; <see langword="null"/> for the address of OpenID Connect.</summary>
        public OpenApiOAuthFlow? Flow { get; } = flow;

        /// <summary>The member: <c>AuthorizationUrl</c>, <c>TokenUrl</c>, <c>RefreshUrl</c>, <c>OpenIdConnectUrl</c>.</summary>
        public string Member { get; } = member;

        /// <summary>What the code holds.</summary>
        public UrlState State { get; set; }

        /// <summary>The address when <see cref="UrlState.Computed"/>.</summary>
        public Uri? Value { get; set; }

        /// <summary>The text when <see cref="UrlState.Invalid"/>.</summary>
        public string? Text { get; set; }

        /// <summary>Where the walk stopped computing it, when <see cref="UrlState.NotComputed"/> for that reason.</summary>
        public SyntaxNode? Place { get; set; }
    }

    /// <summary>
    /// A scheme as its definition gives it, before it is decided: the members read, whether a value it needs is not
    /// computed (and where), the addresses a flag can set, the literal addresses that are not URI references in
    /// the order they are read, and the descriptive fields left out.
    /// </summary>
    internal sealed record SchemeDraft(
        OpenApiSecurityScheme? Scheme, bool Unresolved, SyntaxNode? NotComputedAt,
        IReadOnlyList<UrlSlot> Slots, IReadOnlyList<object> Invalids, IReadOnlyList<SkippedField> SkippedFields)
    {
        /// <summary>A draft whose value is not computed at all: the scheme is omitted.</summary>
        public static SchemeDraft NotComputed(SyntaxNode? place) => new(null, true, place, [], [], []);
    }

    /// <summary>What a draft gives once evaluated: a scheme to write, an omitted one, one with an invalid URI, an error, or nothing.</summary>
    private sealed record DraftOutcome(
        OpenApiSecurityScheme? Scheme = null, bool NotStatic = false, IReadOnlyList<string>? NotStaticFlags = null, SyntaxNode? NotComputedAt = null,
        string? InvalidUri = null, OpenApiExtractionException? Fatal = null, IReadOnlyList<SkippedField>? SkippedFields = null)
    {
        public static DraftOutcome Nothing { get; } = new();
    }

    /// <summary>
    /// Decides a draft, as reading the definition decided it before drafts existed: a value it needs that is not
    /// computed — an address included — omits it, naming the flag of each address not computed; a scheme without
    /// a type is nothing; a literal that is not a URI reference omits it; then the errors no OpenAPI document can
    /// hold (OAuth2 without flows, a flow without the address OpenAPI requires, OpenID Connect without its URL).
    /// The addresses of the slots are written into the scheme first.
    /// </summary>
    private static DraftOutcome Evaluate(SchemeDraft? draft, string schemeName)
    {
        if (draft == null)
            return DraftOutcome.Nothing;

        foreach (var slot in draft.Slots)
        {
            var value = slot.State == UrlState.Computed ? slot.Value : null;
            if (slot.Flow is { } flow)
            {
                switch (slot.Member)
                {
                    case "AuthorizationUrl": flow.AuthorizationUrl = value; break;
                    case "TokenUrl":         flow.TokenUrl = value; break;
                    case "RefreshUrl":       flow.RefreshUrl = value; break;
                }
            }
            else if (draft.Scheme != null)
                draft.Scheme.OpenIdConnectUrl = value;
        }

        var notComputed = draft.Slots.Where(s => s.State == UrlState.NotComputed).ToList();
        if (draft.Unresolved || notComputed.Count > 0)
            return new DraftOutcome(NotStatic: true, NotStaticFlags: [.. notComputed.Select(s => s.Flag).Distinct(StringComparer.Ordinal)],
                NotComputedAt: draft.NotComputedAt ?? notComputed.Select(s => s.Place).FirstOrDefault(p => p != null));

        // A scheme without a Type is not useful — skip it.
        if (draft.Scheme is not { Type: not null } scheme)
            return DraftOutcome.Nothing;

        if (draft.Invalids.Select(i => i switch { string text => text, UrlSlot { State: UrlState.Invalid } slot => slot.Text, _ => null })
                .FirstOrDefault(t => t != null) is { } invalid)
            return new DraftOutcome(InvalidUri: invalid);

        try
        {
            RequireAddresses(scheme, schemeName);
        }
        catch (OpenApiExtractionException fatal)
        {
            return new DraftOutcome(Fatal: fatal);
        }

        return new DraftOutcome(Scheme: scheme, SkippedFields: draft.SkippedFields);
    }

    /// <summary>The values OpenAPI requires of a fully known scheme: the flows of OAuth2 and their addresses, the URL of OpenID Connect.</summary>
    private static void RequireAddresses(OpenApiSecurityScheme scheme, string schemeName)
    {
        if (scheme.Type == SecuritySchemeType.OAuth2
            && scheme.Flows is not { Implicit: not null } and not { Password: not null } and not { ClientCredentials: not null }
                and not { AuthorizationCode: not null } and not { DeviceAuthorization: not null })
        {
            throw new OpenApiExtractionException(
                $"Security scheme '{schemeName}' is declared as OAuth2 without flows: OpenAPI requires 'flows' " +
                "for an oauth2 scheme. Set Flows = new OpenApiOAuthFlows { … } in AddSecurityDefinition.",
                "Microsoft.OpenApi.OpenApiSecurityScheme", "Flows");
        }

        if (scheme.Type == SecuritySchemeType.OAuth2)
            RequireFlowUrls(scheme.Flows!, schemeName);

        if (scheme.Type == SecuritySchemeType.OpenIdConnect && scheme.OpenIdConnectUrl == null)
        {
            throw new OpenApiExtractionException(
                $"Security scheme '{schemeName}' is declared as OpenID Connect without OpenIdConnectUrl: OpenAPI " +
                "requires 'openIdConnectUrl' for an openIdConnect scheme.",
                "Microsoft.OpenApi.OpenApiSecurityScheme", "OpenIdConnectUrl");
        }
    }

    /// <summary>
    /// Every flow of a fully known OAuth2 declaration must have the URLs OpenAPI requires for it:
    /// <c>implicit</c> an authorization URL, <c>password</c> and <c>clientCredentials</c> a token URL,
    /// <c>authorizationCode</c> both, <c>deviceAuthorization</c> a device authorization URL and a token
    /// URL (OpenAPI 3.2). A missing one is an extraction error naming the scheme, the flow and the member.
    /// </summary>
    private static void RequireFlowUrls(OpenApiOAuthFlows flows, string schemeName)
    {
        void Require(OpenApiOAuthFlow? flow, string flowName, string member, Uri? value)
        {
            if (flow != null && value == null)
                throw new OpenApiExtractionException(
                    $"Security scheme '{schemeName}': the {flowName} OAuth2 flow has no {member}, which OpenAPI requires for it.",
                    "Microsoft.OpenApi.OpenApiOAuthFlow", member);
        }

        Require(flows.Implicit, "implicit", "AuthorizationUrl", flows.Implicit?.AuthorizationUrl);
        Require(flows.Password, "password", "TokenUrl", flows.Password?.TokenUrl);
        Require(flows.ClientCredentials, "clientCredentials", "TokenUrl", flows.ClientCredentials?.TokenUrl);
        Require(flows.AuthorizationCode, "authorizationCode", "AuthorizationUrl", flows.AuthorizationCode?.AuthorizationUrl);
        Require(flows.AuthorizationCode, "authorizationCode", "TokenUrl", flows.AuthorizationCode?.TokenUrl);
        Require(flows.DeviceAuthorization, "deviceAuthorization", "DeviceAuthorizationUrl", flows.DeviceAuthorization?.DeviceAuthorizationUrl);
        Require(flows.DeviceAuthorization, "deviceAuthorization", "TokenUrl", flows.DeviceAuthorization?.TokenUrl);
    }

    /// <summary>
    /// Whether the constructor arguments of a collection creation leave it empty before its initializer:
    /// none, an integer capacity, or a <c>StringComparer</c>. Any other argument (another collection to
    /// copy) makes the content unknown.
    /// </summary>
    private static bool OnlyCapacityOrComparer(BaseObjectCreationExpressionSyntax creation) =>
        creation.ArgumentList?.Arguments.All(argument => argument.Expression switch
        {
            LiteralExpressionSyntax literal => literal.IsKind(SyntaxKind.NumericLiteralExpression),
            MemberAccessExpressionSyntax { Expression: var owner } => owner.ToString().EndsWith("StringComparer", StringComparison.Ordinal),
            _ => false,
        }) ?? true;

    /// <summary>What reading a security scheme initializer found that keeps the scheme or a field of it out of the document.</summary>
    private sealed class ParseIssues
    {
        /// <summary>A value that cannot be resolved statically (a variable, a call).</summary>
        public bool Unresolved { get; set; }

        /// <summary>
        /// The value an expression stands for at the place of the definition: a parameter of a helper is the
        /// argument of its call, at every depth of the initializer.
        /// </summary>
        public Func<ExpressionSyntax, ExpressionSyntax> Resolve { get; init; } = static e => e;

        /// <summary>The first literal or constant URL that is not a URI reference.</summary>
        public string? InvalidUri { get; set; }

        /// <summary>The compilation the constants are folded through.</summary>
        public CSharpCompilation? Compilation { get; init; }

        /// <summary>Descriptive fields left out because their value cannot be resolved statically.</summary>
        public List<SkippedField> SkippedFields { get; } = [];

        /// <summary>The addresses a flag can set, as the code holds them.</summary>
        public List<UrlSlot> Slots { get; } = [];

        /// <summary>The literal addresses that are not URI references, in the order they are read: a text, or a slot.</summary>
        public List<object> Invalids { get; } = [];

        /// <summary>Drops the slots <paramref name="written"/> selects: a later write of the same address replaces them.</summary>
        public void Forget(Predicate<UrlSlot> written)
        {
            Slots.RemoveAll(written);
            Invalids.RemoveAll(i => i is UrlSlot slot && written(slot));
        }

        /// <summary>Where the walk stopped computing the first value the scheme needs (US-5), if that is why it is unresolved.</summary>
        public SyntaxNode? NotComputedAt { get; private set; }

        /// <summary>A value the scheme needs is not computed: unresolved, at the place of <paramref name="failure"/>.</summary>
        public void NotComputed(FailedValue failure)
        {
            Unresolved = true;
            NotComputedAt ??= failure.Place;
        }

        /// <summary>
        /// The expression a scalar <paramref name="view"/> is read from, a parameter of a helper resolved by the call
        /// path of the definition: as written, or the expression the walk computed (which may still name one).
        /// </summary>
        public ExpressionSyntax Scalar(ObjectView view) => Resolve(view.Value);

        /// <summary>
        /// <paramref name="view"/> with its helper parameters resolved, as <paramref name="resolved"/>; whether it is
        /// computed — a value the walk did not compute, or an object that went to code the tool does not read,
        /// marks the issues unresolved.
        /// </summary>
        public bool Computed(ObjectView view, out ObjectView resolved)
        {
            resolved = view.Version == ObjectViewVersion.Initializer ? ObjectView.Of(Resolve(view.Expression)) : view;
            if (resolved.Failure is not { } failure)
                return true;
            NotComputed(failure);
            return false;
        }
    }

    /// <summary>
    /// A string the scheme needs (<c>Name</c>, <c>Scheme</c>): a literal or a constant; <c>null</c> /
    /// <c>default</c> is a known absence; anything else marks <paramref name="issues"/> unresolved.
    /// </summary>
    private static string? RequiredString(ExpressionSyntax value, CSharpCompilation? compilation, ParseIssues issues)
    {
        if (IsNoValue(value))
            return null;
        var text = InvocationMatcher.GetStringValue(value, compilation);
        if (text == null)
            issues.Unresolved = true;
        return text;
    }

    /// <summary>
    /// A descriptive string (<c>Description</c>, <c>BearerFormat</c>): a literal or a constant; anything
    /// else but <c>null</c> / <c>default</c> is recorded in <paramref name="issues"/> and left out.
    /// </summary>
    private static string? DescriptiveString(string field, ExpressionSyntax value, CSharpCompilation? compilation, ParseIssues issues)
    {
        if (IsNoValue(value))
            return null;
        var text = InvocationMatcher.GetStringValue(value, compilation);
        if (text == null)
            issues.SkippedFields.Add(new SkippedField(field, value, value));
        return text;
    }

    /// <summary>
    /// Whether <paramref name="value"/> is <c>null</c>, <c>default</c> or <c>default(T)</c>: a known absence
    /// of a value, not a value that cannot be resolved.
    /// </summary>
    private static bool IsNoValue(ExpressionSyntax value)
    {
        while (value is ParenthesizedExpressionSyntax paren)
            value = paren.Expression;
        return value is LiteralExpressionSyntax literal
                   && (literal.IsKind(SyntaxKind.NullLiteralExpression) || literal.IsKind(SyntaxKind.DefaultLiteralExpression))
               || value is DefaultExpressionSyntax;
    }

    /// <summary>The object creation <c>new T { … }</c> / <c>new() { … }</c> behind <paramref name="value"/>, if it is one.</summary>
    private static BaseObjectCreationExpressionSyntax? Creation(ExpressionSyntax value)
    {
        while (value is ParenthesizedExpressionSyntax paren)
            value = paren.Expression;
        return value as BaseObjectCreationExpressionSyntax;
    }

    /// <summary>
    /// <c>new OpenApiOAuthFlows { Implicit = …, Password = …, ClientCredentials = …, AuthorizationCode = …,
    /// DeviceAuthorization = … }</c>, or the object several statements built; anything else marks
    /// <paramref name="issues"/> unresolved.
    /// </summary>
    private static OpenApiOAuthFlows? ParseFlows(ObjectView view, CSharpCompilation? compilation, ParseIssues issues)
    {
        if (!issues.Computed(view, out var resolved))
            return null;
        if (IsNoValue(resolved.Value))
            return null; // known: no flows

        if (!resolved.IsObject)
        {
            issues.Unresolved = true;
            return null;
        }

        // After the flows went to code the tool does not read, a flow not written again may be there or not.
        if (resolved.UnwrittenFailure is { } escapedFlows
            && FlowUrlMembers.Keys.Any(f => resolved.Member(f) == null))
            issues.NotComputed(escapedFlows);

        var flows = new OpenApiOAuthFlows();
        foreach (var member in resolved.Members)
        {
            switch (member.Name)
            {
                case "Implicit":            flows.Implicit = ParseFlow(member.Value, member.Name, compilation, issues); break;
                case "Password":            flows.Password = ParseFlow(member.Value, member.Name, compilation, issues); break;
                case "ClientCredentials":   flows.ClientCredentials = ParseFlow(member.Value, member.Name, compilation, issues); break;
                case "AuthorizationCode":   flows.AuthorizationCode = ParseFlow(member.Value, member.Name, compilation, issues); break;
                case "DeviceAuthorization": flows.DeviceAuthorization = ParseFlow(member.Value, member.Name, compilation, issues); break;
            }
        }

        return flows;
    }

    /// <summary>
    /// <c>new OpenApiOAuthFlow { AuthorizationUrl, TokenUrl, RefreshUrl, DeviceAuthorizationUrl, Scopes }</c>, or
    /// the object several statements built; a value that is not a literal (or an in-project constant) marks
    /// <paramref name="issues"/> unresolved.
    /// </summary>
    private static OpenApiOAuthFlow? ParseFlow(ObjectView view, string flowName, CSharpCompilation? compilation, ParseIssues issues)
    {
        if (!issues.Computed(view, out var resolved))
            return null;
        if (IsNoValue(resolved.Value))
            return null; // known: no such flow

        if (!resolved.IsObject)
        {
            issues.Unresolved = true;
            return null;
        }

        // The addresses OpenAPI gives this flow are slots a flag can set, written or not; any other is read as it is.
        var flow = new OpenApiOAuthFlow();
        var slotted = FlowUrlMembers.TryGetValue(flowName, out var members) ? members : [];
        foreach (var member in resolved.Members)
        {
            if (slotted.Contains(member.Name, StringComparer.Ordinal))
            {
                issues.Forget(s => s.Flow == flow && s.Member == member.Name);
                ParseSlot(member.Value, OAuthUrlFlag(member.Name)!, flow, member.Name, issues);
                continue;
            }

            switch (member.Name)
            {
                case "AuthorizationUrl":       flow.AuthorizationUrl = ParseUri(member.Value, compilation, issues); break;
                case "TokenUrl":               flow.TokenUrl = ParseUri(member.Value, compilation, issues); break;
                case "RefreshUrl":             flow.RefreshUrl = ParseUri(member.Value, compilation, issues); break;
                case "DeviceAuthorizationUrl": flow.DeviceAuthorizationUrl = ParseUri(member.Value, compilation, issues); break;
                case "Scopes":                 flow.Scopes = ParseScopes(member.Value, compilation, issues); break;
            }
        }

        foreach (var member in slotted)
        {
            if (!issues.Slots.Any(s => s.Flow == flow && s.Member == member))
                issues.Slots.Add(new UrlSlot(OAuthUrlFlag(member)!, flow, member));
        }

        // After the flow went to code the tool does not read, an address not written again is a slot not computed (a
        // flag may give it); the scopes and the device address not written again are not known.
        if (resolved.UnwrittenFailure is { } escaped)
        {
            foreach (var slot in issues.Slots.Where(s => s.Flow == flow && resolved.Member(s.Member) == null))
            {
                slot.State = UrlState.NotComputed;
                slot.Place = escaped.Place;
            }
            if (resolved.Member("Scopes") == null || flowName == "DeviceAuthorization" && resolved.Member("DeviceAuthorizationUrl") == null)
                issues.NotComputed(escaped);
        }

        // OpenAPI requires the scopes map; a flow that names none has an empty one.
        flow.Scopes ??= new Dictionary<string, string>(StringComparer.Ordinal);
        return flow;
    }

    /// <summary>
    /// <c>new Uri("…")</c> (or <c>new("…")</c>, an optional <c>UriKind</c>) with a literal or in-project
    /// constant string; anything else marks <paramref name="issues"/> unresolved.
    /// </summary>
    private static Uri? ParseUri(ObjectView view, CSharpCompilation? compilation, ParseIssues issues)
    {
        if (!issues.Computed(view, out var resolved))
            return null;
        var value = resolved.Value;
        if (IsNoValue(value))
            return null; // known: no URL

        if (Creation(value) is not { ArgumentList.Arguments: [var first, ..] }
            || InvocationMatcher.GetStringValue(issues.Resolve(first.Expression), compilation) is not { } text)
        {
            issues.Unresolved = true;
            return null;
        }

        // A known string that is not a URI reference is not an unresolved value: reported on its own.
        if (!Versioning.DocumentMetadata.IsUriReference(text) || !Uri.TryCreate(text, UriKind.RelativeOrAbsolute, out var uri))
        {
            issues.InvalidUri ??= text;
            issues.Invalids.Add(text);
            return null;
        }

        return uri;
    }

    /// <summary>
    /// An address a flag can set, read as <see cref="ParseUri"/> reads one but kept as a slot with its state
    /// instead of deciding the scheme: absent, computed, not computed (and where), or a literal that is not a
    /// URI reference.
    /// </summary>
    private static UrlSlot ParseSlot(ObjectView view, string flag, OpenApiOAuthFlow? flow, string member, ParseIssues issues)
    {
        var slot = new UrlSlot(flag, flow, member);
        issues.Slots.Add(slot);
        var resolved = view.Version == ObjectViewVersion.Initializer ? ObjectView.Of(issues.Resolve(view.Expression)) : view;
        if ((resolved.Failure ?? resolved.UnwrittenFailure) is { } failure)
        {
            slot.State = UrlState.NotComputed;
            slot.Place = failure.Place;
            return slot;
        }

        var value = resolved.Value;
        if (IsNoValue(value))
            return slot; // known: no URL

        if (Creation(value) is not { ArgumentList.Arguments: [var first, ..] }
            || InvocationMatcher.GetStringValue(issues.Resolve(first.Expression), compilation: issues.Compilation) is not { } text)
        {
            slot.State = UrlState.NotComputed;
            return slot;
        }

        if (!Versioning.DocumentMetadata.IsUriReference(text) || !Uri.TryCreate(text, UriKind.RelativeOrAbsolute, out var uri))
        {
            slot.State = UrlState.Invalid;
            slot.Text = text;
            issues.Invalids.Add(slot);
            return slot;
        }

        slot.State = UrlState.Computed;
        slot.Value = uri;
        return slot;
    }

    /// <summary>
    /// <c>new Dictionary&lt;string, string&gt; { ["scope"] = "description", { "scope", "description" } }</c>
    /// with literal or constant strings, or a dictionary several statements filled (<c>Scopes["scope"] = …</c>,
    /// <c>Scopes.Add(…)</c>); anything else marks <paramref name="issues"/> unresolved.
    /// </summary>
    private static Dictionary<string, string>? ParseScopes(ObjectView view, CSharpCompilation? compilation, ParseIssues issues)
    {
        if (!issues.Computed(view, out var resolved))
            return null;
        if (IsNoValue(resolved.Value))
            return null; // known: no scopes (written as the empty map)

        // A constructor copying another dictionary is unknown; a capacity or a comparer is still empty.
        if (resolved.Creation is not { } creation || !OnlyCapacityOrComparer(creation))
        {
            issues.Unresolved = true;
            return null;
        }

        if (resolved.EntriesFailure is { } entriesFailure)
        {
            issues.NotComputed(entriesFailure);
            return null;
        }

        var scopes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in resolved.Entries)
        {
            // An entry the walk did not compute (written under a condition) keeps the scheme out at its write.
            if ((entry.Key?.Failure ?? entry.Value?.Failure) is { } failed)
            {
                issues.NotComputed(failed);
                return null;
            }

            if (entry is not { Key: { } key, Value: { } description }
                || key.Failure != null || description.Failure != null
                || InvocationMatcher.GetStringValue(issues.Scalar(key), compilation) is not { } scope
                || InvocationMatcher.GetStringValue(issues.Scalar(description), compilation) is not { } text)
            {
                issues.Unresolved = true;
                return null;
            }

            scopes[scope] = text;
        }

        return scopes;
    }

    /// <summary>
    /// Maps a syntax expression like <c>SecuritySchemeType.Http</c> to the
    /// corresponding <see cref="SecuritySchemeType"/> value, or null if unrecognised.
    /// Handles FQN-prefixed forms such as <c>Microsoft.OpenApi.SecuritySchemeType.Http</c>.
    /// </summary>
    private static SecuritySchemeType? ParseSecuritySchemeType(ExpressionSyntax expr)
    {
        var (typeName, memberName) = GetEnumReference(expr);
        if (typeName != "SecuritySchemeType" || memberName == null) return null;
        return memberName switch
        {
            "ApiKey"        => SecuritySchemeType.ApiKey,
            "Http"          => SecuritySchemeType.Http,
            "OAuth2"        => SecuritySchemeType.OAuth2,
            "OpenIdConnect" => SecuritySchemeType.OpenIdConnect,
            "MutualTLS"     => SecuritySchemeType.MutualTLS,
            _               => null,
        };
    }

    /// <summary>
    /// Maps a syntax expression like <c>ParameterLocation.Header</c> to the
    /// corresponding <see cref="Microsoft.OpenApi.ParameterLocation"/> value, or null if unrecognised.
    /// Handles FQN-prefixed forms such as <c>Microsoft.OpenApi.ParameterLocation.Header</c>.
    /// </summary>
    private static Microsoft.OpenApi.ParameterLocation? ParseParameterLocation(ExpressionSyntax expr)
    {
        var (typeName, memberName) = GetEnumReference(expr);
        if (typeName != "ParameterLocation" || memberName == null) return null;
        return memberName switch
        {
            "Query"  => Microsoft.OpenApi.ParameterLocation.Query,
            "Header" => Microsoft.OpenApi.ParameterLocation.Header,
            "Path"   => Microsoft.OpenApi.ParameterLocation.Path,
            "Cookie" => Microsoft.OpenApi.ParameterLocation.Cookie,
            _        => null,
        };
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Security requirement parsing
    // ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Attempts to extract scheme names from an <c>AddSecurityRequirement(...)</c> invocation.
    /// Returns an empty list when the pattern is too complex to parse reliably.
    /// </summary>
    /// <param name="invocation">The <c>AddSecurityRequirement</c> call.</param>
    /// <param name="compilation">
    /// Optional compilation used to resolve scheme names given as in-project
    /// <c>const string</c> members. Pass <see langword="null"/> to accept literals only.
    /// </param>
    private static IReadOnlyList<SecurityRequirementEntry> TryExtractRequirementSchemeNames(
        InvocationExpressionSyntax invocation,
        SourceAnalysisContext context,
        Action<ExtractionDiagnostic>? onDiagnostic)
    {
        var compilation = context.CompilationResult?.Compilation;
        // We look for scheme names (string literals or in-project string constants)
        // used as keys inside the object initializer.
        // Two patterns are supported (additive):
        //
        // Pattern A — OpenApiSecuritySchemeReference constructor arg (Microsoft.OpenApi 2.x):
        //   new OpenApiSecurityRequirement { { new OpenApiSecuritySchemeReference("Bearer"), [] } }
        //
        // Pattern B — OpenApiReference.Id named property (canonical Swashbuckle / Microsoft.OpenApi 1.x):
        //   new OpenApiSecurityRequirement {
        //     { new OpenApiSecurityScheme { Reference = new OpenApiReference { Id = "ApiKey",
        //                                                Type = ReferenceType.SecurityScheme } }, [] }
        //   }
        //
        // DescendantNodes() descends into lambda bodies, so lambda-factory patterns
        // AddSecurityRequirement(doc => new OpenApiSecurityRequirement { ... })
        // are handled without special-casing.

        var names = new List<SecurityRequirementEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void AddName(string name, SyntaxNode reference)
        {
            if (!string.IsNullOrWhiteSpace(name) && seen.Add(name))
                names.Add(new SecurityRequirementEntry(name, ScopesOf(reference, invocation, context, onDiagnostic)));
        }

        // ── Pattern A: referenceId argument of new OpenApiSecuritySchemeReference(...) ──
        // Only referenceId names a scheme; hostDocument and externalResource (a document
        // URI) are not scheme names. The argument may be a literal or an in-project const
        // (Consts.SchemeName); anything else is reported as skipped.
        // The target-typed form new("Name", …) stands as the key of a requirement entry, where the type
        // is OpenApiSecuritySchemeReference: { new("Name"), scopes } or [new("Name")] = scopes.
        foreach (var objCreation in invocation.ArgumentList.DescendantNodes()
            .OfType<BaseObjectCreationExpressionSyntax>())
        {
            var isReference = objCreation switch
            {
                ObjectCreationExpressionSyntax explicitCreation =>
                    GetUnqualifiedTypeName(explicitCreation.Type).Contains("SecuritySchemeReference", StringComparison.Ordinal),
                _ => IsRequirementKey(objCreation),
            };
            if (!isReference || objCreation.ArgumentList is not { Arguments.Count: > 0 })
                continue;

            var referenceIdArg = GetReferenceIdArgument(objCreation.ArgumentList);
            if (referenceIdArg == null)
                continue;

            var resolvedName = InvocationMatcher.GetStringValue(referenceIdArg, compilation);
            if (resolvedName == null)
                WarnNonLiteralRequirementSchemeName(onDiagnostic, referenceIdArg, context);
            else
                AddName(resolvedName, objCreation);
        }

        // ── Pattern B: Id = "<literal>" or Id = <const> inside an object initializer that
        //    also signals a security-scheme reference — either via Type = ReferenceType.SecurityScheme or
        //    because the containing ObjectCreation type text contains "OpenApiReference". ──
        foreach (var objCreation in invocation.ArgumentList.DescendantNodes()
            .OfType<BaseObjectCreationExpressionSyntax>())
        {
            if (objCreation.Initializer == null)
                continue;

            // Collect all assignments in this initializer.
            var assignments = objCreation.Initializer.Expressions
                .OfType<AssignmentExpressionSyntax>()
                .ToList();

            // Find the Id = <expr> assignment (C# forbids initializing a member twice).
            var idExpression = assignments
                .FirstOrDefault(a => a.Left is IdentifierNameSyntax lhs && lhs.Identifier.Text == "Id")
                ?.Right;

            if (idExpression == null)
                continue;

            // Gate: BOTH conditions must hold —
            //   1. The ObjectCreation type name contains "OpenApiReference", AND
            //   2. The same initializer contains Type = ReferenceType.SecurityScheme.
            // Using OR would let any OpenApiReference with an Id (e.g. a schema reference
            // inside AddSecurityRequirement) pollute the requirement list.
            // The target-typed form new() { … } is an OpenApiReference when it is the Reference of a scheme.
            bool isReferenceType = objCreation switch
            {
                ObjectCreationExpressionSyntax explicitCreation =>
                    GetUnqualifiedTypeName(explicitCreation.Type).Contains("OpenApiReference", StringComparison.Ordinal),
                _ => ObjectCreations.AssignedMember(objCreation) == "Reference",
            };

            bool hasSecuritySchemeType = assignments.Any(a =>
                a.Left is IdentifierNameSyntax l && l.Identifier.Text == "Type" &&
                a.Right.ToString().EndsWith(".SecurityScheme", StringComparison.Ordinal));

            if (!isReferenceType || !hasSecuritySchemeType)
                continue;

            // Id is a literal or an in-project const (Consts.SchemeName); anything else
            // cannot be resolved statically and is reported as skipped.
            var idValue = InvocationMatcher.GetStringValue(idExpression, compilation);
            if (idValue == null)
                WarnNonLiteralRequirementSchemeName(onDiagnostic, idExpression, context);
            else
                AddName(idValue, objCreation);
        }

        return names;
    }

    /// <summary>
    /// The scopes listed for the scheme reference <paramref name="reference"/> in its requirement: the
    /// value of its pair <c>{ key, scopes }</c> or <c>[key] = scopes</c>, where the key is the reference
    /// or the expression that contains it. Scopes are a collection expression, an array or a list
    /// initializer of literal or constant strings, or an empty array (<c>Array.Empty&lt;string&gt;()</c>,
    /// <c>new string[0]</c>); empty when the pair is not found. Scopes that are
    /// not literals are dropped with a warning.
    /// </summary>
    private static IReadOnlyList<string> ScopesOf(
        SyntaxNode reference, InvocationExpressionSyntax invocation, SourceAnalysisContext context, Action<ExtractionDiagnostic>? onDiagnostic)
    {
        var compilation = context.CompilationResult?.Compilation;
        for (var node = reference; node != null && node != invocation; node = node.Parent)
        {
            ExpressionSyntax? value = node.Parent switch
            {
                InitializerExpressionSyntax { RawKind: (int)SyntaxKind.ComplexElementInitializerExpression, Expressions: [var key, var scopeValue] }
                    when key == node => scopeValue,
                BracketedArgumentListSyntax { Parent: ImplicitElementAccessSyntax { Parent: AssignmentExpressionSyntax indexed } }
                    when node is ArgumentSyntax => indexed.Right,
                _ => null,
            };
            if (value == null)
                continue;

            // Every element must be known: a spread (..other) or a constructor copying another collection
            // (new List<string>(other)) makes the list unknown; a capacity is still an empty list.
            IEnumerable<ExpressionSyntax>? items = value switch
            {
                CollectionExpressionSyntax collection when collection.Elements.All(e => e is ExpressionElementSyntax)
                    => collection.Elements.Cast<ExpressionElementSyntax>().Select(e => e.Expression),
                ArrayCreationExpressionSyntax { Initializer: { } array } => array.Expressions,
                ArrayCreationExpressionSyntax { Initializer: null } sized when IsZeroLength(sized) => [],
                ImplicitArrayCreationExpressionSyntax { Initializer: { } implicitArray } => implicitArray.Expressions,
                BaseObjectCreationExpressionSyntax created when OnlyCapacityOrComparer(created) => created.Initializer?.Expressions ?? [],
                InvocationExpressionSyntax call when IsArrayEmpty(call) => [],
                _ => null,
            };
            var scopes = items?.Select(item => InvocationMatcher.GetStringValue(item, compilation)).ToList();
            if (scopes == null || scopes.Any(scope => scope == null))
            {
                var where = SourceLocations.Of(value, context);
                DiagnosticBag.Deliver(onDiagnostic, new ExtractionDiagnostic
                {
                    Code           = ExtractionDiagnosticCodes.SecurityRequirementNonLiteralScopes,
                    Message        = $"{where}: AddSecurityRequirement: the scopes {value} cannot be resolved statically — written as an empty list.",
                    SourceLocation = where,
                    Subjects       = [value.ToString()],
                });
                return [];
            }

            return scopes!;
        }

        return [];
    }

    /// <summary>An array created with the length <c>0</c> and no initializer: <c>new string[0]</c>.</summary>
    private static bool IsZeroLength(ArrayCreationExpressionSyntax array) =>
        array.Type.RankSpecifiers is [{ Sizes: [LiteralExpressionSyntax { Token.Value: 0 }] }];

    /// <summary><c>Array.Empty&lt;T&gt;()</c> (also qualified as <c>System.Array</c>): an empty array.</summary>
    private static bool IsArrayEmpty(InvocationExpressionSyntax call) =>
        call.ArgumentList.Arguments.Count == 0
        && call.Expression is MemberAccessExpressionSyntax
        {
            Name: GenericNameSyntax { Identifier.Text: "Empty", TypeArgumentList.Arguments.Count: 1 },
            Expression: var owner,
        }
        && owner.ToString() is "Array" or "System.Array" or "global::System.Array";

    /// <summary>
    /// Whether <paramref name="creation"/> is the key of a requirement entry: the first element of
    /// <c>{ key, scopes }</c> or the index of <c>[key] = scopes</c>.
    /// </summary>
    private static bool IsRequirementKey(BaseObjectCreationExpressionSyntax creation)
    {
        SyntaxNode node = creation;
        while (node.Parent is ParenthesizedExpressionSyntax paren)
            node = paren;

        return node.Parent switch
        {
            InitializerExpressionSyntax { RawKind: (int)SyntaxKind.ComplexElementInitializerExpression, Expressions: [var key, _] } => key == node,
            ArgumentSyntax { Parent: BracketedArgumentListSyntax { Parent: ImplicitElementAccessSyntax } } => true,
            _ => false,
        };
    }

    /// <summary>
    /// Returns the <c>referenceId</c> argument of an <c>OpenApiSecuritySchemeReference</c>
    /// constructor call: the named <c>referenceId:</c> argument, otherwise the first
    /// positional argument. Returns <see langword="null"/> when there is none.
    /// </summary>
    private static ExpressionSyntax? GetReferenceIdArgument(ArgumentListSyntax argumentList)
    {
        var named = argumentList.Arguments.FirstOrDefault(a =>
            a.NameColon?.Name.Identifier.Text == "referenceId");
        if (named != null)
            return named.Expression;

        var first = argumentList.Arguments.FirstOrDefault();
        return first != null && first.NameColon == null ? first.Expression : null;
    }

    private static void WarnNonLiteralRequirementSchemeName(
        Action<ExtractionDiagnostic>? onDiagnostic, ExpressionSyntax name, SourceAnalysisContext context)
    {
        var where = SourceLocations.Of(name, context);
        DiagnosticBag.Deliver(onDiagnostic, new ExtractionDiagnostic
        {
            Code           = ExtractionDiagnosticCodes.SecurityRequirementNonLiteralScheme,
            Message        = $"{where}: AddSecurityRequirement call with non-literal scheme name {name} — skipped.",
            SourceLocation = where,
            Subjects       = [name.ToString()],
        });
    }

    /// <summary>A subscriber that drops what a repeated run reports again.</summary>
    private static readonly Action<ExtractionDiagnostic> Ignore = static _ => { };

    /// <summary>
    /// One <c>security.duplicate-scheme</c> per run of <paramref name="traced"/> that repeats the name
    /// (<paramref name="runs"/> of them), as reading every run gives; when the action runs more times than the
    /// trace holds entries, the equal warnings are given once, without repeating per run.
    /// </summary>
    private static void WarnDuplicateScheme(
        Action<ExtractionDiagnostic>? onDiagnostic, string schemeName, System.Numerics.BigInteger runs, ActionRuns traced, ConfigurationTrace trace)
    {
        var times = runs <= 0 ? 0L : trace.IsWithinSize(traced) ? (long)runs : 1L;
        for (var i = 0L; i < times; i++)
            WarnDuplicateScheme(onDiagnostic, schemeName);
    }

    private static void WarnDuplicateScheme(Action<ExtractionDiagnostic>? onDiagnostic, string schemeName)
        => DiagnosticBag.Deliver(onDiagnostic, new ExtractionDiagnostic
        {
            Code     = ExtractionDiagnosticCodes.SecurityDuplicateScheme,
            Message  = $"Duplicate security scheme '{schemeName}' ignored (first registration wins).",
            Location = Validation.JsonPointerHelper.ForSecurityScheme(schemeName),
            Subjects = [schemeName],
        });
}

/// <summary>
/// An address flag of the CLI for one security scheme (US-6): <c>--oauth-authorization-url</c>,
/// <c>--oauth-token-url</c>, <c>--oauth-refresh-url</c> or <c>--openid-connect-url</c>, the name of the
/// definition and the address.
/// </summary>
/// <param name="Flag">The flag.</param>
/// <param name="Scheme">The name of the security definition, compared exactly.</param>
/// <param name="Url">The address.</param>
internal sealed record SecurityUrlFlag(string Flag, string Scheme, string Url)
{
    /// <summary>The address flags of <paramref name="options"/>, by kind in the order of the flags, each map in its order.</summary>
    public static IReadOnlyList<SecurityUrlFlag> Of(OpenApiDocumentOptions options) =>
    [
        .. From("--oauth-authorization-url", options.OAuthAuthorizationUrls),
        .. From("--oauth-token-url", options.OAuthTokenUrls),
        .. From("--oauth-refresh-url", options.OAuthRefreshUrls),
        .. From(SecuritySchemeExtractor.OpenIdConnectUrlFlag, options.OpenIdConnectUrls),
    ];

    private static IEnumerable<SecurityUrlFlag> From(string flag, IReadOnlyDictionary<string, string>? addresses) =>
        (addresses ?? new Dictionary<string, string>()).Select(a => new SecurityUrlFlag(flag, a.Key, a.Value));

    /// <summary>Whether the address is a URI reference by the rule of an address in the code; <paramref name="uri"/> is it.</summary>
    public bool IsUriReference(out Uri? uri)
    {
        uri = null;
        return Versioning.DocumentMetadata.IsUriReference(Url) && Uri.TryCreate(Url, UriKind.RelativeOrAbsolute, out uri);
    }
}
