using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace DotNetOpenApiExtract.Core.SourceAnalysis.Configuration;

/// <summary>
/// A configuration call (the list of US-8) or a registration of an options class written in a branch of
/// <c>#if</c> / <c>#elif</c> / <c>#else</c> that the compiled sources do not take: the tree it is in, the
/// position of its name in that tree, its name, its area (<see langword="null"/> for a registration of a class
/// whose options are not known), the package it configures and, for a registration of an options class the
/// compilation binds, that class.
/// </summary>
internal sealed record InactiveCall(SyntaxTree Tree, int Position, string Name, ConfigurationArea? Area, string? Package, INamedTypeSymbol? RegisteredClass);

/// <summary>What <see cref="InactiveBranchScanner"/> found in the compiled sources of an extraction.</summary>
internal sealed class InactiveBranchScan
{
    /// <summary>Nothing scanned: no build record, or the configuration is not read.</summary>
    public static InactiveBranchScan None { get; } =
        new(symbolsKnown: false, [], callInsideDirective: false, new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default));

    private readonly IReadOnlySet<INamedTypeSymbol> _classesOnlyInInactiveBranches;

    internal InactiveBranchScan(bool symbolsKnown, IReadOnlyList<InactiveCall> calls, bool callInsideDirective, IReadOnlySet<INamedTypeSymbol> classesOnlyInInactiveBranches)
    {
        SymbolsKnown = symbolsKnown;
        Calls = calls;
        CallInsideDirective = callInsideDirective;
        _classesOnlyInInactiveBranches = classesOnlyInInactiveBranches;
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

    /// <summary>
    /// Whether the options class <paramref name="type"/> is registered in inactive branches of the build and
    /// referenced nowhere in the compiled code outside its declaration: then the class is not configuration the
    /// walk failed to reach — US-7 gives the warning. The class is told by its symbol, not by its name; a
    /// same-named name the compilation binds to nothing counts as a reference: in doubt the class keeps its
    /// warning of US-8.
    /// </summary>
    public bool IsRegisteredOnlyInInactiveBranches(INamedTypeSymbol type) =>
        SymbolsKnown && _classesOnlyInInactiveBranches.Contains(type.OriginalDefinition);
}

/// <summary>
/// Finds the configuration the build of the assembly left out by its preprocessor symbols (US-7): the text
/// of every inactive branch of the compiled trees is parsed as C#, so a name in a comment or a string is not
/// a call, and its invocations are recognized as configuration calls by their syntax.
/// </summary>
/// <remarks>
/// <para>
/// The trees are parsed with the symbols the build recorded in its PDB; a record without <c>define</c> is the
/// known empty set. Without a record the trees are parsed without symbols, as before: the branches are not the
/// build's, no call is said to be inactive, and only whether a configuration call stands inside a directive is
/// told. When the PDB matches several sets of files the configuration is not read and nothing is scanned.
/// </para>
/// <para>
/// Both sides recognize the same calls: the listed calls of US-8 and the registrations of options classes
/// (<c>ConfigureOptions&lt;T&gt;</c>, <c>AddTransient</c> / <c>AddSingleton</c> / <c>AddScoped</c> of an options
/// interface). A call stands where its name stands, not where its receiver starts. The class of
/// <c>ConfigureOptions&lt;T&gt;</c> is bound in the compilation at the place of the branch, else looked for among
/// the declarations of the inactive text; found nowhere, the call is still a registration of an options class,
/// of options not known.
/// </para>
/// </remarks>
internal static class InactiveBranchScanner
{
    /// <summary>The registrations of options classes (US-7): <c>ConfigureOptions&lt;T&gt;</c>, <c>Add…&lt;IConfigureOptions&lt;…&gt;, T&gt;</c>.</summary>
    private static readonly string[] ServiceRegistrations = ["AddTransient", "AddSingleton", "AddScoped"];

    private const string ConfigureOptions = "ConfigureOptions";

    /// <summary>A branch of inactive text: the tree, the trivia and the text parsed as C#.</summary>
    private sealed record Fragment(SyntaxTree Tree, SyntaxTrivia Trivia, SyntaxNode Root);

    /// <summary>
    /// The options of the classes declared in inactive text, by simple name: the options of the first options
    /// interface each declaration names, <see langword="null"/> for a declaration that names none.
    /// </summary>
    private sealed class InactiveDeclarations(IReadOnlyDictionary<string, List<OptionsKind?>> byName)
    {
        /// <summary>
        /// Whether a class <paramref name="name"/> is declared in inactive text, and the options it configures
        /// (the first known among its declarations).
        /// </summary>
        public (bool Declared, OptionsKind? Options) Of(string name) =>
            byName.TryGetValue(name, out var options) ? (true, options.FirstOrDefault(o => o != null)) : (false, null);
    }

    /// <summary>Scans the compiled sources of <paramref name="context"/>.</summary>
    public static InactiveBranchScan Scan(SourceAnalysisContext context)
    {
        if (!context.IsConfigurationReadable || context.BuildRecord is not { } record || context.CompilationResult is not { } result)
            return InactiveBranchScan.None;

        var compilation = result.Compilation;
        var fragments = result.SyntaxTrees.SelectMany(Fragments).ToList();
        var declarations = DeclarationsOf(fragments);
        var calls = fragments.SelectMany(fragment => CallsIn(fragment, compilation, declarations)).ToList();

        var symbolsKnown = record.PreprocessorSymbols != null;
        if (!symbolsKnown)
        {
            var insideDirective = calls.Count > 0 || result.SyntaxTrees.Any(tree => ActiveCallInsideDirective(tree, compilation, declarations));
            return new InactiveBranchScan(symbolsKnown: false, calls, insideDirective, new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default));
        }

        return new InactiveBranchScan(symbolsKnown: true, calls, callInsideDirective: false, ClassesOnlyInInactiveBranches(calls, result.SyntaxTrees, compilation));
    }

    /// <summary>The inactive text of <paramref name="tree"/>, each trivia parsed as C#.</summary>
    private static IEnumerable<Fragment> Fragments(SyntaxTree tree)
    {
        // The text holds no directive (each one is its own trivia), so the symbols do not matter to it.
        var options = (tree.Options as CSharpParseOptions ?? CSharpParseOptions.Default).WithKind(SourceCodeKind.Regular);
        foreach (var trivia in tree.GetRoot().DescendantTrivia())
        {
            if (trivia.IsKind(SyntaxKind.DisabledTextTrivia))
                yield return new Fragment(tree, trivia, CSharpSyntaxTree.ParseText(trivia.ToFullString(), options).GetRoot());
        }
    }

    /// <summary>The classes declared in the inactive text and the options interfaces they name.</summary>
    private static InactiveDeclarations DeclarationsOf(IEnumerable<Fragment> fragments)
    {
        var byName = new Dictionary<string, List<OptionsKind?>>(StringComparer.Ordinal);
        foreach (var type in fragments.SelectMany(f => f.Root.DescendantNodes().OfType<TypeDeclarationSyntax>()))
        {
            var options = type.BaseList?.Types
                .Select(t => ConfigurationSurface.OptionsInterfaceOf(t.Type))
                .FirstOrDefault(shape => shape != null)?.Options;
            if (!byName.TryGetValue(type.Identifier.Text, out var list))
                byName[type.Identifier.Text] = list = [];
            list.Add(options);
        }
        return new InactiveDeclarations(byName);
    }

    /// <summary>The configuration calls of the inactive text of <paramref name="fragment"/>.</summary>
    private static IEnumerable<InactiveCall> CallsIn(Fragment fragment, CSharpCompilation compilation, InactiveDeclarations declarations)
    {
        // A type of the inactive text is bound where the branch stands, with the usings and the namespace there.
        var model = compilation.GetSemanticModel(fragment.Tree);
        var at = fragment.Trivia.SpanStart;
        INamedTypeSymbol? Bind(TypeSyntax type) =>
            model.GetSpeculativeTypeInfo(at, type, SpeculativeBindingOption.BindAsTypeOrNamespace).Type is INamedTypeSymbol named
            && named is not IErrorTypeSymbol
                ? named
                : null;

        foreach (var invocation in fragment.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var position = fragment.Trivia.FullSpan.Start + NameOf(invocation).SpanStart;
            if (ConfigurationNodes.CallNode(invocation, model: null) is { } node)
            {
                if (AreaOfCall(node.Name, invocation) is { } area)
                    yield return new InactiveCall(fragment.Tree, position, node.Name, area, node.Package, RegisteredClass: null);
            }
            else if (Registration(invocation, Bind, declarations) is { } registration)
            {
                yield return new InactiveCall(fragment.Tree, position, ConfigurationSurface.MethodName(invocation.Expression)!,
                    registration.Options is { } options ? ConfigurationSurface.AreasOf(options)[0] : null,
                    ConfigurationNodes.PackageOfOptions(registration.Options), registration.Class);
            }
        }
    }

    /// <summary>The type <paramref name="type"/> of a compiled tree binds to, if any.</summary>
    private static INamedTypeSymbol? Bound(SemanticModel model, TypeSyntax type) =>
        model.GetSymbolInfo(type).Symbol is INamedTypeSymbol named && named is not IErrorTypeSymbol ? named : null;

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
    /// The registration of an options class <paramref name="invocation"/> is, by its syntax, with the options
    /// it configures (<see langword="null"/>: not known) and its class (<see langword="null"/>: not bound in the
    /// compilation):
    /// <list type="bullet">
    /// <item><c>ConfigureOptions&lt;T&gt;</c> — <c>T</c> bound by <paramref name="bind"/> configures the options of
    /// the interfaces it implements (none of the document: not a registration of an options class); not bound,
    /// those of its declaration in the inactive text; declared nowhere, options not known;</item>
    /// <item><c>AddTransient</c> / <c>AddSingleton</c> / <c>AddScoped</c> of an options interface of the document —
    /// its options, and the class of the second type argument, when there is one.</item>
    /// </list>
    /// </summary>
    private static (OptionsKind? Options, INamedTypeSymbol? Class)? Registration(
        InvocationExpressionSyntax invocation, Func<TypeSyntax, INamedTypeSymbol?> bind, InactiveDeclarations declarations)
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
            if (bind(type) is { } bound)
            {
                var options = bound.AllInterfaces
                    .Select(ConfigurationSurface.OptionsInterfaceOfSymbol)
                    .FirstOrDefault(shape => shape != null)?.Options;
                return options is { } known ? (known, bound) : null;
            }

            var (declared, declaredOptions) = SimpleName(type) is { } className ? declarations.Of(className) : (false, null);
            return declared && declaredOptions == null ? null : (declaredOptions, null);
        }

        if (ServiceRegistrations.Contains(name, StringComparer.Ordinal)
            && arguments.Count is 1 or 2
            && ConfigurationSurface.OptionsInterfaceOf(arguments[0]) is { } shape)
            return (shape.Options, arguments.Count == 2 ? bind(arguments[1]) : null);

        return null;
    }

    private static string? SimpleName(TypeSyntax type) => type switch
    {
        SimpleNameSyntax simple => simple.Identifier.Text,
        QualifiedNameSyntax qualified => qualified.Right.Identifier.Text,
        AliasQualifiedNameSyntax aliased => aliased.Name.Identifier.Text,
        _ => null,
    };

    /// <summary>
    /// Whether a configuration call of the read text of <paramref name="tree"/> — a listed call or a
    /// registration of an options class — has its name inside an <c>#if</c> … <c>#endif</c>.
    /// </summary>
    private static bool ActiveCallInsideDirective(SyntaxTree tree, CSharpCompilation compilation, InactiveDeclarations declarations)
    {
        var root = tree.GetRoot();
        var regions = ConditionalRegions(root);
        if (regions.Count == 0)
            return false;

        var model = compilation.GetSemanticModel(tree);
        return root.DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Any(invocation => Inside(regions, NameOf(invocation).SpanStart)
                               && (ConfigurationNodes.CallNode(invocation, model) != null
                                   || Registration(invocation, type => Bound(model, type), declarations) != null));
    }

    /// <summary>
    /// The spans from each outermost <c>#if</c> to its <c>#endif</c> (to the end of the text when it has none):
    /// disjoint, in the order of the text. A nested <c>#if</c> lies inside its outer span.
    /// </summary>
    private static List<TextSpan> ConditionalRegions(SyntaxNode root)
    {
        var regions = new List<TextSpan>();
        var open = new Stack<int>();
        foreach (var trivia in root.DescendantTrivia())
        {
            if (trivia.IsKind(SyntaxKind.IfDirectiveTrivia))
                open.Push(trivia.FullSpan.Start);
            else if (trivia.IsKind(SyntaxKind.EndIfDirectiveTrivia) && open.Count > 0)
            {
                var start = open.Pop();
                if (open.Count == 0)
                    regions.Add(TextSpan.FromBounds(start, trivia.FullSpan.End));
            }
        }

        // Not closed: from the outermost #if not closed to the end of the text, after every closed span.
        if (open.Count > 0)
            regions.Add(TextSpan.FromBounds(open.Last(), root.FullSpan.End));
        return regions;
    }

    /// <summary>Whether <paramref name="position"/> lies in one of <paramref name="regions"/> (disjoint, in order): a binary search.</summary>
    private static bool Inside(List<TextSpan> regions, int position)
    {
        int low = 0, high = regions.Count - 1;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            if (regions[middle].End <= position)
                low = middle + 1;
            else if (regions[middle].Start > position)
                high = middle - 1;
            else
                return true;
        }
        return false;
    }

    /// <summary>
    /// The options classes of the compilation registered in inactive branches and referenced nowhere in the
    /// compiled trees outside their declarations: one pass over the names of those classes.
    /// </summary>
    private static IReadOnlySet<INamedTypeSymbol> ClassesOnlyInInactiveBranches(
        IReadOnlyList<InactiveCall> calls, IEnumerable<SyntaxTree> trees, CSharpCompilation compilation)
    {
        var registered = calls
            .Select(c => c.RegisteredClass?.OriginalDefinition)
            .OfType<INamedTypeSymbol>()
            .Where(type => type.Locations.Any(l => l.IsInSource))
            .ToHashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        if (registered.Count == 0)
            return registered;

        var byName = registered.ToLookup(type => type.Name, StringComparer.Ordinal);
        var referenced = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var tree in trees)
        {
            SemanticModel? model = null;
            foreach (var name in tree.GetRoot().DescendantNodes().OfType<SimpleNameSyntax>())
            {
                var candidates = byName[name.Identifier.Text].Where(type => !referenced.Contains(type) && !IsInDeclarationOf(name, type)).ToList();
                if (candidates.Count == 0)
                    continue;

                model ??= compilation.GetSemanticModel(tree);
                var info = model.GetSymbolInfo(name);
                List<ISymbol> symbols = info.Symbol is { } symbol ? [symbol] : [.. info.CandidateSymbols];
                var types = symbols.Select(TypeOf).OfType<INamedTypeSymbol>().ToList();
                foreach (var type in candidates)
                {
                    // Bound to nothing at all: it may be this class — in doubt, a reference.
                    if (symbols.Count == 0 || types.Contains(type, SymbolEqualityComparer.Default))
                        referenced.Add(type);
                }
            }
        }

        registered.ExceptWith(referenced);
        return registered;
    }

    /// <summary>The type a bound name refers to: the type itself, the type of a constructor, the target of an alias.</summary>
    private static INamedTypeSymbol? TypeOf(ISymbol symbol) => symbol switch
    {
        INamedTypeSymbol type => type.OriginalDefinition,
        IMethodSymbol { MethodKind: MethodKind.Constructor } constructor => constructor.ContainingType.OriginalDefinition,
        IAliasSymbol { Target: INamedTypeSymbol target } => target.OriginalDefinition,
        _ => null,
    };

    private static bool IsInDeclarationOf(SyntaxNode node, INamedTypeSymbol type) =>
        type.DeclaringSyntaxReferences.Any(reference => reference.SyntaxTree == node.SyntaxTree && reference.Span.Contains(node.Span));
}
