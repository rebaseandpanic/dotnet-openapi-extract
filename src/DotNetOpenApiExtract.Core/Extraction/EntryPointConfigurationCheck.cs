using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using DotNetOpenApiExtract.Core.Diagnostics;
using DotNetOpenApiExtract.Core.SourceAnalysis;
using DotNetOpenApiExtract.Core.SourceAnalysis.Configuration;

namespace DotNetOpenApiExtract.Core.Extraction;

/// <summary>
/// Warns of configuration of the document the walk from the entry point did not reach (US-8): one
/// <see cref="ExtractionDiagnosticCodes.DocumentConfigurationNotInEntryPoint"/> on each configuration node
/// of the compiled sources that the trace of the configuration does not reach, and — as before — one when
/// the assembly references Swashbuckle or Microsoft.AspNetCore.OpenApi while no registration of them in the
/// sources is reached.
/// </summary>
/// <remarks>
/// <para>
/// The configuration nodes are those of the configuration surface: the listed calls (<c>SwaggerDoc</c>,
/// <c>AddOpenApi</c>, <c>AddSecurityDefinition</c>, <c>AddSecurityRequirement</c>, <c>AddJwtBearer</c>,
/// <c>AddSwaggerGen</c> and <c>AddApiExplorer</c> with a delegate, <c>AddJsonOptions</c>,
/// <c>ConfigureHttpJsonOptions</c>, <c>Configure</c> / <c>PostConfigure</c> / <c>…All</c> of options of the
/// document) recognized by their bound symbol, or without one by their name; and the options classes,
/// recognized by the options interfaces they implement. The check reads every compiled tree, whatever
/// packages the assembly references: a project that only configures JSON is checked too.
/// </para>
/// <para>
/// A node is reached when the walk reached it, whatever it made of it: an action not applied has its own
/// warning (ПР-9), and a registration without actions configures nothing. An options class is reached when
/// the walk entered its <c>Configure</c> or <c>PostConfigure</c>. A deferred node — <c>…&lt;OpenApiOptions&gt;</c>,
/// an options class of <c>OpenApiOptions</c>, an <c>IConfigureNamedOptions&lt;T&gt;</c> — is never reached:
/// its body is not read and each one gives the warning.
/// </para>
/// <para>
/// A call in a branch of <c>#if</c> the build did not take is not in the compiled trees and gives the
/// warning of US-7 instead (<see cref="InactiveBranchScanner"/>); so does an options class registered in such
/// branches and referenced nowhere in the compiled code outside its declaration. The check of a package whose
/// configuration the build left out that way is not given, unless it has an active candidate of its own: a call
/// of the entry point named after the package that is not a method of the project, or a call of the package the
/// walk did not reach.
/// </para>
/// <para>
/// When the PDB matches several sets of files equally well, the configuration is not read at all and no
/// tree is scanned: the warning of the ambiguity stands alone.
/// </para>
/// </remarks>
internal static class EntryPointConfigurationCheck
{
    private static readonly string[] Packages = ["Swashbuckle.AspNetCore.SwaggerGen", "Microsoft.AspNetCore.OpenApi"];

    private static readonly string[] Registrations = ["AddSwaggerGen", "AddOpenApi"];

    private const string Swashbuckle = ConfigurationNodes.Swashbuckle;

    /// <summary>Reports to <paramref name="onDiagnostic"/> the configuration the walk did not reach.</summary>
    public static void Check(SourceAnalysisContext context, Assembly assembly, Action<ExtractionDiagnostic> onDiagnostic)
    {
        if (context.EntryPointNode is not { } entryPoint || !context.IsConfigurationReadable || context.CompilationResult is not { } compilation)
            return;

        var trace = context.Trace;
        var nodes = compilation.SyntaxTrees.SelectMany(tree => ConfigurationNodes.Of(tree, compilation.Compilation)).ToList();
        var unreached = nodes.Where(n => n.Deferred || !trace.IsReached(n.Node)).ToList();

        // One reason, one warning (ПР-9): an options class whose only registrations stand in inactive branches
        // of #if has the warning of US-7 at them, not one of its own here. The class is told by its symbol.
        var inactive = context.InactiveBranches;
        foreach (var node in unreached)
        {
            if (node.Node is TypeDeclarationSyntax type
                && compilation.Compilation.GetSemanticModel(type.SyntaxTree).GetDeclaredSymbol(type) is INamedTypeSymbol symbol
                && inactive.IsRegisteredOnlyInInactiveBranches(symbol))
                continue;
            Deliver(onDiagnostic, context, node);
        }

        PackageCheck(context, compilation, assembly, entryPoint, nodes, unreached, onDiagnostic);
    }

    // =========================================================================
    // Warnings
    // =========================================================================

    private const string Consequence =
        "its values are not in the document. Set them with --title, --version, --description, --summary, --contact-name, " +
        "--contact-email, --contact-url, --license-name, --license-url, --license-identifier and --terms-of-service, or with " +
        "--naming-policy for the JSON names.";

    private static void Deliver(Action<ExtractionDiagnostic> onDiagnostic, SourceAnalysisContext context, ConfigurationNode node)
    {
        var place = node.Node is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member } ? member.Name : node.Node;
        var where = SourceLocations.Of(place, context);
        var what = node.Deferred
            ? $"{node.Name} is a form of configuration the tool does not read (options of AddOpenApi configured outside its call, " +
              "IConfigureNamedOptions<T>), so the walk from the entry point never reaches it"
            : $"the walk from the entry point did not reach the configuration {node.Name}: it is registered in a way the tool does not " +
              "follow (reflection, assembly scanning, a delegate passed to a method of another assembly, a local function that is not " +
              "called, an unsupported form of registration)";
        DiagnosticBag.Deliver(onDiagnostic, new ExtractionDiagnostic
        {
            Code           = ExtractionDiagnosticCodes.DocumentConfigurationNotInEntryPoint,
            Message        = $"{where}: {what}; {Consequence}",
            SourceLocation = where,
            Subjects       = [node.Name],
        });
    }

    /// <summary>
    /// The check of the packages, as before: the assembly references Swashbuckle or
    /// Microsoft.AspNetCore.OpenApi and no configuration of that package in the sources is reached (no
    /// registration, no <c>SwaggerDoc</c> or security call, no options of it) — the configuration lives where
    /// the tool does not see it (a shared library, an extension method without a declaration). Each package is
    /// checked on its own: one warning per package without a reached configuration, named in its subjects, at
    /// the first call of the entry point named after it (else the entry point). It is not given when a node of
    /// that package at that call has its own warning of US-8, or when the configuration of the package stands in
    /// an inactive branch (US-7) and the check has no active candidate besides; the configuration of JSON or of
    /// the API explorer does not count.
    /// </summary>
    private static void PackageCheck(
        SourceAnalysisContext context, SourceCompilationResult compilation, Assembly assembly, SyntaxNode entryPoint,
        IReadOnlyList<ConfigurationNode> nodes, IReadOnlyList<ConfigurationNode> unreached, Action<ExtractionDiagnostic> onDiagnostic)
    {
        var packages = assembly.GetReferencedAssemblies()
            .Select(a => a.Name)
            .Where(name => name != null && Packages.Contains(name, StringComparer.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (packages.Count == 0)
            return;

        // Each package is checked on its own: it is configured when a configuration node of it is reached, or a
        // registration of it without arguments (AddSwaggerGen()) that configures nothing.
        foreach (var package in packages)
        {
            if (nodes.Any(n => n.Package == package && !unreached.Contains(n)) || ReachedBareRegistration(context, package))
                continue;

            // The place: the first call of the entry point named after the package (an extension method such as
            // AddApiSwagger(), AddApiOpenApi()), else the entry point.
            var marker = package == Swashbuckle ? "Swagger" : "OpenApi";
            var place = entryPoint.DescendantNodes().OfType<InvocationExpressionSyntax>()
                .FirstOrDefault(i => InvocationMatcher.GetSimpleMethodName(i.Expression) is { } name && name.Contains(marker, StringComparison.OrdinalIgnoreCase))
                ?? entryPoint;

            // The configuration of this package the build left out by its symbols has the warning of US-7 — the same
            // registration, when the check has no active candidate of its own: no call of the entry point named after
            // the package other than of a method of the project (the walk enters it, its body is read), and no call of
            // the package the walk did not reach.
            if (context.InactiveBranches is { SymbolsKnown: true } scan && scan.Calls.Any(c => c.Package == package)
                && (place == entryPoint || IsMethodOfTheProject(compilation, place)) && !HasUnreachedCall(context, package, nodes, unreached))
                continue;

            // A node of this package with its own warning of US-8 at the place says it already: the check of this
            // package is that warning; another package keeps its own.
            if (unreached.Any(n => n.Node == place && n.Package == package))
                continue;

            var where = SourceLocations.Of(place, context);
            DiagnosticBag.Deliver(onDiagnostic, new ExtractionDiagnostic
            {
                Code           = ExtractionDiagnosticCodes.DocumentConfigurationNotInEntryPoint,
                Message        = $"{where}: no Swagger / OpenAPI configuration is reached from the entry point ({package} is " +
                                 "referenced). If it is in code the tool does not read (a library, a method without a declaration in the " +
                                 "sources), the document lacks its title, description, license, security schemes and requirements. Set them " +
                                 "with --title, --version, --description, --summary, --contact-name, --contact-email, --contact-url, " +
                                 "--license-name, --license-url, --license-identifier and --terms-of-service.",
                SourceLocation = where,
                Subjects       = [package],
            });
        }
    }

    /// <summary>
    /// Whether the compiled code holds a call of <paramref name="package"/> the walk did not reach: a configuration
    /// call of the package, or its registration without arguments — not a method of the project of the same name.
    /// A call in the body of an options class is the configuration of that class, not a registration of its own,
    /// and does not count.
    /// </summary>
    private static bool HasUnreachedCall(
        SourceAnalysisContext context, string package, IReadOnlyList<ConfigurationNode> nodes, IReadOnlyList<ConfigurationNode> unreached)
    {
        var classes = nodes.Where(n => n.Node is TypeDeclarationSyntax).Select(n => n.Node).ToHashSet();
        return unreached.Any(n => n.Node is InvocationExpressionSyntax && n.Package == package && !n.Node.Ancestors().Any(classes.Contains))
            || context.CompilationResult!.SyntaxTrees
                .SelectMany(tree => tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
                .Any(invocation => invocation.ArgumentList.Arguments.Count == 0
                                   && ConfigurationSurface.MethodName(invocation.Expression) is { } name
                                   && Registrations.Contains(name, StringComparer.Ordinal)
                                   && ConfigurationNodes.PackageOfCall(name) == package
                                   && !context.Trace.IsReached(invocation)
                                   && !IsMethodOfTheProject(context.CompilationResult!, invocation));
    }

    /// <summary>Whether <paramref name="node"/> is a call of a method declared in the sources of the project.</summary>
    private static bool IsMethodOfTheProject(SourceCompilationResult compilation, SyntaxNode node) =>
        node is InvocationExpressionSyntax invocation
        && compilation.Compilation.GetSemanticModel(invocation.SyntaxTree).GetSymbolInfo(invocation).Symbol is IMethodSymbol method
        && ConfigurationSurface.IsDeclaredInSource(method);

    /// <summary>
    /// Whether the walk reached <c>AddSwaggerGen()</c> / <c>AddOpenApi()</c> without arguments — not a
    /// configuration node, but a registration of the package that configures nothing.
    /// </summary>
    private static bool ReachedBareRegistration(SourceAnalysisContext context, string package) =>
        context.CompilationResult!.SyntaxTrees
            .SelectMany(tree => tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
            .Any(invocation => invocation.ArgumentList.Arguments.Count == 0
                               && ConfigurationSurface.MethodName(invocation.Expression) is { } name
                               && Registrations.Contains(name, StringComparer.Ordinal)
                               && ConfigurationNodes.PackageOfCall(name) == package
                               && context.Trace.IsReached(invocation));
}
