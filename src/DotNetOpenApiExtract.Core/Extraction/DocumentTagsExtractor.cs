using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using DotNetOpenApiExtract.Core.Diagnostics;
using DotNetOpenApiExtract.Core.SourceAnalysis;
using DotNetOpenApiExtract.Core.SourceAnalysis.Configuration;
using static DotNetOpenApiExtract.Core.SourceAnalysis.TypeSyntaxHelper;

namespace DotNetOpenApiExtract.Core.Extraction;

/// <summary>
/// Metadata for a single document-level tag enrichment.
/// </summary>
public sealed record TagMetadata
{
    /// <summary>Tag description from <c>OpenApiTag.Description</c>.</summary>
    public string? Description { get; init; }

    /// <summary>ExternalDocs URL extracted from <c>OpenApiTag.ExternalDocs.Url</c>.</summary>
    public string? ExternalDocsUrl { get; init; }

    /// <summary>ExternalDocs description extracted from <c>OpenApiTag.ExternalDocs.Description</c>.</summary>
    public string? ExternalDocsDescription { get; init; }

    /// <summary>Tag summary from <c>OpenApiTag.Summary</c> (OpenAPI 3.2).</summary>
    public string? Summary { get; init; }

    /// <summary>Name of the parent tag from <c>OpenApiTag.Parent = new OpenApiTagReference("…")</c> (OpenAPI 3.2).</summary>
    public string? Parent { get; init; }

    /// <summary>Tag kind from <c>OpenApiTag.Kind</c> (OpenAPI 3.2).</summary>
    public string? Kind { get; init; }
}

/// <summary>The license of an <c>OpenApiInfo</c> initializer in <c>Program.cs</c>.</summary>
/// <param name="Name">The license name, if given as a literal or constant.</param>
/// <param name="Url">The license URL.</param>
/// <param name="Identifier">The SPDX license identifier (OpenAPI 3.1).</param>
public sealed record LicenseMetadata(string? Name, string? Url, string? Identifier);

/// <summary>The contact of an <c>OpenApiInfo</c> initializer in <c>Program.cs</c>.</summary>
/// <param name="Name">The contact name.</param>
/// <param name="Email">The contact email.</param>
/// <param name="Url">The contact URL.</param>
public sealed record ContactMetadata(string? Name, string? Email, string? Url);

/// <summary>
/// Result of scanning Roslyn source for document-level tag registrations and
/// root-level <c>externalDocs</c>.
/// </summary>
/// <remarks>
/// The info fields and the root-level <c>externalDocs</c> are those of one document: the first one
/// <c>SwaggerDoc</c> / <c>AddOpenApi</c> declares. "The first declaration that sets it" below counts only
/// the calls that declare that document; another document's info is never read.
/// </remarks>
public sealed class DocumentTagsExtractionResult
{
    /// <summary>
    /// Tag name → enrichment metadata collected from <c>AddTag(new OpenApiTag {...})</c>
    /// and similar registrations.
    /// </summary>
    public IReadOnlyDictionary<string, TagMetadata> TagsByName { get; init; }
        = new Dictionary<string, TagMetadata>(StringComparer.Ordinal);

    /// <summary>
    /// Root-level <c>externalDocs.url</c> if detected in the source (e.g. from
    /// <c>SwaggerDoc("v1", new OpenApiInfo { ExternalDocs = ... })</c>).
    /// </summary>
    public string? ExternalDocsUrl { get; init; }

    /// <summary>Root-level <c>externalDocs.description</c>.</summary>
    public string? ExternalDocsDescription { get; init; }

    /// <summary>
    /// <c>info.summary</c> from an <c>OpenApiInfo { Summary = … }</c> initializer of <c>SwaggerDoc</c> /
    /// <c>AddOpenApi</c>, chosen as <see cref="ExternalDocsUrl"/> is: the first declaration that sets it.
    /// </summary>
    public string? InfoSummary { get; init; }

    /// <summary>
    /// The license of an <c>OpenApiInfo { License = new OpenApiLicense { … } }</c> initializer, the first
    /// declaration that sets one; <see langword="null"/> when none does.
    /// </summary>
    public LicenseMetadata? License { get; init; }

    /// <summary><c>info.title</c> from an <c>OpenApiInfo { Title = … }</c> initializer, the first declaration that sets it.</summary>
    public string? InfoTitle { get; init; }

    /// <summary><c>info.description</c> from an <c>OpenApiInfo { Description = … }</c> initializer, the first declaration that sets it.</summary>
    public string? InfoDescription { get; init; }

    /// <summary>
    /// <c>info.version</c> from an <c>OpenApiInfo { Version = … }</c> initializer, the first declaration that sets
    /// it — not the document name, the first argument of <c>SwaggerDoc</c>.
    /// </summary>
    public string? InfoVersion { get; init; }

    /// <summary>
    /// The contact of an <c>OpenApiInfo { Contact = new OpenApiContact { … } }</c> initializer, the first
    /// declaration that sets one; <see langword="null"/> when none does.
    /// </summary>
    public ContactMetadata? Contact { get; init; }

    /// <summary><c>info.termsOfService</c> from an <c>OpenApiInfo { TermsOfService = new Uri(…) }</c> initializer, the first declaration that sets it.</summary>
    public string? TermsOfService { get; init; }

    /// <summary>
    /// <c>file:line</c> of the values of <see cref="InfoTitle"/>, <see cref="InfoDescription"/> and the
    /// contact name, keyed by <see cref="DocumentTagsExtractor.InfoFieldTitle"/>,
    /// <see cref="DocumentTagsExtractor.InfoFieldDescription"/>, <see cref="DocumentTagsExtractor.InfoFieldContactName"/>.
    /// </summary>
    public IReadOnlyDictionary<string, string> InfoSourceLocations { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// The method that declares the document built — <c>SwaggerDoc</c> or <c>AddOpenApi</c> — or
    /// <see langword="null"/> when Program.cs declares no document.
    /// </summary>
    public string? InfoSourceMethod { get; init; }
}

/// <summary>
/// Reads the document-level metadata of the source: the info and the root-level <c>externalDocs</c> of the
/// document the configuration declares first, from the one trace of the configuration (the entry point,
/// the methods of the project it calls, a startup type, options classes), and the tags <c>AddTag</c>
/// registers in the entry point.
/// </summary>
/// <remarks>
/// <para>
/// A document is declared by <c>SwaggerDoc</c> on the options of <c>AddSwaggerGen</c> or by
/// <c>AddOpenApi</c>, in the order the options apply them (every <c>Configure</c> in execution order, then
/// every <c>PostConfigure</c>). The document built is the first one declared; a Swashbuckle document and an
/// ASP.NET Core document are different documents even under the same name. A declaration the trace does
/// not apply that could have been the first one (it comes before the first applied declaration and may
/// name another document) makes the choice unknown: no info field is taken from the source.
/// </para>
/// <para>
/// Each field of the info comes from the first declaration of the document built that sets it — the
/// <c>OpenApiInfo</c> of <c>SwaggerDoc</c>, or the <c>document.Info = new OpenApiInfo { … }</c> of a
/// built-in document transformer of <c>AddOpenApi</c>. An unapplied declaration of that document before
/// the first applied value of a field makes that field unknown; after it, it changes nothing. The warning
/// of an unapplied declaration, and of a transformer form that is not read (a write into the existing
/// info, a transformer type or instance), comes from the emitter of the configuration. Values are read
/// from literals and in-project constants; others are reported (<c>document.metadata-not-static</c>).
/// </para>
/// </remarks>
public static class DocumentTagsExtractor
{
    /// <summary>Key of <see cref="DocumentTagsExtractionResult.InfoSourceLocations"/> for <c>Title</c>.</summary>
    public const string InfoFieldTitle = "Title";

    /// <summary>Key of <see cref="DocumentTagsExtractionResult.InfoSourceLocations"/> for <c>Description</c>.</summary>
    public const string InfoFieldDescription = "Description";

    /// <summary>Key of <see cref="DocumentTagsExtractionResult.InfoSourceLocations"/> for <c>Contact.Name</c>.</summary>
    public const string InfoFieldContactName = "Contact.Name";

    /// <summary>
    /// Scans the Roslyn source context for document-level tag registrations and
    /// root-level externalDocs.
    /// Returns an empty result when <paramref name="context"/> is unavailable.
    /// </summary>
    /// <param name="context">The source analysis context built from the entry-point source.</param>
    /// <returns>
    /// A <see cref="DocumentTagsExtractionResult"/> with any tag enrichments and
    /// optional root-level externalDocs found.
    /// </returns>
    public static DocumentTagsExtractionResult Extract(SourceAnalysisContext context) => Extract(context, onDiagnostic: null);

    /// <summary>
    /// Scans the Roslyn source context as <see cref="Extract(SourceAnalysisContext)"/> does and reports
    /// to <paramref name="onDiagnostic"/> the metadata it cannot read (code
    /// <see cref="ExtractionDiagnosticCodes.DocumentMetadataNotStatic"/>).
    /// </summary>
    /// <param name="context">The source analysis context built from the entry-point source.</param>
    /// <param name="onDiagnostic">Receives the warnings; <see langword="null"/> to ignore them.</param>
    public static DocumentTagsExtractionResult Extract(SourceAnalysisContext context, Action<ExtractionDiagnostic>? onDiagnostic)
    {
        if (!context.IsAvailable || context.EntryPointNode == null)
            return new DocumentTagsExtractionResult();

        var compilation = context.CompilationResult?.Compilation;
        var built = BuiltDocument(context, compilation);
        ReportUnreadMetadata(context, built.Applied, onDiagnostic);

        var tagsByName = new Dictionary<string, TagMetadata>(StringComparer.Ordinal);

        // ── 1. AddTag(new OpenApiTag { ... }) ─────────────────────────────────
        foreach (var invocation in InvocationMatcher.FindInvocations(context, "AddTag"))
        {
            var metadata = TryParseAddTagInvocation(invocation, compilation);
            if (metadata?.Name is { } name && !string.IsNullOrWhiteSpace(name))
            {
                // First registration wins; subsequent duplicates are ignored.
                tagsByName.TryAdd(name, new TagMetadata
                {
                    Description = metadata.Description,
                    ExternalDocsUrl = metadata.ExternalDocsUrl,
                    ExternalDocsDescription = metadata.ExternalDocsDescription,
                    Summary = metadata.Summary,
                    Parent = metadata.Parent,
                    Kind = metadata.Kind,
                });
            }
        }

        // ── 2. Info and root-level externalDocs of the document built ─────────
        // Field by field, the first declaration that sets a field first; another document's info never
        // fills a field of this one. An unapplied declaration before the first value of a field makes it unknown.
        string? rootExternalDocsUrl = null;
        string? rootExternalDocsDesc = null;
        InfoMetadata infoMetadata = new();
        var unknown = new HashSet<string>(StringComparer.Ordinal);
        foreach (var contribution in built.Contributions)
        {
            var creations = contribution.Creations.ToList();
            var (url, desc) = RootExternalDocs(creations, compilation);
            var metadata = TryExtractInfoMetadata(creations, compilation, context.CompilationResult?.SourceRoot);
            if (!contribution.Applied)
            {
                var fields = contribution.Fields ?? WrittenFields(creations);
                foreach (var field in fields)
                {
                    if (!IsSet(field, infoMetadata, rootExternalDocsUrl, rootExternalDocsDesc))
                        unknown.Add(field);
                }
                continue;
            }

            if (!string.IsNullOrWhiteSpace(url))
            {
                rootExternalDocsUrl ??= url;
                rootExternalDocsDesc ??= desc;
            }

            infoMetadata = infoMetadata.OrElse(metadata);
        }

        infoMetadata = infoMetadata.Without(unknown);
        return new DocumentTagsExtractionResult
        {
            TagsByName = tagsByName,
            ExternalDocsUrl = unknown.Contains(FieldExternalDocsUrl) ? null : rootExternalDocsUrl,
            ExternalDocsDescription = unknown.Contains(FieldExternalDocsUrl) || unknown.Contains(FieldExternalDocsDescription) ? null : rootExternalDocsDesc,
            InfoSummary = infoMetadata.Summary,
            License = infoMetadata.License,
            InfoTitle = infoMetadata.Title,
            InfoDescription = infoMetadata.Description,
            InfoVersion = infoMetadata.Version,
            Contact = infoMetadata.Contact,
            TermsOfService = infoMetadata.TermsOfService,
            InfoSourceLocations = infoMetadata.Locations ?? new Dictionary<string, string>(StringComparer.Ordinal),
            InfoSourceMethod = built.Method,
        };
    }

    // ──────────────────────────────────────────────────────────────────────────
    // The document built and its declarations
    // ──────────────────────────────────────────────────────────────────────────

    private const string FieldExternalDocsUrl = "ExternalDocs.Url";
    private const string FieldExternalDocsDescription = "ExternalDocs.Description";
    private const string FieldLicenseName = "License.Name";
    private const string FieldLicenseLink = "License.Link";
    private const string FieldContactEmail = "Contact.Email";
    private const string FieldContactUrl = "Contact.Url";

    /// <summary>Every field a declaration can set, for one whose info is not read.</summary>
    private static readonly string[] AllFields =
    [
        InfoFieldTitle, InfoFieldDescription, "Version", "Summary", "TermsOfService",
        InfoFieldContactName, FieldContactEmail, FieldContactUrl, FieldLicenseName, FieldLicenseLink,
        FieldExternalDocsUrl, FieldExternalDocsDescription,
    ];

    /// <summary>
    /// What one declaration of the document built gives: whether it is applied, the <c>OpenApiInfo</c>
    /// creations it carries, and, for an unapplied one whose info is not read, the fields it may set.
    /// </summary>
    private sealed record Contribution(bool Applied, IEnumerable<BaseObjectCreationExpressionSyntax> Creations, IReadOnlyList<string>? Fields);

    /// <summary>
    /// The document built: the method that declares it, its contributions in the order of application,
    /// and the applied ones the unread metadata is reported for.
    /// </summary>
    private sealed record BuiltDocumentInfo(string? Method, IReadOnlyList<Contribution> Contributions, IReadOnlyList<AppliedDeclaration> Applied);

    /// <summary>An applied declaration of the document built: a <c>SwaggerDoc</c> call, or the <c>Info</c> assignment of a transformer.</summary>
    private sealed record AppliedDeclaration(InvocationExpressionSyntax? SwaggerDoc, AssignmentExpressionSyntax? InfoAssignment);

    private static readonly BuiltDocumentInfo NoDocument = new(null, [], []);

    /// <summary>
    /// The document built and the declarations of it, from the trace: the <c>SwaggerDoc</c> /
    /// <c>AddOpenApi</c> calls and the info of the built-in document transformers, in the order the options
    /// apply them; a declaration proved to configure other options takes no part. The document built is
    /// the first one an applied declaration names; an unapplied declaration before it that may name
    /// another document makes the choice unknown (<see cref="NoDocument"/>).
    /// </summary>
    private static BuiltDocumentInfo BuiltDocument(SourceAnalysisContext context, CSharpCompilation? compilation)
    {
        var actions = context.Trace.ConsumedActions
            .Where(a => a.Verdict.Kind != VerdictKind.Foreign && a.Action.Node is InvocationExpressionSyntax or AssignmentExpressionSyntax
                        && (a.Action is { Kind: ActionKind.Call, Name: "SwaggerDoc" or "AddOpenApi" } || a.Action.Kind == ActionKind.Transformer
                            // An unapplied registration whose writes are not seen may declare a document and set any field.
                            || a is { Action: { Kind: ActionKind.Registration, Options.Kind: OptionsKind.SwaggerGen or OptionsKind.OpenApi }, Verdict.Kind: VerdictKind.NotApplied }))
            .ToList();
        var ordered = actions.Where(a => a.Action.Phase == OptionsPhase.Configure)
            .Concat(actions.Where(a => a.Action.Phase == OptionsPhase.PostConfigure))
            .ToList();

        // The key of the document an action declares or sets; null for a registration of SwaggerGenOptions
        // whose writes are not seen: it may be any document.
        string? KeyOf(ActionRuns traced)
        {
            if (traced.Action is { Kind: ActionKind.Registration, Options.Kind: OptionsKind.SwaggerGen })
                return null;
            var declaration = traced.Action.Kind is ActionKind.Transformer or ActionKind.Registration
                ? traced.Action.Options?.Registration as InvocationExpressionSyntax
                : (InvocationExpressionSyntax)traced.Action.Node;
            if (declaration == null)
                return null;
            return DocumentKey(declaration, compilation)
                   ?? UnnamedDocumentPrefix + declaration.ArgumentList.SpanStart.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        // The choice of the document: the first applied declaration; an unapplied one before it that may
        // name another document makes it unknown.
        var declarations = ordered.Where(a => a.Action.Kind is ActionKind.Call or ActionKind.Registration).ToList();
        var first = declarations.FirstOrDefault(a => a.Verdict.Kind == VerdictKind.Applied);
        if (first == null)
            return NoDocument;
        var selected = KeyOf(first);
        if (declarations.TakeWhile(a => a != first).Any(a => KeyOf(a) is not { } key || !string.Equals(key, selected, StringComparison.Ordinal)))
            return NoDocument;

        // After the choice only the settings of the package of the document built count: a declaration or a
        // registration of the other package never sets its fields, whatever its key (table of consumers).
        static OptionsKind? PackageOf(ActionRuns traced) => traced.Action.Name switch
        {
            "SwaggerDoc" => OptionsKind.SwaggerGen,
            "AddOpenApi" => OptionsKind.OpenApi,
            _ => traced.Action.Kind == ActionKind.Transformer ? OptionsKind.OpenApi : traced.Action.Options?.Kind,
        };
        var package = PackageOf(first);

        var contributions = new List<Contribution>();
        var applied = new List<AppliedDeclaration>();
        foreach (var traced in ordered)
        {
            if (PackageOf(traced) != package)
                continue;
            if (KeyOf(traced) is { } key && !string.Equals(key, selected, StringComparison.Ordinal)
                || KeyOf(traced) == null && traced.Action.Kind != ActionKind.Registration)
                continue;
            var isApplied = traced.Verdict.Kind == VerdictKind.Applied;
            switch (traced.Action)
            {
                case { Kind: ActionKind.Call, Name: "SwaggerDoc", Node: InvocationExpressionSyntax swaggerDoc }:
                    var readable = SwaggerDocInfoArgument(swaggerDoc) is not { } info || ObjectCreations.Of(info.Expression) != null;
                    contributions.Add(new Contribution(isApplied, InfoCreations(swaggerDoc), isApplied || readable ? null : AllFields));
                    if (isApplied)
                        applied.Add(new AppliedDeclaration(swaggerDoc, null));
                    break;

                case { Kind: ActionKind.Transformer, Node: AssignmentExpressionSyntax { Left: MemberAccessExpressionSyntax { Name.Identifier.Text: "Info" } } assignment }:
                    var creation = ObjectCreations.Of(assignment.Right);
                    contributions.Add(new Contribution(isApplied, creation == null ? [] : [creation], isApplied || creation != null ? null : AllFields));
                    if (isApplied)
                        applied.Add(new AppliedDeclaration(null, assignment));
                    break;

                case { Kind: ActionKind.Transformer, Node: AssignmentExpressionSyntax { Left: MemberAccessExpressionSyntax { Name.Identifier.Text: var member } } }:
                    // A write into the existing info (document.Info.Title = …): not read, it may set that field.
                    contributions.Add(new Contribution(false, [], [FieldOfInfoMember(member)]));
                    break;

                case { Kind: ActionKind.Transformer or ActionKind.Registration }:
                    // A transformer type or instance, a registration whose writes are not seen: not read, it may set any field.
                    contributions.Add(new Contribution(false, [], AllFields));
                    break;
            }
        }

        return new BuiltDocumentInfo(InvocationMatcher.GetSimpleMethodName(((InvocationExpressionSyntax)first.Action.Node).Expression), contributions, applied);
    }

    /// <summary>The field a write of a member of <c>OpenApiInfo</c> sets; a nested object, every field of it.</summary>
    private static string FieldOfInfoMember(string member) => member switch
    {
        "Contact"      => InfoFieldContactName,
        "License"      => FieldLicenseName,
        "ExternalDocs" => FieldExternalDocsUrl,
        _              => member,
    };

    /// <summary>
    /// The fields the <c>OpenApiInfo</c> creations of a declaration write — whatever their values are: a value
    /// the tool cannot read is still written when the declaration runs. A nested object that is not a
    /// creation may write every field of it; one known to be absent (<c>null</c>, <c>default</c>) writes none.
    /// </summary>
    private static IReadOnlyList<string> WrittenFields(IEnumerable<BaseObjectCreationExpressionSyntax> creations)
    {
        var fields = new List<string>();
        foreach (var creation in creations)
        {
            foreach (var assignment in creation.Initializer?.Expressions.OfType<AssignmentExpressionSyntax>() ?? [])
            {
                var nested = ObjectCreations.Of(assignment.Right);
                // A nested object that is known to be absent (null, default) sets none of its fields (InfoMetadata.OrElse);
                // one that is not a creation may set every one of them.
                IEnumerable<string> Members(params (string Member, string Field)[] map) =>
                    nested == null
                        ? IsNoValue(assignment.Right) ? [] : map.Select(m => m.Field)
                        : nested.Initializer?.Expressions.OfType<AssignmentExpressionSyntax>()
                              .Select(a => (a.Left as IdentifierNameSyntax)?.Identifier.Text)
                              .SelectMany(member => map.Where(m => m.Member == member).Select(m => m.Field)) ?? [];
                switch ((assignment.Left as IdentifierNameSyntax)?.Identifier.Text)
                {
                    case "Title":          fields.Add(InfoFieldTitle); break;
                    case "Description":    fields.Add(InfoFieldDescription); break;
                    case "Version":        fields.Add("Version"); break;
                    case "Summary":        fields.Add("Summary"); break;
                    case "TermsOfService": fields.Add("TermsOfService"); break;
                    case "Contact":
                        fields.AddRange(Members(("Name", InfoFieldContactName), ("Email", FieldContactEmail), ("Url", FieldContactUrl)));
                        break;
                    case "License":
                        fields.AddRange(Members(("Name", FieldLicenseName), ("Url", FieldLicenseLink), ("Identifier", FieldLicenseLink)));
                        break;
                    case "ExternalDocs":
                        // Only a declaration that gives a url takes part in the root externalDocs.
                        var docs = Members(("Url", FieldExternalDocsUrl), ("Description", FieldExternalDocsDescription)).ToList();
                        if (docs.Contains(FieldExternalDocsUrl))
                            fields.AddRange(docs);
                        break;
                }
            }
        }
        return fields;
    }

    /// <summary>Whether <paramref name="field"/> already has a value from an applied declaration.</summary>
    private static bool IsSet(string field, InfoMetadata metadata, string? url, string? description) => field switch
    {
        InfoFieldTitle               => metadata.Title != null,
        InfoFieldDescription         => metadata.Description != null,
        "Version"                    => metadata.Version != null,
        "Summary"                    => metadata.Summary != null,
        "TermsOfService"             => metadata.TermsOfService != null,
        InfoFieldContactName         => metadata.Contact?.Name != null,
        FieldContactEmail            => metadata.Contact?.Email != null,
        FieldContactUrl              => metadata.Contact?.Url != null,
        FieldLicenseName             => metadata.License?.Name != null,
        FieldLicenseLink             => metadata.License is { Url: not null } or { Identifier: not null },
        FieldExternalDocsUrl         => url != null,
        FieldExternalDocsDescription => description != null,
        _                            => false,
    };

    /// <summary>The fields of the <c>OpenApiInfo</c> initializers read so far; <see langword="null"/> where none sets one.</summary>
    private sealed record InfoMetadata(
        string? Title = null, string? Description = null, string? Version = null, string? Summary = null,
        string? TermsOfService = null, ContactMetadata? Contact = null, LicenseMetadata? License = null,
        IReadOnlyDictionary<string, string>? Locations = null)
    {
        /// <summary>
        /// These fields, each one this does not set taken from <paramref name="later"/>; the contact field by
        /// field (<c>Name</c>, <c>Email</c>, <c>Url</c>); the license name alone, its URL and identifier
        /// together (they exclude each other, so they come from one declaration).
        /// </summary>
        public InfoMetadata OrElse(InfoMetadata later) => new(
            Title ?? later.Title, Description ?? later.Description, Version ?? later.Version, Summary ?? later.Summary,
            TermsOfService ?? later.TermsOfService, MergeContact(Contact, later.Contact), MergeLicense(License, later.License),
            MergeLocations(Locations, later.Locations));

        /// <summary>These fields with the <paramref name="unknown"/> ones cleared, with their locations.</summary>
        public InfoMetadata Without(IReadOnlySet<string> unknown)
        {
            if (unknown.Count == 0)
                return this;
            var contact = Contact == null ? null : new ContactMetadata(
                unknown.Contains(InfoFieldContactName) ? null : Contact.Name,
                unknown.Contains(FieldContactEmail) ? null : Contact.Email,
                unknown.Contains(FieldContactUrl) ? null : Contact.Url);
            var license = License == null ? null : new LicenseMetadata(
                unknown.Contains(FieldLicenseName) ? null : License.Name,
                unknown.Contains(FieldLicenseLink) ? null : License.Url,
                unknown.Contains(FieldLicenseLink) ? null : License.Identifier);
            return new InfoMetadata(
                unknown.Contains(InfoFieldTitle) ? null : Title,
                unknown.Contains(InfoFieldDescription) ? null : Description,
                unknown.Contains("Version") ? null : Version,
                unknown.Contains("Summary") ? null : Summary,
                unknown.Contains("TermsOfService") ? null : TermsOfService,
                contact is { Name: null, Email: null, Url: null } ? null : contact,
                license is { Name: null, Url: null, Identifier: null } ? null : license,
                Locations?.Where(l => !unknown.Contains(l.Key)).ToDictionary(l => l.Key, l => l.Value, StringComparer.Ordinal));
        }

        private static LicenseMetadata? MergeLicense(LicenseMetadata? first, LicenseMetadata? later)
        {
            if (first == null || later == null)
                return first ?? later;
            var link = first.Url != null || first.Identifier != null ? first : later;
            return new LicenseMetadata(first.Name ?? later.Name, link.Url, link.Identifier);
        }

        // A location is recorded only with a value, so the first one of each field is the one of its value.
        private static IReadOnlyDictionary<string, string>? MergeLocations(
            IReadOnlyDictionary<string, string>? first, IReadOnlyDictionary<string, string>? later)
        {
            if (first == null || later == null)
                return first ?? later;
            var merged = new Dictionary<string, string>(first, StringComparer.Ordinal);
            foreach (var (field, location) in later)
                merged.TryAdd(field, location);
            return merged;
        }

        private static ContactMetadata? MergeContact(ContactMetadata? first, ContactMetadata? later) =>
            first == null ? later
            : later == null ? first
            : new ContactMetadata(first.Name ?? later.Name, first.Email ?? later.Email, first.Url ?? later.Url);
    }

    /// <summary>
    /// The fields of the <c>OpenApiInfo</c> initializers in a <c>SwaggerDoc</c> / <c>AddOpenApi</c> call —
    /// <c>Title</c>, <c>Description</c>, <c>Version</c>, <c>Summary</c>, <c>TermsOfService</c>, <c>Contact</c>,
    /// <c>License</c> — from literals and in-project constants; other values are skipped, never evaluated.
    /// </summary>
    private static InfoMetadata TryExtractInfoMetadata(IEnumerable<BaseObjectCreationExpressionSyntax> creations, CSharpCompilation? compilation, string? sourceRoot)
    {
        var result = new InfoMetadata();
        foreach (var objCreation in creations)
        {
            string? title = null, description = null, version = null, summary = null, termsOfService = null;
            ContactMetadata? contact = null;
            LicenseMetadata? license = null;
            var locations = new Dictionary<string, string>(StringComparer.Ordinal);
            void Locate(string field, string? value, ExpressionSyntax at)
            {
                if (value != null)
                    locations[field] = SourceLocations.Of(at, sourceRoot);
            }
            foreach (var assignment in objCreation.Initializer?.Expressions.OfType<AssignmentExpressionSyntax>() ?? [])
            {
                switch ((assignment.Left as IdentifierNameSyntax)?.Identifier.Text)
                {
                    case "Title":
                        title = InvocationMatcher.GetStringValue(assignment.Right, compilation);
                        Locate(InfoFieldTitle, title, assignment.Right);
                        break;
                    case "Description":
                        description = InvocationMatcher.GetStringValue(assignment.Right, compilation);
                        Locate(InfoFieldDescription, description, assignment.Right);
                        break;
                    case "Version":
                        version = InvocationMatcher.GetStringValue(assignment.Right, compilation);
                        break;
                    case "Summary":
                        summary = InvocationMatcher.GetStringValue(assignment.Right, compilation);
                        break;
                    case "TermsOfService":
                        termsOfService = TryExtractUriLiteral(assignment.Right, compilation);
                        break;
                    // The same normalization as the diagnostics: parentheses around the creation are read through.
                    case "Contact" when ObjectCreations.Of(assignment.Right) is { Initializer: { } contactInit }:
                        string? contactName = null, email = null, contactUrl = null;
                        foreach (var field in contactInit.Expressions.OfType<AssignmentExpressionSyntax>())
                        {
                            switch ((field.Left as IdentifierNameSyntax)?.Identifier.Text)
                            {
                                case "Name":
                                    contactName = InvocationMatcher.GetStringValue(field.Right, compilation);
                                    Locate(InfoFieldContactName, contactName, field.Right);
                                    break;
                                case "Email": email = InvocationMatcher.GetStringValue(field.Right, compilation); break;
                                case "Url":   contactUrl = TryExtractUriLiteral(field.Right, compilation); break;
                            }
                        }
                        if (contactName != null || email != null || contactUrl != null)
                            contact = new ContactMetadata(contactName, email, contactUrl);
                        break;
                    case "License" when ObjectCreations.Of(assignment.Right) is { Initializer: { } licenseInit }:
                        string? name = null, url = null, identifier = null;
                        foreach (var field in licenseInit.Expressions.OfType<AssignmentExpressionSyntax>())
                        {
                            switch ((field.Left as IdentifierNameSyntax)?.Identifier.Text)
                            {
                                case "Name":       name = InvocationMatcher.GetStringValue(field.Right, compilation); break;
                                case "Identifier": identifier = InvocationMatcher.GetStringValue(field.Right, compilation); break;
                                case "Url":        url = TryExtractUriLiteral(field.Right, compilation); break;
                            }
                        }
                        if (name != null || url != null || identifier != null)
                            license = new LicenseMetadata(name, url, identifier);
                        break;
                }
            }

            result = result.OrElse(new InfoMetadata(title, description, version, summary, termsOfService, contact, license, locations));
        }

        return result;
    }

    // ──────────────────────────────────────────────────────────────────────────
    // AddTag parsing
    // ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Intermediate holder for parsed tag properties (including the Name, which is
    /// needed to key the result dictionary).
    /// </summary>
    private sealed class ParsedTag
    {
        public string? Name { get; set; }
        public string? Description { get; set; }
        public string? ExternalDocsUrl { get; set; }
        public string? ExternalDocsDescription { get; set; }
        public string? Summary { get; set; }
        public string? Parent { get; set; }
        public string? Kind { get; set; }
    }

    /// <summary>
    /// Attempts to parse a <c>ParsedTag</c> from an <c>AddTag(new OpenApiTag { ... })</c>
    /// invocation. Returns null if the first argument is not a recognisable object-creation
    /// expression for <c>OpenApiTag</c>.
    /// </summary>
    private static ParsedTag? TryParseAddTagInvocation(InvocationExpressionSyntax invocation, CSharpCompilation? compilation)
    {
        var args = invocation.ArgumentList.Arguments;
        if (args.Count < 1)
            return null;

        // new OpenApiTag { … } or the target-typed new() { … } (the parameter is an OpenApiTag);
        // loose type-name check on the explicit form.
        if (ObjectCreations.Of(args[0].Expression) is not { } objCreation || !ObjectCreations.Creates(objCreation, IsTagTypeName))
            return null;

        return ParseOpenApiTagInitializer(objCreation.Initializer, compilation);
    }

    /// <summary>
    /// Parses properties from an <c>InitializerExpressionSyntax</c> for
    /// <c>OpenApiTag</c>. Returns best-effort results; unknown or complex values
    /// are silently skipped.
    /// </summary>
    private static ParsedTag? ParseOpenApiTagInitializer(InitializerExpressionSyntax? initializer, CSharpCompilation? compilation)
    {
        if (initializer == null)
            return null;

        var tag = new ParsedTag();

        foreach (var expr in initializer.Expressions)
        {
            if (expr is not AssignmentExpressionSyntax assignment)
                continue;

            var propName = (assignment.Left as IdentifierNameSyntax)?.Identifier.Text;
            if (propName == null)
                continue;

            switch (propName)
            {
                case "Name":
                    if (assignment.Right is LiteralExpressionSyntax nameLit &&
                        nameLit.Token.Value is string name)
                        tag.Name = name;
                    break;

                case "Description":
                    if (assignment.Right is LiteralExpressionSyntax descLit &&
                        descLit.Token.Value is string desc)
                        tag.Description = desc;
                    break;

                case "ExternalDocs":
                    var (url, extDesc) = ParseExternalDocsExpression(assignment.Right, compilation);
                    tag.ExternalDocsUrl = url;
                    tag.ExternalDocsDescription = extDesc;
                    break;

                // OpenAPI 3.2 tag fields: literals and in-project constants only.
                case "Summary":
                    tag.Summary = InvocationMatcher.GetStringValue(assignment.Right, compilation);
                    break;

                case "Kind":
                    tag.Kind = InvocationMatcher.GetStringValue(assignment.Right, compilation);
                    break;

                case "Parent" when assignment.Right is BaseObjectCreationExpressionSyntax { ArgumentList.Arguments: [var parentName, ..] }:
                    tag.Parent = InvocationMatcher.GetStringValue(parentName.Expression, compilation);
                    break;
            }
        }

        // A tag without a Name cannot be keyed — treat as unparseable.
        if (string.IsNullOrWhiteSpace(tag.Name))
            return null;

        return tag;
    }

    // ──────────────────────────────────────────────────────────────────────────
    // ExternalDocs parsing
    // ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Parses <c>new OpenApiExternalDocs { Url = new Uri("..."), Description = "..." }</c>
    /// from an expression. Returns (null, null) when parsing fails.
    /// </summary>
    private static (string? url, string? description) ParseExternalDocsExpression(
        ExpressionSyntax expression, CSharpCompilation? compilation)
    {
        // new OpenApiExternalDocs { … } or the target-typed new() { … } (the member is an
        // OpenApiExternalDocs); loose type check on the explicit form.
        if (ObjectCreations.Of(expression) is not { } objCreation
            || !ObjectCreations.Creates(objCreation, name => name.Contains("ExternalDoc", StringComparison.Ordinal)))
            return (null, null);

        return ParseExternalDocsInitializer(objCreation.Initializer, compilation);
    }

    /// <summary>
    /// Parses <c>Url</c> and <c>Description</c> from an <c>OpenApiExternalDocs</c>
    /// object initializer.
    /// </summary>
    private static (string? url, string? description) ParseExternalDocsInitializer(
        InitializerExpressionSyntax? initializer, CSharpCompilation? compilation)
    {
        if (initializer == null)
            return (null, null);

        string? url = null;
        string? description = null;

        foreach (var expr in initializer.Expressions)
        {
            if (expr is not AssignmentExpressionSyntax assignment)
                continue;

            var propName = (assignment.Left as IdentifierNameSyntax)?.Identifier.Text;
            if (propName == null)
                continue;

            switch (propName)
            {
                case "Url":
                    // Handle: new Uri("https://...") or just a string literal.
                    url = TryExtractUriLiteral(assignment.Right, compilation);
                    break;

                case "Description":
                    description = InvocationMatcher.GetStringValue(assignment.Right, compilation);
                    break;
            }
        }

        return (url, description);
    }

    /// <summary>
    /// Extracts a URI string from either <c>new Uri("...")</c> or a plain string literal.
    /// </summary>
    private static string? TryExtractUriLiteral(ExpressionSyntax expression, CSharpCompilation? compilation)
    {
        expression = ObjectCreations.Unwrap(expression);

        // new Uri("https://...") or the target-typed new("https://..."): its first argument.
        if (expression is BaseObjectCreationExpressionSyntax uriCreation)
            return uriCreation.ArgumentList?.Arguments.FirstOrDefault() is { } arg0
                ? InvocationMatcher.GetStringValue(arg0.Expression, compilation)
                : null;

        // A string (unlikely but handled gracefully).
        return InvocationMatcher.GetStringValue(expression, compilation);
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Root-level ExternalDocs (SwaggerDoc / AddOpenApi)
    // ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Attempts to extract root-level externalDocs from a <c>SwaggerDoc</c> or
    /// <c>AddOpenApi</c> call by scanning its arguments for an <c>OpenApiInfo</c>
    /// object initializer that contains an <c>ExternalDocs</c> property.
    /// </summary>
    private static (string? url, string? description) RootExternalDocs(
        IEnumerable<BaseObjectCreationExpressionSyntax> creations, CSharpCompilation? compilation)
    {
        // Scan the OpenApiInfo creations of the declaration for an ExternalDocs property.
        foreach (var objCreation in creations)
        {
            if (objCreation.Initializer == null)
                continue;

            foreach (var expr in objCreation.Initializer.Expressions)
            {
                if (expr is not AssignmentExpressionSyntax assignment)
                    continue;

                var propName = (assignment.Left as IdentifierNameSyntax)?.Identifier.Text;
                if (propName != "ExternalDocs")
                    continue;

                return ParseExternalDocsExpression(assignment.Right, compilation);
            }
        }

        return (null, null);
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Object creations of the document metadata, both forms
    // ──────────────────────────────────────────────────────────────────────────

    private static bool IsInfoTypeName(string name) =>
        name.Contains("OpenApiInfo", StringComparison.Ordinal) || name.EndsWith("Info", StringComparison.Ordinal);

    private static bool IsTagTypeName(string name) =>
        name.Contains("OpenApiTag", StringComparison.Ordinal) || name.EndsWith("Tag", StringComparison.Ordinal);

    /// <summary>
    /// The <c>OpenApiInfo</c> creations in a <c>SwaggerDoc</c> / <c>AddOpenApi</c> call: an explicit
    /// <c>new OpenApiInfo { … }</c> anywhere in its arguments, or a target-typed <c>new() { … }</c> where
    /// an <c>OpenApiInfo</c> is required — the second argument of <c>SwaggerDoc</c>, or the value of an
    /// <c>Info = …</c> assignment (a document transformer of <c>AddOpenApi</c>).
    /// </summary>
    private static IEnumerable<BaseObjectCreationExpressionSyntax> InfoCreations(InvocationExpressionSyntax invocation) =>
        invocation.ArgumentList.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>().Where(creation => creation switch
        {
            ObjectCreationExpressionSyntax explicitCreation => IsInfoTypeName(GetUnqualifiedTypeName(explicitCreation.Type)),
            _ => (SwaggerDocInfoArgument(invocation) is { } info && ObjectCreations.Of(info.Expression) == creation)
                 || ObjectCreations.AssignedMember(creation) == "Info",
        });

    /// <summary>
    /// The <c>info</c> argument of <c>SwaggerDoc(name, info)</c>: the argument named <c>info:</c>, else the
    /// second positional one; <see langword="null"/> for any other call or when there is none. Reading
    /// and the diagnostics resolve it the same way.
    /// </summary>
    private static ArgumentSyntax? SwaggerDocInfoArgument(InvocationExpressionSyntax invocation)
    {
        if (InvocationMatcher.GetSimpleMethodName(invocation.Expression) != "SwaggerDoc")
            return null;

        var (named, positional) = Arguments(invocation, compilation: null);
        return named.GetValueOrDefault("info") ?? (positional.Count > 1 ? positional[1] : null);
    }

    /// <summary>The name <c>AddOpenApi</c> gives the document when none is passed.</summary>
    private const string DefaultOpenApiDocumentName = "v1";

    /// <summary>Starts the key of a document whose name is not a constant; no document name starts with NUL.</summary>
    private const string UnnamedDocumentPrefix = "\0";

    /// <summary>The static classes whose extension methods declare a document, when called as static methods.</summary>
    private static readonly string[] DeclaringExtensionClasses = ["SwaggerGenOptionsExtensions", "OpenApiServiceCollectionExtensions"];

    /// <summary>
    /// The named arguments (by name, <c>@name:</c> read as <c>name:</c>) and the positional ones of a call,
    /// without the receiver of an extension method called as a static method
    /// (<c>SwaggerGenOptionsExtensions.SwaggerDoc(c, "v1", info)</c>).
    /// </summary>
    private static (IReadOnlyDictionary<string, ArgumentSyntax> Named, IReadOnlyList<ArgumentSyntax> Positional) Arguments(
        InvocationExpressionSyntax invocation, CSharpCompilation? compilation)
    {
        var named = new Dictionary<string, ArgumentSyntax>(StringComparer.Ordinal);
        var positional = new List<ArgumentSyntax>();
        foreach (var argument in invocation.ArgumentList.Arguments)
        {
            if (argument.NameColon is { } nameColon)
                named.TryAdd(nameColon.Name.Identifier.ValueText, argument);
            else
                positional.Add(argument);
        }

        if (IsStaticExtensionCall(invocation, compilation) && positional.Count > 0)
            positional.RemoveAt(0);
        return (named, positional);
    }

    /// <summary>Whether the call is an extension method called as a static method of its class.</summary>
    private static bool IsStaticExtensionCall(InvocationExpressionSyntax invocation, CSharpCompilation? compilation)
    {
        if (invocation.Expression is not MemberAccessExpressionSyntax { Expression: var receiver })
            return false;
        var receiverName = receiver switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
            AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
            _ => null,
        };
        if (receiverName != null && DeclaringExtensionClasses.Contains(receiverName, StringComparer.Ordinal))
            return true;
        return SemanticModelOf(invocation, compilation)?.GetSymbolInfo(receiver).Symbol is INamedTypeSymbol;
    }

    private static SemanticModel? SemanticModelOf(SyntaxNode node, CSharpCompilation? compilation) =>
        compilation != null && compilation.ContainsSyntaxTree(node.SyntaxTree) ? compilation.GetSemanticModel(node.SyntaxTree) : null;

    /// <summary>
    /// The key of the document a <c>SwaggerDoc(name, info)</c> / <c>AddOpenApi(documentName, …)</c> call
    /// declares, or <see langword="null"/> when its name is not a constant. The name is the argument named
    /// <c>name:</c> / <c>documentName:</c>, else the first positional one, read as a literal or an in-project
    /// constant. <c>AddOpenApi</c> without a name — no argument, or only the options (a lambda, a method group,
    /// a delegate) — declares <c>v1</c>, and its names are compared in lower case, as ASP.NET Core registers
    /// them; Swashbuckle compares its names as they are.
    /// </summary>
    private static string? DocumentKey(InvocationExpressionSyntax invocation, CSharpCompilation? compilation)
    {
        var isSwaggerDoc = InvocationMatcher.GetSimpleMethodName(invocation.Expression) == "SwaggerDoc";
        var (named, positional) = Arguments(invocation, compilation);
        var argument = named.GetValueOrDefault(isSwaggerDoc ? "name" : "documentName");
        if (argument == null && positional.Count > 0
            && (isSwaggerDoc || positional.Count > 1 || !IsOpenApiOptions(positional[0].Expression, compilation)))
            argument = positional[0];

        if (isSwaggerDoc)
        {
            var swaggerDocName = argument == null ? null : InvocationMatcher.GetStringValue(argument.Expression, compilation);
            return swaggerDocName == null ? null : "SwaggerDoc:" + swaggerDocName;
        }

        var name = argument == null ? DefaultOpenApiDocumentName : InvocationMatcher.GetStringValue(argument.Expression, compilation);
        return name == null ? null : "AddOpenApi:" + name.ToLowerInvariant();
    }

    /// <summary>
    /// Whether the only positional argument of <c>AddOpenApi</c> is its options, not a document name: a lambda
    /// (also in parentheses or a cast), a method group or a value of a delegate type. A string, and a value of a
    /// type the source does not show, is a name.
    /// </summary>
    private static bool IsOpenApiOptions(ExpressionSyntax expression, CSharpCompilation? compilation)
    {
        var unwrapped = expression;
        while (unwrapped is ParenthesizedExpressionSyntax or CastExpressionSyntax)
            unwrapped = unwrapped is ParenthesizedExpressionSyntax parenthesized ? parenthesized.Expression : ((CastExpressionSyntax)unwrapped).Expression;
        if (unwrapped is AnonymousFunctionExpressionSyntax)
            return true;

        if (SemanticModelOf(expression, compilation) is not { } model)
            return false;
        var symbolInfo = model.GetSymbolInfo(unwrapped);
        if (symbolInfo.Symbol is IMethodSymbol || symbolInfo.CandidateSymbols.Any(c => c is IMethodSymbol))
            return true;
        return model.GetTypeInfo(unwrapped).Type is { TypeKind: TypeKind.Delegate };
    }

    /// <summary>CLI flags that set what an <c>OpenApiInfo</c> from Program.cs would give.</summary>
    private static readonly string[] InfoFlags =
    [
        "--title", "--description", "--version", "--summary", "--contact-name", "--contact-email", "--contact-url",
        "--license-name", "--license-url", "--license-identifier", "--terms-of-service",
    ];

    /// <summary>CLI flags that set what an <c>OpenApiContact</c> from Program.cs would give.</summary>
    private static readonly string[] ContactFlags = ["--contact-name", "--contact-email", "--contact-url"];

    /// <summary>CLI flags that set what an <c>OpenApiLicense</c> from Program.cs would give.</summary>
    private static readonly string[] LicenseFlags = ["--license-name", "--license-url", "--license-identifier"];

    /// <summary>
    /// Warns about document metadata the extractor cannot read, instead of losing it silently: the info
    /// of <c>SwaggerDoc</c> or of an <c>Info = …</c> assignment, the <c>Contact</c> / <c>License</c> /
    /// <c>ExternalDocs</c> of an info, the argument of <c>AddTag</c> and a tag's <c>ExternalDocs</c> that are
    /// not object creations, and the values of the info fields that are read (<c>Title</c>,
    /// <c>Description</c>, <c>Version</c>, <c>Summary</c>, <c>TermsOfService</c>, the contact <c>Name</c>,
    /// <c>Email</c>, <c>Url</c>, the license <c>Name</c>, <c>Url</c>, <c>Identifier</c>, the external docs
    /// <c>Url</c>, <c>Description</c> of an info or a tag)
    /// that are not literals or constants. <c>null</c> and <c>default</c> are a known absence, not a loss. Each warning carries
    /// the place in the source and, as its last subjects, the CLI flags that set the value instead.
    /// </summary>
    private static void ReportUnreadMetadata(
        SourceAnalysisContext context, IReadOnlyList<AppliedDeclaration> declarations, Action<ExtractionDiagnostic>? onDiagnostic)
    {
        if (onDiagnostic == null)
            return;

        var compilation = context.CompilationResult?.Compilation;

        void Report(string place, ExpressionSyntax value, string what, params string[] flags)
        {
            if (IsNoValue(value))
                return;
            var where = SourceLocations.Of(value, context);
            var hint = flags.Length == 0 ? "" : $" Set it with {string.Join(" / ", flags)}.";
            DiagnosticBag.Deliver(onDiagnostic, new ExtractionDiagnostic
            {
                Code           = ExtractionDiagnosticCodes.DocumentMetadataNotStatic,
                Message        = $"{where}: {place}: {value} {what}{hint}",
                SourceLocation = where,
                Subjects       = [place, value.ToString(), .. flags],
            });
        }

        void ReportCreation(string place, ExpressionSyntax value, params string[] flags) =>
            Report(place, value, "is not an object creation the extractor can read — its fields are not written.", flags);

        void ReportValue(string place, ExpressionSyntax value, params string[] flags) =>
            Report(place, value, "cannot be resolved statically — the field is not written.", flags);

        void CheckMembers(BaseObjectCreationExpressionSyntax creation, string owner, params (string Member, string[] Flags)[] members)
        {
            foreach (var assignment in creation.Initializer?.Expressions.OfType<AssignmentExpressionSyntax>() ?? [])
            {
                if ((assignment.Left as IdentifierNameSyntax)?.Identifier.Text is { } member
                    && members.FirstOrDefault(m => m.Member == member) is { Member: not null } known
                    && ObjectCreations.Of(assignment.Right) == null)
                    ReportCreation($"{owner}.{member}", assignment.Right, known.Flags);
            }
        }

        // The string fields read from a creation: a value that is neither a literal nor a constant is reported.
        void CheckValues(BaseObjectCreationExpressionSyntax creation, string owner, params (string Member, bool IsUri, string[] Flags)[] fields)
        {
            foreach (var assignment in creation.Initializer?.Expressions.OfType<AssignmentExpressionSyntax>() ?? [])
            {
                if ((assignment.Left as IdentifierNameSyntax)?.Identifier.Text is not { } member
                    || fields.FirstOrDefault(f => f.Member == member) is not { Member: not null } field)
                    continue;
                var value = field.IsUri
                    ? TryExtractUriLiteral(assignment.Right, compilation)
                    : InvocationMatcher.GetStringValue(assignment.Right, compilation);
                if (value == null)
                    ReportValue($"{owner}.{member}", assignment.Right, field.Flags);
            }
        }

        // Only the declarations of the document built: another document's info is not read, so its values
        // are no loss of this one, and a flag would set them on the wrong document.
        foreach (var declaration in declarations)
        {
            IEnumerable<BaseObjectCreationExpressionSyntax> creations;
            if (declaration.SwaggerDoc is { } invocation)
            {
                if (SwaggerDocInfoArgument(invocation) is { } info && ObjectCreations.Of(info.Expression) == null)
                    ReportCreation("SwaggerDoc info", info.Expression, InfoFlags);
                creations = InfoCreations(invocation);
            }
            else
            {
                var assignment = declaration.InfoAssignment!;
                var creation = ObjectCreations.Of(assignment.Right);
                if (creation == null)
                    ReportCreation("AddOpenApi Info", assignment.Right, InfoFlags);
                creations = creation == null ? [] : [creation];
            }

            foreach (var creation in creations)
            {
                CheckMembers(creation, "OpenApiInfo", ("Contact", ContactFlags), ("License", LicenseFlags), ("ExternalDocs", []));
                CheckValues(creation, "OpenApiInfo",
                    ("Title", false, ["--title"]), ("Description", false, ["--description"]), ("Version", false, ["--version"]),
                    ("Summary", false, ["--summary"]), ("TermsOfService", true, ["--terms-of-service"]));
                foreach (var assignment in creation.Initializer?.Expressions.OfType<AssignmentExpressionSyntax>() ?? [])
                {
                    if (ObjectCreations.Of(assignment.Right) is not { } nested)
                        continue;
                    switch ((assignment.Left as IdentifierNameSyntax)?.Identifier.Text)
                    {
                        case "Contact":
                            CheckValues(nested, "OpenApiContact",
                                ("Name", false, ["--contact-name"]), ("Email", false, ["--contact-email"]), ("Url", true, ["--contact-url"]));
                            break;
                        case "License":
                            CheckValues(nested, "OpenApiLicense",
                                ("Name", false, ["--license-name"]), ("Url", true, ["--license-url"]), ("Identifier", false, ["--license-identifier"]));
                            break;
                        case "ExternalDocs":
                            CheckValues(nested, "OpenApiExternalDocs", ("Url", true, []), ("Description", false, []));
                            break;
                    }
                }
            }
        }

        foreach (var invocation in InvocationMatcher.FindInvocations(context, "AddTag"))
        {
            if (invocation.ArgumentList.Arguments is not [var tag, ..])
                continue;
            if (ObjectCreations.Of(tag.Expression) is { } creation)
            {
                CheckMembers(creation, "OpenApiTag", ("ExternalDocs", []));
                foreach (var assignment in creation.Initializer?.Expressions.OfType<AssignmentExpressionSyntax>() ?? [])
                {
                    if ((assignment.Left as IdentifierNameSyntax)?.Identifier.Text == "ExternalDocs"
                        && ObjectCreations.Of(assignment.Right) is { } docs)
                        CheckValues(docs, "OpenApiExternalDocs", ("Url", true, []), ("Description", false, []));
                }
            }
            else
                ReportCreation("AddTag", tag.Expression);
        }
    }

    /// <summary>Whether <paramref name="value"/> is <c>null</c>, <c>default</c> or <c>default(T)</c>.</summary>
    private static bool IsNoValue(ExpressionSyntax value) =>
        ObjectCreations.Unwrap(value) is LiteralExpressionSyntax literal
            && (literal.IsKind(SyntaxKind.NullLiteralExpression) || literal.IsKind(SyntaxKind.DefaultLiteralExpression))
        || ObjectCreations.Unwrap(value) is DefaultExpressionSyntax;
}
