using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DotNetOpenApiExtract.Core.SourceAnalysis.Configuration;

/// <summary>
/// A configuration call (the list of US-8) or a registration of an options class written in a branch of
/// <c>#if</c> / <c>#elif</c> / <c>#else</c> that the compiled sources do not take: the tree it is in, the
/// position of its name in that tree, its name, its area, the package it configures and, for a
/// registration of an options class, the simple name of the class.
/// </summary>
internal sealed record InactiveCall(SyntaxTree Tree, int Position, string Name, ConfigurationArea Area, string? Package, string? RegisteredClass);

/// <summary>What <see cref="InactiveBranchScanner"/> found in the compiled sources of an extraction.</summary>
internal sealed class InactiveBranchScan
{
    /// <summary>Nothing scanned: no build record, or the configuration is not read.</summary>
    public static InactiveBranchScan None { get; } = new(symbolsKnown: false, [], callInsideDirective: false, new HashSet<string>(StringComparer.Ordinal));

    internal InactiveBranchScan(bool symbolsKnown, IReadOnlyList<InactiveCall> calls, bool callInsideDirective, IReadOnlySet<string> activeRegisteredClasses)
    {
        SymbolsKnown = symbolsKnown;
        Calls = calls;
        CallInsideDirective = callInsideDirective;
        ActiveRegisteredClasses = activeRegisteredClasses;
    }

    /// <summary>
    /// Whether the build record names the preprocessor symbols of the build (a set, possibly empty): the
    /// inactive branches are those of the build, and <see cref="Calls"/> give
    /// <c>source.inactive-preprocessor-branch</c>.
    /// </summary>
    public bool SymbolsKnown { get; }

    /// <summary>The configuration calls in inactive branches, by file and position.</summary>
    public IReadOnlyList<InactiveCall> Calls { get; }

    /// <summary>
    /// With unknown symbols: whether a configuration call stands inside a conditional compilation directive,
    /// in a branch read or not — the condition of the one <c>source.preprocessor-symbols-unknown</c>.
    /// </summary>
    public bool CallInsideDirective { get; }

    /// <summary>The simple names of the options classes a registration in the compiled (active) code registers.</summary>
    public IReadOnlySet<string> ActiveRegisteredClasses { get; }

    /// <summary>
    /// Whether the only registrations of the options class <paramref name="name"/> stand in inactive branches
    /// of the build: then the class is not configuration the walk failed to reach — US-7 gives the warning.
    /// </summary>
    public bool IsRegisteredOnlyInInactiveBranches(string name) =>
        SymbolsKnown
        && Calls.Any(c => string.Equals(c.RegisteredClass, name, StringComparison.Ordinal))
        && !ActiveRegisteredClasses.Contains(name);
}

/// <summary>
/// Finds the configuration the build of the assembly left out by its preprocessor symbols (US-7): the text
/// of every inactive branch of the compiled trees is parsed as C#, so a name in a comment or a string is not
/// a call, and its invocations are recognized as configuration calls by their syntax.
/// </summary>
/// <remarks>
/// The trees are parsed with the symbols the build recorded in its PDB; a record without <c>define</c> is the
/// known empty set. Without a record the trees are parsed without symbols, as before: the branches are not the
/// build's, no call is said to be inactive, and only whether a configuration call stands inside a directive is
/// told. When the PDB matches several sets of files the configuration is not read and nothing is scanned.
/// </remarks>
internal static class InactiveBranchScanner
{
    /// <summary>The registrations of options classes (US-7): <c>ConfigureOptions&lt;T&gt;</c>, <c>Add…&lt;IConfigureOptions&lt;…&gt;, T&gt;</c>.</summary>
    private static readonly string[] ServiceRegistrations = ["AddTransient", "AddSingleton", "AddScoped"];

    private const string ConfigureOptions = "ConfigureOptions";

    /// <summary>Scans the compiled sources of <paramref name="context"/>.</summary>
    public static InactiveBranchScan Scan(SourceAnalysisContext context)
    {
        if (!context.IsConfigurationReadable || context.BuildRecord is not { } record || context.CompilationResult is not { } result)
            return InactiveBranchScan.None;

        var compilation = result.Compilation;
        var calls = new List<InactiveCall>();
        var activeClasses = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tree in result.SyntaxTrees)
        {
            var root = tree.GetRoot();
            foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (RegisteredClass(invocation, compilation) is { Class: { } registered })
                    activeClasses.Add(registered);
            }

            foreach (var trivia in root.DescendantTrivia())
            {
                if (trivia.IsKind(SyntaxKind.DisabledTextTrivia))
                    calls.AddRange(CallsIn(trivia, tree, compilation));
            }
        }

        var symbolsKnown = record.PreprocessorSymbols != null;
        var insideDirective = !symbolsKnown && (calls.Count > 0 || result.SyntaxTrees.Any(tree => ActiveCallInsideDirective(tree, compilation)));
        return new InactiveBranchScan(symbolsKnown, calls, insideDirective, activeClasses);
    }

    /// <summary>The configuration calls of the inactive text <paramref name="trivia"/>, parsed as C#.</summary>
    private static IEnumerable<InactiveCall> CallsIn(SyntaxTrivia trivia, SyntaxTree tree, CSharpCompilation compilation)
    {
        // The text holds no directive (each one is its own trivia), so the symbols do not matter to it.
        var options = (tree.Options as CSharpParseOptions ?? CSharpParseOptions.Default).WithKind(SourceCodeKind.Regular);
        var fragment = CSharpSyntaxTree.ParseText(trivia.ToFullString(), options);
        foreach (var invocation in fragment.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var position = trivia.FullSpan.Start + NameOf(invocation).SpanStart;
            if (ConfigurationNodes.CallNode(invocation, model: null) is { } node)
            {
                if (AreaOfCall(node.Name, invocation) is { } area)
                    yield return new InactiveCall(tree, position, node.Name, area, node.Package, RegisteredClass: null);
            }
            else if (RegisteredClass(invocation, compilation) is { } registration)
            {
                yield return new InactiveCall(tree, position, ConfigurationSurface.MethodName(invocation.Expression)!,
                    ConfigurationSurface.AreasOf(registration.Options)[0], ConfigurationNodes.PackageOfOptions(registration.Options), registration.Class);
            }
        }
    }

    /// <summary>The name of the called method: where a warning of a call stands.</summary>
    private static SyntaxNode NameOf(InvocationExpressionSyntax invocation) => invocation.Expression switch
    {
        MemberAccessExpressionSyntax member => member.Name,
        MemberBindingExpressionSyntax binding => binding.Name,
        _ => invocation.Expression,
    };

    /// <summary>
    /// The area of a listed call: by its name, else by the options it configures (<c>AddSwaggerGen</c>,
    /// <c>Configure&lt;T&gt;</c>), the first area those options set.
    /// </summary>
    private static ConfigurationArea? AreaOfCall(string name, InvocationExpressionSyntax invocation)
    {
        if (ConfigurationSurface.AreaOfName(name) is { } area)
            return area;
        var options = name == "AddSwaggerGen" ? OptionsKind.SwaggerGen : ConfigurationNodes.TypedOptions(invocation);
        return options is { } kind ? ConfigurationSurface.AreasOf(kind)[0] : null;
    }

    /// <summary>
    /// The options and the class a registration of an options class names by its syntax:
    /// <c>ConfigureOptions&lt;T&gt;</c> (the options of <c>T</c>, found by the interfaces of its declaration in the
    /// compilation) or <c>AddTransient</c> / <c>AddSingleton</c> / <c>AddScoped</c> of an options interface of
    /// the document (the class is the second type argument, when there is one).
    /// </summary>
    private static (OptionsKind Options, string? Class)? RegisteredClass(InvocationExpressionSyntax invocation, CSharpCompilation compilation)
    {
        var generic = invocation.Expression switch
        {
            MemberAccessExpressionSyntax { Name: GenericNameSyntax g } => g,
            MemberBindingExpressionSyntax { Name: GenericNameSyntax g } => g,
            GenericNameSyntax g => g,
            _ => null,
        };
        if (generic == null)
            return null;

        var name = generic.Identifier.Text;
        var arguments = generic.TypeArgumentList.Arguments;
        if (name == ConfigureOptions && arguments is [var type])
        {
            var className = SimpleName(type);
            return className != null && OptionsOfClass(className, compilation) is { } options ? (options, className) : null;
        }

        if (ServiceRegistrations.Contains(name, StringComparer.Ordinal)
            && arguments.Count is 1 or 2
            && ConfigurationSurface.OptionsInterfaceOf(arguments[0]) is { } shape)
            return (shape.Options, arguments.Count == 2 ? SimpleName(arguments[1]) : null);

        return null;
    }

    private static string? SimpleName(TypeSyntax type) => type switch
    {
        SimpleNameSyntax simple => simple.Identifier.Text,
        QualifiedNameSyntax qualified => qualified.Right.Identifier.Text,
        AliasQualifiedNameSyntax aliased => aliased.Name.Identifier.Text,
        _ => null,
    };

    /// <summary>The options a class of the compilation named <paramref name="className"/> configures, by its interfaces.</summary>
    private static OptionsKind? OptionsOfClass(string className, CSharpCompilation compilation) =>
        compilation.GetSymbolsWithName(className, SymbolFilter.Type)
            .OfType<INamedTypeSymbol>()
            .SelectMany(type => type.AllInterfaces)
            .Select(ConfigurationSurface.OptionsInterfaceOfSymbol)
            .FirstOrDefault(shape => shape != null)?.Options;

    /// <summary>Whether a configuration call of the read text of <paramref name="tree"/> stands inside an <c>#if</c> … <c>#endif</c>.</summary>
    private static bool ActiveCallInsideDirective(SyntaxTree tree, CSharpCompilation compilation)
    {
        var regions = ConditionalRegions(tree.GetRoot());
        if (regions.Count == 0)
            return false;
        return ConfigurationNodes.Of(tree, compilation)
            .Any(node => node.Node is InvocationExpressionSyntax && regions.Any(region => region.Contains(node.Node.SpanStart)));
    }

    /// <summary>The spans from each <c>#if</c> to its <c>#endif</c> (to the end of the text when it has none).</summary>
    private static List<Microsoft.CodeAnalysis.Text.TextSpan> ConditionalRegions(SyntaxNode root)
    {
        var regions = new List<Microsoft.CodeAnalysis.Text.TextSpan>();
        var open = new Stack<int>();
        foreach (var trivia in root.DescendantTrivia())
        {
            if (trivia.IsKind(SyntaxKind.IfDirectiveTrivia))
                open.Push(trivia.FullSpan.Start);
            else if (trivia.IsKind(SyntaxKind.EndIfDirectiveTrivia) && open.Count > 0)
                regions.Add(Microsoft.CodeAnalysis.Text.TextSpan.FromBounds(open.Pop(), trivia.FullSpan.End));
        }
        while (open.Count > 0)
            regions.Add(Microsoft.CodeAnalysis.Text.TextSpan.FromBounds(open.Pop(), root.FullSpan.End));
        return regions;
    }
}
