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
/// When the PDB matches several sets of files equally well, the configuration is not read at all and no
/// tree is scanned: the warning of the ambiguity stands alone.
/// </para>
/// </remarks>
internal static class EntryPointConfigurationCheck
{
    private static readonly string[] Packages = ["Swashbuckle.AspNetCore.SwaggerGen", "Microsoft.AspNetCore.OpenApi"];

    private static readonly string[] Registrations = ["AddSwaggerGen", "AddOpenApi"];

    /// <summary>The listed registrations whose type argument names the options they configure.</summary>
    private static readonly string[] TypedRegistrations = ["Configure", "PostConfigure", "ConfigureAll", "PostConfigureAll"];

    /// <summary>
    /// A configuration node of the sources: its node, the name the warning gives, whether it is deferred,
    /// and whether it configures Swashbuckle or AddOpenApi (the packages of the package check).
    /// </summary>
    private sealed record ConfigurationNode(SyntaxNode Node, string Name, bool Deferred, string? Package);

    private const string Swashbuckle = "Swashbuckle.AspNetCore.SwaggerGen";
    private const string OpenApi = "Microsoft.AspNetCore.OpenApi";

    /// <summary>The package a listed call configures by its name, if any.</summary>
    private static string? PackageOfCall(string name) => name switch
    {
        "SwaggerDoc" or "AddSecurityDefinition" or "AddSecurityRequirement" or "AddSwaggerGen" => Swashbuckle,
        "AddOpenApi" => OpenApi,
        _ => null,
    };

    /// <summary>The package whose options <paramref name="kind"/> are, if any.</summary>
    private static string? PackageOfOptions(OptionsKind? kind) => kind switch
    {
        OptionsKind.SwaggerGen => Swashbuckle,
        OptionsKind.OpenApi => OpenApi,
        _ => null,
    };

    /// <summary>Reports to <paramref name="onDiagnostic"/> the configuration the walk did not reach.</summary>
    public static void Check(SourceAnalysisContext context, Assembly assembly, Action<ExtractionDiagnostic> onDiagnostic)
    {
        if (context.EntryPointNode is not { } entryPoint || !context.IsConfigurationReadable || context.CompilationResult is not { } compilation)
            return;

        var trace = context.Trace;
        var nodes = compilation.SyntaxTrees.SelectMany(tree => NodesOf(tree, compilation.Compilation)).ToList();
        var unreached = nodes.Where(n => n.Deferred || !trace.IsReached(n.Node)).ToList();
        foreach (var node in unreached)
            Deliver(onDiagnostic, context, node);

        PackageCheck(context, assembly, entryPoint, nodes, unreached, onDiagnostic);
    }

    // =========================================================================
    // Configuration nodes
    // =========================================================================

    private static IEnumerable<ConfigurationNode> NodesOf(SyntaxTree tree, Microsoft.CodeAnalysis.CSharp.CSharpCompilation compilation)
    {
        var model = compilation.ContainsSyntaxTree(tree) ? compilation.GetSemanticModel(tree) : null;
        foreach (var node in tree.GetRoot().DescendantNodes())
        {
            var found = node switch
            {
                InvocationExpressionSyntax invocation => CallNode(invocation, model),
                TypeDeclarationSyntax { BaseList: not null } type => ClassNode(type, model),
                _ => null,
            };
            if (found != null)
                yield return found;
        }
    }

    /// <summary>The configuration node <paramref name="invocation"/> is: by its bound symbol, else by its name.</summary>
    private static ConfigurationNode? CallNode(InvocationExpressionSyntax invocation, SemanticModel? model)
    {
        if (ConfigurationSurface.MethodName(invocation.Expression) is not { } name || !ConfigurationSurface.ListedCalls.Contains(name))
            return null;
        if (ConfigurationSurface.ListedOnlyWithDelegate.Contains(name) && invocation.ArgumentList.Arguments.Count == 0)
            return null;

        if (model?.GetSymbolInfo(invocation).Symbol is IMethodSymbol symbol)
        {
            // A method of the project is never a call of the surface, whatever its name.
            if (ConfigurationSurface.IsDeclaredInSource(symbol)
                || ConfigurationSurface.Recognize(invocation, symbol, tracedReceiver: null, tracedOptions: null) is not { } surface
                || surface.Kind is not (SurfaceKind.ConfigurationCall or SurfaceKind.Registration or SurfaceKind.SectionBinding))
                return null;
            return new ConfigurationNode(invocation, name, surface.Deferred, PackageOfCall(name) ?? PackageOfOptions(surface.Options));
        }

        // Without a symbol, by the syntax: a registration of options names the options type of the document.
        if (TypedRegistrations.Contains(name, StringComparer.Ordinal))
        {
            var typeArgument = invocation.Expression switch
            {
                MemberAccessExpressionSyntax { Name: GenericNameSyntax { TypeArgumentList.Arguments: [var argument] } } => argument,
                GenericNameSyntax { TypeArgumentList.Arguments: [var argument] } => argument,
                _ => null,
            };
            if (typeArgument == null || ConfigurationSurface.OptionsOfTypeSyntax(typeArgument) is not { } options)
                return null;
            return new ConfigurationNode(invocation, name, options == OptionsKind.OpenApi, PackageOfOptions(options));
        }

        return new ConfigurationNode(invocation, name, Deferred: false, PackageOfCall(name));
    }

    /// <summary>The options class <paramref name="type"/> is: by the interfaces its symbol implements, else by its base list.</summary>
    private static ConfigurationNode? ClassNode(TypeDeclarationSyntax type, SemanticModel? model)
    {
        var shapes = model?.GetDeclaredSymbol(type) is INamedTypeSymbol symbol
            ? symbol.AllInterfaces.Select(ConfigurationSurface.OptionsInterfaceOfSymbol).ToList()
            : type.BaseList!.Types.Select(t => ConfigurationSurface.OptionsInterfaceOf(t.Type)).ToList();
        var found = shapes.Where(s => s != null).Select(s => s!.Value).ToList();
        if (found.Count == 0)
            return null;
        return new ConfigurationNode(type, type.Identifier.Text, found.Any(s => s.Deferred),
            found.Select(s => PackageOfOptions(s.Options)).FirstOrDefault(p => p != null));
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
    /// that package at that call has its own warning of US-8; the configuration of JSON or of the API explorer
    /// does not count.
    /// </summary>
    private static void PackageCheck(
        SourceAnalysisContext context, Assembly assembly, SyntaxNode entryPoint,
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
            // AddApiSwagger(), AddApiOpenApi()), else the entry point. A node of this package with its own warning
            // of US-8 there says it already: the check of this package is that warning; another package keeps its own.
            var marker = package == Swashbuckle ? "Swagger" : "OpenApi";
            var place = entryPoint.DescendantNodes().OfType<InvocationExpressionSyntax>()
                .FirstOrDefault(i => InvocationMatcher.GetSimpleMethodName(i.Expression) is { } name && name.Contains(marker, StringComparison.OrdinalIgnoreCase))
                ?? entryPoint;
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
    /// Whether the walk reached <c>AddSwaggerGen()</c> / <c>AddOpenApi()</c> without arguments — not a
    /// configuration node, but a registration of the package that configures nothing.
    /// </summary>
    private static bool ReachedBareRegistration(SourceAnalysisContext context, string package) =>
        context.CompilationResult!.SyntaxTrees
            .SelectMany(tree => tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
            .Any(invocation => invocation.ArgumentList.Arguments.Count == 0
                               && ConfigurationSurface.MethodName(invocation.Expression) is { } name
                               && Registrations.Contains(name, StringComparer.Ordinal)
                               && PackageOfCall(name) == package
                               && context.Trace.IsReached(invocation));
}
