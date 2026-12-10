using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DotNetOpenApiExtract.Core.SourceAnalysis.Configuration;

/// <summary>
/// A configuration node of the sources (the list of US-8): its node, the name a warning gives, whether it
/// is deferred, and whether it configures Swashbuckle or AddOpenApi (the packages of the package check).
/// </summary>
internal sealed record ConfigurationNode(SyntaxNode Node, string Name, bool Deferred, string? Package);

/// <summary>
/// The one recognition of the configuration nodes of the sources: the listed calls by their bound symbol,
/// or without one by their name, and the options classes by the options interfaces they implement.
/// </summary>
internal static class ConfigurationNodes
{
    /// <summary>The package Swashbuckle's configuration belongs to.</summary>
    public const string Swashbuckle = "Swashbuckle.AspNetCore.SwaggerGen";

    /// <summary>The package AddOpenApi's configuration belongs to.</summary>
    public const string OpenApi = "Microsoft.AspNetCore.OpenApi";

    /// <summary>The listed registrations whose type argument names the options they configure.</summary>
    private static readonly string[] TypedRegistrations = ["Configure", "PostConfigure", "ConfigureAll", "PostConfigureAll"];

    /// <summary>The package a listed call configures by its name, if any.</summary>
    public static string? PackageOfCall(string name) => name switch
    {
        "SwaggerDoc" or "AddSecurityDefinition" or "AddSecurityRequirement" or "AddSwaggerGen" => Swashbuckle,
        "AddOpenApi" => OpenApi,
        _ => null,
    };

    /// <summary>The package whose options <paramref name="kind"/> are, if any.</summary>
    public static string? PackageOfOptions(OptionsKind? kind) => kind switch
    {
        OptionsKind.SwaggerGen => Swashbuckle,
        OptionsKind.OpenApi => OpenApi,
        _ => null,
    };

    /// <summary>The configuration nodes of <paramref name="tree"/>, in the order of the tree.</summary>
    public static IEnumerable<ConfigurationNode> Of(SyntaxTree tree, CSharpCompilation compilation)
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

    /// <summary>
    /// The configuration node <paramref name="invocation"/> is: by its bound symbol when
    /// <paramref name="model"/> binds it, else by its name.
    /// </summary>
    public static ConfigurationNode? CallNode(InvocationExpressionSyntax invocation, SemanticModel? model)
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
            if (TypedOptions(invocation) is not { } options)
                return null;
            return new ConfigurationNode(invocation, name, options == OptionsKind.OpenApi, PackageOfOptions(options));
        }

        return new ConfigurationNode(invocation, name, Deferred: false, PackageOfCall(name));
    }

    /// <summary>
    /// The options type the one type argument of a <c>Configure&lt;T&gt;</c>-like call names, by its syntax;
    /// <see langword="null"/> when it names none of the document.
    /// </summary>
    public static OptionsKind? TypedOptions(InvocationExpressionSyntax invocation)
    {
        var typeArgument = invocation.Expression switch
        {
            MemberAccessExpressionSyntax { Name: GenericNameSyntax { TypeArgumentList.Arguments: [var argument] } } => argument,
            MemberBindingExpressionSyntax { Name: GenericNameSyntax { TypeArgumentList.Arguments: [var argument] } } => argument,
            GenericNameSyntax { TypeArgumentList.Arguments: [var argument] } => argument,
            _ => null,
        };
        return typeArgument == null ? null : ConfigurationSurface.OptionsOfTypeSyntax(typeArgument);
    }

    /// <summary>The options class <paramref name="type"/> is: by the interfaces its symbol implements, else by its base list.</summary>
    public static ConfigurationNode? ClassNode(TypeDeclarationSyntax type, SemanticModel? model)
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
}
