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
            var views = contribution.Views;
            var (url, desc) = RootExternalDocs(views, compilation);
            var metadata = TryExtractInfoMetadata(views, compilation, context.CompilationResult?.SourceRoot);
            // An applied declaration whose value the walk did not compute leaves those fields unknown (US-5, ПР-7);
            // an unapplied one, every field it may set (ПР-6).
            var fields = contribution.Applied ? NotComputedFields(views) : contribution.Fields ?? WrittenFields(views);
            foreach (var field in fields)
            {
                if (!IsSet(field, infoMetadata, rootExternalDocsUrl, rootExternalDocsDesc))
                    unknown.Add(field);
            }
            if (!contribution.Applied)
                continue;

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
    /// What one declaration of the document built gives: whether it is applied, the views of the
    /// <c>OpenApiInfo</c> it carries (the creations written at it, or the object several statements built), and,
    /// for an unapplied one whose info is not read, the fields it may set.
    /// </summary>
    private sealed record Contribution(bool Applied, IReadOnlyList<ObjectView> Views, IReadOnlyList<string>? Fields);

    /// <summary>
    /// The document built: the method that declares it, its contributions in the order of application,
    /// and the applied ones the unread metadata is reported for.
    /// </summary>
    private sealed record BuiltDocumentInfo(string? Method, IReadOnlyList<Contribution> Contributions, IReadOnlyList<AppliedDeclaration> Applied);

    /// <summary>
    /// An applied declaration of the document built: a <c>SwaggerDoc</c> call, or the <c>Info</c> assignment of a
    /// transformer; the view of its info when the walk computed it from several statements (US-5).
    /// </summary>
    private sealed record AppliedDeclaration(InvocationExpressionSyntax? SwaggerDoc, AssignmentExpressionSyntax? InfoAssignment, ObjectView? Computed = null);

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
            .Where(a => a.Verdict.Kind != VerdictKind.Foreign
                        && (a.Action.Node is InvocationExpressionSyntax or AssignmentExpressionSyntax
                            && (a.Action is { Kind: ActionKind.Call, Name: "SwaggerDoc" or "AddOpenApi" } || a.Action.Kind == ActionKind.Transformer)
                            // An unapplied registration whose writes are not seen may declare a document and set any field,
                            // wherever it stands: a call, a method group (Л3).
                            || a is { Action: { Kind: ActionKind.Registration, Options.Kind: OptionsKind.SwaggerGen or OptionsKind.OpenApi }, Verdict.Kind: VerdictKind.NotApplied }))
            .ToList();
        // The registrations of AddOpenApi, each run with the views of its own arguments: a transformer takes the name
        // of the run of its registration — the run on the calls that lead to the body of the registration on the
        // transformer's own path, however deep in methods of the project the transformer's action is (И2).
        var registrations = actions.Where(a => a.Action is { Kind: ActionKind.Call, Name: "AddOpenApi" }).ToList();
        IReadOnlyList<ObjectView> ViewsOf(ActionRuns traced, InvocationExpressionSyntax declaration)
        {
            if (traced.Action.Node == declaration)
                return traced.Action.View;
            // The views of the run of the registration the action was read under (И2): exact however the delegate that
            // registers is reached — a method, a delegate read twice.
            if (traced.Action.Options?.RegistrationView is { } own)
                return own;
            var path = traced.Traced.Registration?.CallPath ?? traced.CallPath;
            var runs = registrations.Where(r => r.Action.Node == declaration && r.CallPath.SequenceEqual(path)).ToList();
            return runs.Count == 1 ? runs[0].Action.View : [];
        }
        var ordered = actions.Where(a => a.Action.Phase == OptionsPhase.Configure)
            .Concat(actions.Where(a => a.Action.Phase == OptionsPhase.PostConfigure))
            .ToList();

        // The key of the document an action declares or sets; null for a registration of SwaggerGenOptions
        // whose writes are not seen: it may be any document.
        string? KeyOf(ActionRuns traced)
        {
            // A registration of any name — a call the walk does not read — may be any document too (Л3).
            if (traced.Action is { Kind: ActionKind.Registration, Options: { Kind: OptionsKind.SwaggerGen } or { AllNames: true } })
                return null;
            var declaration = traced.Action.Kind is ActionKind.Transformer or ActionKind.Registration
                ? traced.Action.Options?.Registration as InvocationExpressionSyntax
                : (InvocationExpressionSyntax)traced.Action.Node;
            if (declaration == null)
                return null;
            // The name as the walk computed it at the declaration: a variable in its value, a captured one in its
            // last value (ПР-7), a member of an object it follows; a name written at the call as written.
            var views = ViewsOf(traced, declaration);
            string? Name(ExpressionSyntax argument)
            {
                var stripped = ObjectView.Strip(argument);
                if (views.FirstOrDefault(v => v.Version == ObjectViewVersion.AccumulatedWrites && v.Expression == stripped) is { } computed)
                    return computed.Failure == null ? InvocationMatcher.GetStringValue(computed.Value, compilation) : null;
                return InvocationMatcher.GetStringValue(argument, compilation);
            }
            return DocumentKey(declaration, compilation, Name)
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
                    if (ComputedInfo(traced, SwaggerDocInfoArgument(swaggerDoc)?.Expression) is { } computedInfo)
                    {
                        contributions.Add(new Contribution(isApplied, [computedInfo], isApplied || computedInfo.IsObject ? null : AllFields));
                        if (isApplied)
                            applied.Add(new AppliedDeclaration(swaggerDoc, null, computedInfo));
                        break;
                    }
                    var readable = SwaggerDocInfoArgument(swaggerDoc) is not { } info || ObjectCreations.Of(info.Expression) != null;
                    contributions.Add(new Contribution(isApplied, [.. InfoCreations(swaggerDoc).Select(c => ObjectView.Of(c))], isApplied || readable ? null : AllFields));
                    if (isApplied)
                        applied.Add(new AppliedDeclaration(swaggerDoc, null));
                    break;

                case { Kind: ActionKind.Transformer, Node: AssignmentExpressionSyntax { Left: MemberAccessExpressionSyntax { Name.Identifier.Text: "Info" } } assignment }:
                    if (ComputedInfo(traced, assignment.Right) is { } computedValue)
                    {
                        contributions.Add(new Contribution(isApplied, [computedValue], isApplied || computedValue.IsObject ? null : AllFields));
                        if (isApplied)
                            applied.Add(new AppliedDeclaration(null, assignment, computedValue));
                        break;
                    }
                    var creation = ObjectCreations.Of(assignment.Right);
                    contributions.Add(new Contribution(isApplied, creation == null ? [] : [ObjectView.Of(creation)], isApplied || creation != null ? null : AllFields));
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

    /// <summary>
    /// The view of the info <paramref name="argument"/> of a declaration when the walk computed it from several
    /// statements (US-5): the object a variable holds, a value it did not compute. <see langword="null"/> for the
    /// info written at the declaration, which is read as written.
    /// </summary>
    private static ObjectView? ComputedInfo(ActionRuns traced, ExpressionSyntax? argument)
    {
        if (argument == null)
            return null;
        var stripped = ObjectView.Strip(argument);
        return traced.Action.View.FirstOrDefault(v => v.Version == ObjectViewVersion.AccumulatedWrites && v.Expression == stripped);
    }

    /// <summary>The field a write of a member of <c>OpenApiInfo</c> sets; a nested object, every field of it.</summary>
    private static string FieldOfInfoMember(string member) => member switch
    {
        "Contact"      => InfoFieldContactName,
        "License"      => FieldLicenseName,
        "ExternalDocs" => FieldExternalDocsUrl,
        _              => member,
    };

    /// <summary>The fields of the nested objects of <c>OpenApiInfo</c>, by the member of the info and the member of the nested object.</summary>
    private static readonly (string Member, (string Member, string Field)[] Fields)[] NestedFields =
    [
        ("Contact", [("Name", InfoFieldContactName), ("Email", FieldContactEmail), ("Url", FieldContactUrl)]),
        ("License", [("Name", FieldLicenseName), ("Url", FieldLicenseLink), ("Identifier", FieldLicenseLink)]),
        ("ExternalDocs", [("Url", FieldExternalDocsUrl), ("Description", FieldExternalDocsDescription)]),
    ];

    /// <summary>The field a scalar member of <c>OpenApiInfo</c> sets, or <see langword="null"/> for any other member.</summary>
    private static string? ScalarField(string member) => member switch
    {
        "Title"          => InfoFieldTitle,
        "Description"    => InfoFieldDescription,
        "Version"        => "Version",
        "Summary"        => "Summary",
        "TermsOfService" => "TermsOfService",
        _                => null,
    };

    /// <summary>
    /// The fields the <c>OpenApiInfo</c> views of a declaration write — whatever their values are: a value
    /// the tool cannot read is still written when the declaration runs. A nested object that is not a
    /// creation may write every field of it; one known to be absent (<c>null</c>, <c>default</c>) writes none.
    /// An info whose value the walk did not compute, or that went to code the tool does not read, may write
    /// every field.
    /// </summary>
    private static IReadOnlyList<string> WrittenFields(IEnumerable<ObjectView> views)
    {
        var fields = new List<string>();
        foreach (var view in views)
        {
            if (view.Failure != null || view.UnwrittenFailure != null)
            {
                fields.AddRange(AllFields);
                continue;
            }

            foreach (var member in view.Members)
            {
                if (ScalarField(member.Name) is { } scalar)
                {
                    fields.Add(scalar);
                    continue;
                }
                if (NestedFields.FirstOrDefault(n => n.Member == member.Name) is not { Fields: { } map })
                    continue;
                var nested = member.Value;
                // A nested object that is known to be absent (null, default) sets none of its fields (InfoMetadata.OrElse);
                // one that is not an object, or not computed, may set every one of them.
                var written = nested.Failure != null || nested.UnwrittenFailure != null || !nested.IsObject
                    ? IsNoValue(nested.Value) && nested.Failure == null ? [] : map.Select(m => m.Field)
                    : nested.Members.SelectMany(n => map.Where(m => m.Member == n.Name).Select(m => m.Field));
                var list = written.ToList();
                // Only a declaration that gives a url takes part in the root externalDocs.
                if (member.Name == "ExternalDocs" && !list.Contains(FieldExternalDocsUrl))
                    continue;
                fields.AddRange(list);
            }
        }
        return fields;
    }

    /// <summary>
    /// The fields an applied declaration leaves unknown because the walk did not compute their values (US-5,
    /// ПР-7): a field written under a condition with no unconditional write after it; every field of an info,
    /// or of a nested object, that is not computed; every field not written after the object went to code the
    /// tool does not read.
    /// </summary>
    private static IReadOnlyList<string> NotComputedFields(IEnumerable<ObjectView> views)
    {
        var fields = new List<string>();
        foreach (var view in views)
        {
            if (view.Version != ObjectViewVersion.AccumulatedWrites)
                continue;
            if (view.Failure != null)
            {
                fields.AddRange(AllFields);
                continue;
            }

            var known = new HashSet<string>(StringComparer.Ordinal);
            foreach (var member in view.Members)
            {
                if (ScalarField(member.Name) is { } scalar)
                {
                    if (member.Value.Failure != null)
                        fields.Add(scalar);
                    else
                        known.Add(scalar);
                    continue;
                }
                if (NestedFields.FirstOrDefault(n => n.Member == member.Name) is not { Fields: { } map })
                    continue;
                var nested = member.Value;
                if (nested.Failure != null)
                {
                    fields.AddRange(map.Select(m => m.Field));
                    continue;
                }
                foreach (var (nestedMember, field) in map)
                {
                    if (nested.Member(nestedMember) is { } written)
                    {
                        if (written.Value.Failure != null)
                            fields.Add(field);
                        else
                            known.Add(field);
                    }
                    else if (nested.UnwrittenFailure != null)
                        fields.Add(field);
                    else
                        known.Add(field);
                }
            }

            if (view.UnwrittenFailure != null)
                fields.AddRange(AllFields.Where(f => !known.Contains(f)));
        }
        return fields.Distinct(StringComparer.Ordinal).ToList();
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
    /// The fields of the <c>OpenApiInfo</c> views of a <c>SwaggerDoc</c> / <c>AddOpenApi</c> declaration —
    /// <c>Title</c>, <c>Description</c>, <c>Version</c>, <c>Summary</c>, <c>TermsOfService</c>, <c>Contact</c>,
    /// <c>License</c> — from literals and in-project constants, as the initializer writes them or as several
    /// statements left them; other values, and values the walk did not compute, are skipped, never evaluated.
    /// </summary>
    private static InfoMetadata TryExtractInfoMetadata(IEnumerable<ObjectView> views, CSharpCompilation? compilation, string? sourceRoot)
    {
        var result = new InfoMetadata();
        foreach (var view in views)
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
            string? Text(ObjectView value) => value.Failure == null ? InvocationMatcher.GetStringValue(value.Value, compilation) : null;
            string? Uri(ObjectView value) => value.Failure == null ? TryExtractUriLiteral(value.Value, compilation) : null;

            foreach (var member in view.Members)
            {
                var value = member.Value;
                switch (member.Name)
                {
                    case "Title":
                        title = Text(value);
                        Locate(InfoFieldTitle, title, value.Value);
                        break;
                    case "Description":
                        description = Text(value);
                        Locate(InfoFieldDescription, description, value.Value);
                        break;
                    case "Version":
                        version = Text(value);
                        break;
                    case "Summary":
                        summary = Text(value);
                        break;
                    case "TermsOfService":
                        termsOfService = Uri(value);
                        break;
                    // The same normalization as the diagnostics: parentheses around the creation are read through.
                    case "Contact" when value.IsObject:
                        string? contactName = null, email = null, contactUrl = null;
                        foreach (var field in value.Members)
                        {
                            switch (field.Name)
                            {
                                case "Name":
                                    contactName = Text(field.Value);
                                    Locate(InfoFieldContactName, contactName, field.Value.Value);
                                    break;
                                case "Email": email = Text(field.Value); break;
                                case "Url":   contactUrl = Uri(field.Value); break;
                            }
                        }
                        if (contactName != null || email != null || contactUrl != null)
                            contact = new ContactMetadata(contactName, email, contactUrl);
                        break;
                    case "License" when value.IsObject:
                        string? name = null, url = null, identifier = null;
                        foreach (var field in value.Members)
                        {
                            switch (field.Name)
                            {
                                case "Name":       name = Text(field.Value); break;
                                case "Identifier": identifier = Text(field.Value); break;
                                case "Url":        url = Uri(field.Value); break;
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
    /// Attempts to extract root-level externalDocs from a <c>SwaggerDoc</c> or <c>AddOpenApi</c> declaration:
    /// the <c>ExternalDocs</c> of its <c>OpenApiInfo</c> views, written in an initializer or by several statements.
    /// </summary>
    private static (string? url, string? description) RootExternalDocs(IEnumerable<ObjectView> views, CSharpCompilation? compilation)
    {
        foreach (var view in views)
        {
            if (view.Member("ExternalDocs") is not { } member)
                continue;
            var docs = member.Value;
            // new OpenApiExternalDocs { … } or the target-typed new() { … }; loose type check on the explicit form.
            if (!docs.IsObject || docs.Creation is { } creation && !ObjectCreations.Creates(creation, name => name.Contains("ExternalDoc", StringComparison.Ordinal)))
                return (null, null);
            var url = docs.Member("Url") is { Value: { Failure: null } urlValue } ? TryExtractUriLiteral(urlValue.Value, compilation) : null;
            var description = docs.Member("Description") is { Value: { Failure: null } text } ? InvocationMatcher.GetStringValue(text.Value, compilation) : null;
            return (url, description);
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
    /// <c>name:</c> / <c>documentName:</c>, else the first positional one, read by <paramref name="name"/>: as the
    /// walk computed it, or as a literal or an in-project constant. <c>AddOpenApi</c> without a name — no argument, or only the options (a lambda, a method group,
    /// a delegate) — declares <c>v1</c>, and its names are compared in lower case, as ASP.NET Core registers
    /// them; Swashbuckle compares its names as they are.
    /// </summary>
    private static string? DocumentKey(InvocationExpressionSyntax invocation, CSharpCompilation? compilation, Func<ExpressionSyntax, string?> name)
    {
        var isSwaggerDoc = InvocationMatcher.GetSimpleMethodName(invocation.Expression) == "SwaggerDoc";
        var (named, positional) = Arguments(invocation, compilation);
        var argument = named.GetValueOrDefault(isSwaggerDoc ? "name" : "documentName");
        if (argument == null && positional.Count > 0
            && (isSwaggerDoc || positional.Count > 1 || !IsOpenApiOptions(positional[0].Expression, compilation)))
            argument = positional[0];

        if (isSwaggerDoc)
        {
            var swaggerDocName = argument == null ? null : name(argument.Expression);
            return swaggerDocName == null ? null : "SwaggerDoc:" + swaggerDocName;
        }

        var documentName = argument == null ? DefaultOpenApiDocumentName : name(argument.Expression);
        return documentName == null ? null : "AddOpenApi:" + documentName.ToLowerInvariant();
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

    /// <summary>The CLI flags that set <paramref name="field"/> of the info instead of the source.</summary>
    private static IEnumerable<string> FlagsOfField(string field) => field switch
    {
        InfoFieldTitle               => ["--title"],
        InfoFieldDescription         => ["--description"],
        "Version"                    => ["--version"],
        "Summary"                    => ["--summary"],
        "TermsOfService"             => ["--terms-of-service"],
        InfoFieldContactName         => ["--contact-name"],
        FieldContactEmail            => ["--contact-email"],
        FieldContactUrl              => ["--contact-url"],
        FieldLicenseName             => ["--license-name"],
        FieldLicenseLink             => ["--license-url", "--license-identifier"],
        _                            => [],
    };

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

        void Deliver(string place, SyntaxNode at, string value, string what, string[] flags)
        {
            var where = SourceLocations.Of(at, context);
            var hint = flags.Length == 0 ? "" : $" Set it with {string.Join(" / ", flags)}.";
            DiagnosticBag.Deliver(onDiagnostic, new ExtractionDiagnostic
            {
                Code           = ExtractionDiagnosticCodes.DocumentMetadataNotStatic,
                Message        = $"{where}: {place}: {value} {what}{hint}",
                SourceLocation = where,
                Subjects       = [place, value, .. flags],
            });
        }

        void Report(string place, ExpressionSyntax value, string what, params string[] flags)
        {
            if (IsNoValue(value))
                return;
            Deliver(place, value, value.ToString(), what, flags);
        }

        void ReportCreation(string place, ExpressionSyntax value, params string[] flags) =>
            Report(place, value, "is not an object creation the extractor can read — its fields are not written.", flags);

        void ReportValue(string place, ExpressionSyntax value, params string[] flags) =>
            Report(place, value, "cannot be resolved statically — the field is not written.", flags);

        // A value the walk did not compute from several statements (US-5): reported where it stopped being known.
        void ReportNotComputed(string place, ObjectView value, FailedValue failure, params string[] flags) =>
            Deliver(place, failure.Place, value.Expression.ToString(), failure.Kind switch
            {
                ValueFailureKind.ConditionalWrite => "is written on some paths only — the field is not written.",
                ValueFailureKind.Escaped => "goes to code the extractor does not read — the fields it may set are not written.",
                _ => "is not one object the extractor can follow — its fields are not written.",
            }, flags);

        void CheckMembers(ObjectView creation, string owner, params (string Member, string[] Flags)[] members)
        {
            foreach (var member in creation.Members)
            {
                if (members.FirstOrDefault(m => m.Member == member.Name) is not { Member: not null } known)
                    continue;
                if (member.Value.Failure is { } failure)
                    ReportNotComputed($"{owner}.{member.Name}", member.Value, failure, known.Flags);
                else if (member.Value.UnwrittenFailure is { } escaped)
                {
                    // The nested object went where the walk does not follow it: none of its fields is known, and no
                    // write after that makes one known again (US-5 «уход») — the warning names the flag of each.
                    var unknown = NotComputedFields([creation]).Where(f => f.StartsWith(member.Name + ".", StringComparison.Ordinal)).ToList();
                    if (unknown.Count > 0)
                        ReportNotComputed($"{owner}.{member.Name}", member.Value, escaped, [.. unknown.SelectMany(FlagsOfField).Distinct(StringComparer.Ordinal)]);
                }
                // A value known to be absent (null, default — through a variable too) is no loss.
                else if (!member.Value.IsObject && !IsNoValue(member.Value.Value))
                    ReportCreation($"{owner}.{member.Name}", Written(member), known.Flags);
            }
        }

        // The value as written at the write — parentheses and casts kept: the place and the text of the warning.
        static ExpressionSyntax Written(ViewMember member) => member.Place is AssignmentExpressionSyntax { Right: var right } ? right : member.Value.Value;

        // The string fields read from a creation: a value that is neither a literal nor a constant is reported.
        void CheckValues(ObjectView creation, string owner, params (string Member, bool IsUri, string[] Flags)[] fields)
        {
            foreach (var member in creation.Members)
            {
                if (fields.FirstOrDefault(f => f.Member == member.Name) is not { Member: not null } field)
                    continue;
                if (member.Value.Failure is { } failure)
                {
                    ReportNotComputed($"{owner}.{member.Name}", member.Value, failure, field.Flags);
                    continue;
                }
                var value = field.IsUri
                    ? TryExtractUriLiteral(member.Value.Value, compilation)
                    : InvocationMatcher.GetStringValue(member.Value.Value, compilation);
                if (value == null && !IsNoValue(member.Value.Value))
                    ReportValue($"{owner}.{member.Name}", Written(member), field.Flags);
            }
        }

        // Only the declarations of the document built: another document's info is not read, so its values
        // are no loss of this one, and a flag would set them on the wrong document.
        foreach (var declaration in declarations)
        {
            IEnumerable<ObjectView> views;
            if (declaration.Computed is { } computed)
            {
                var place = declaration.SwaggerDoc != null ? "SwaggerDoc info" : "AddOpenApi Info";
                if (computed.Failure is { } failure)
                    ReportNotComputed(place, computed, failure, InfoFlags);
                else if (computed.UnwrittenFailure is { } escaped)
                {
                    // The object went where the walk does not follow it: none of its fields is known, and no write after
                    // that makes one known again (US-5 «уход») — the warning names the flag of each.
                    var unknown = NotComputedFields([computed]);
                    if (unknown.Count > 0)
                        ReportNotComputed(place, computed, escaped, [.. unknown.SelectMany(FlagsOfField).Distinct(StringComparer.Ordinal)]);
                }
                else if (!computed.IsObject)
                    ReportCreation(place, computed.Value, InfoFlags);
                views = computed.Failure == null && computed.IsObject ? [computed] : [];
            }
            else if (declaration.SwaggerDoc is { } invocation)
            {
                if (SwaggerDocInfoArgument(invocation) is { } info && ObjectCreations.Of(info.Expression) == null)
                    ReportCreation("SwaggerDoc info", info.Expression, InfoFlags);
                views = InfoCreations(invocation).Select(c => ObjectView.Of(c)).ToList();
            }
            else
            {
                var assignment = declaration.InfoAssignment!;
                var creation = ObjectCreations.Of(assignment.Right);
                if (creation == null)
                    ReportCreation("AddOpenApi Info", assignment.Right, InfoFlags);
                views = creation == null ? [] : [ObjectView.Of(creation)];
            }

            foreach (var view in views)
            {
                CheckMembers(view, "OpenApiInfo", ("Contact", ContactFlags), ("License", LicenseFlags), ("ExternalDocs", []));
                CheckValues(view, "OpenApiInfo",
                    ("Title", false, ["--title"]), ("Description", false, ["--description"]), ("Version", false, ["--version"]),
                    ("Summary", false, ["--summary"]), ("TermsOfService", true, ["--terms-of-service"]));
                foreach (var member in view.Members)
                {
                    if (member.Value.Failure != null || !member.Value.IsObject)
                        continue;
                    switch (member.Name)
                    {
                        case "Contact":
                            CheckValues(member.Value, "OpenApiContact",
                                ("Name", false, ["--contact-name"]), ("Email", false, ["--contact-email"]), ("Url", true, ["--contact-url"]));
                            break;
                        case "License":
                            CheckValues(member.Value, "OpenApiLicense",
                                ("Name", false, ["--license-name"]), ("Url", true, ["--license-url"]), ("Identifier", false, ["--license-identifier"]));
                            break;
                        case "ExternalDocs":
                            CheckValues(member.Value, "OpenApiExternalDocs", ("Url", true, []), ("Description", false, []));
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
                var view = ObjectView.Of(creation);
                CheckMembers(view, "OpenApiTag", ("ExternalDocs", []));
                foreach (var member in view.Members)
                {
                    if (member.Name == "ExternalDocs" && member.Value.IsObject)
                        CheckValues(member.Value, "OpenApiExternalDocs", ("Url", true, []), ("Description", false, []));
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
