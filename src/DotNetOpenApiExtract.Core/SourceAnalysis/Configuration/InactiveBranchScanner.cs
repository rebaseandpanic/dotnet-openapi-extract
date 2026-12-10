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
        new(symbolsKnown: false, [], mayDependOnSymbols: false, new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default));

    private readonly IReadOnlySet<INamedTypeSymbol> _classesOnlyInInactiveBranches;

    internal InactiveBranchScan(bool symbolsKnown, IReadOnlyList<InactiveCall> calls, bool mayDependOnSymbols, IReadOnlySet<INamedTypeSymbol> classesOnlyInInactiveBranches)
    {
        SymbolsKnown = symbolsKnown;
        Calls = calls;
        MayDependOnSymbols = mayDependOnSymbols;
        _classesOnlyInInactiveBranches = classesOnlyInInactiveBranches;
    }

    /// <summary>
    /// Whether the build record names the preprocessor symbols of the build (a set, possibly empty): the
    /// inactive branches are those of the build, and <see cref="Calls"/> give
    /// <c>source.inactive-preprocessor-branch</c>.
    /// </summary>
    public bool SymbolsKnown { get; }

    /// <summary>The configuration calls in inactive branches, by file and position; empty when the symbols are not known.</summary>
    public IReadOnlyList<InactiveCall> Calls { get; }

    /// <summary>
    /// With unknown symbols: whether the configuration may depend on them — the condition of the one
    /// <c>source.preprocessor-symbols-unknown</c>. A directive crosses a configuration node of the text read, or
    /// the inactive text names configuration.
    /// </summary>
    public bool MayDependOnSymbols { get; }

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
/// known empty set. When the PDB matches several sets of files the configuration is not read and nothing is
/// scanned.
/// </para>
/// <para>
/// With the symbols known, the inactive text gives the listed calls of US-8 and the registrations of options
/// classes (<c>ConfigureOptions&lt;T&gt;</c>, <c>AddTransient</c> / <c>AddSingleton</c> / <c>AddScoped</c> of an
/// options interface). A call stands where its name stands, not where its receiver starts. The class of
/// <c>ConfigureOptions&lt;T&gt;</c> is bound in the compilation at the place of the branch, else looked for among
/// the declarations of the inactive text; found nowhere, the call is still a registration of an options class,
/// of options not known.
/// </para>
/// <para>
/// Without a record the trees are parsed without symbols, as before, and no call is said to be inactive. The
/// configuration may depend on the symbols — one warning — when a region of <c>#if</c> … <c>#endif</c> crosses a
/// configuration node of the text read whole (a listed call or a registration of an options class with its
/// arguments and delegate, the declaration of an options class), or the inactive text holds a call of the name of
/// a listed call or of a registration, or the declaration of a type with a base list — by the syntax alone. The
/// rule is conservative: a needless warning is allowed, a missed one is not.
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
        if (record.PreprocessorSymbols == null)
        {
            var mayDepend = fragments.Any(NamesConfiguration) || result.SyntaxTrees.Any(tree => DirectiveCrossesConfiguration(tree, compilation));
            return new InactiveBranchScan(symbolsKnown: false, [], mayDepend, new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default));
        }

        var declarations = DeclarationsOf(fragments);
        var calls = fragments.SelectMany(fragment => CallsIn(fragment, compilation, declarations)).ToList();
        return new InactiveBranchScan(symbolsKnown: true, calls, mayDependOnSymbols: false, ClassesOnlyInInactiveBranches(calls, result.SyntaxTrees, compilation));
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

    // =========================================================================
    // Symbols not known
    // =========================================================================

    /// <summary>
    /// Whether the inactive text of <paramref name="fragment"/> names configuration, by its syntax alone: a call
    /// of the name of a listed call of US-8 or of a registration of an options class, or the declaration of a type
    /// with a base list.
    /// </summary>
    private static bool NamesConfiguration(Fragment fragment) =>
        fragment.Root.DescendantNodes().Any(node => node switch
        {
            InvocationExpressionSyntax invocation => ConfigurationSurface.MethodName(invocation.Expression) is { } name
                                                     && (ConfigurationSurface.ListedCalls.Contains(name, StringComparer.Ordinal)
                                                         || name == ConfigureOptions
                                                         || ServiceRegistrations.Contains(name, StringComparer.Ordinal)),
            TypeDeclarationSyntax { BaseList: not null } => true,
            _ => false,
        });

    /// <summary>
    /// Whether a region of <c>#if</c> … <c>#endif</c> of <paramref name="tree"/> crosses a configuration node of
    /// the text read, whole: a listed call or a registration of an options class with its arguments and delegate,
    /// or the declaration of an options class. Only the nodes that touch a region are visited.
    /// </summary>
    private static bool DirectiveCrossesConfiguration(SyntaxTree tree, CSharpCompilation compilation)
    {
        var root = tree.GetRoot();
        var regions = ConditionalRegions(root);
        if (regions.Count == 0)
            return false;

        var model = compilation.GetSemanticModel(tree);
        return root.DescendantNodes(node => Crosses(regions, node.FullSpan))
            .Where(node => Crosses(regions, node.Span))
            .Any(node => node switch
            {
                InvocationExpressionSyntax invocation => ConfigurationNodes.CallNode(invocation, model) != null || IsRegistration(invocation, model),
                TypeDeclarationSyntax { BaseList: not null } type => ConfigurationNodes.ClassNode(type, model) != null,
                _ => false,
            });
    }

    /// <summary>
    /// Whether <paramref name="invocation"/> of the text read is a registration of an options class:
    /// <c>ConfigureOptions&lt;T&gt;</c> of a class of options of the document (or not bound), <c>AddTransient</c> /
    /// <c>AddSingleton</c> / <c>AddScoped</c> of an options interface. A method of the project is none, whatever its name.
    /// </summary>
    private static bool IsRegistration(InvocationExpressionSyntax invocation, SemanticModel model)
    {
        if (GenericNameOf(invocation) is not { } generic)
            return false;
        var name = generic.Identifier.ValueText;
        var arguments = generic.TypeArgumentList.Arguments;
        var configuresOptions = name == ConfigureOptions && arguments is [var type]
            ? Bound(model, type) is not { } bound || OptionsOfClass(bound) != null
            : ServiceRegistrations.Contains(name, StringComparer.Ordinal) && arguments.Count is 1 or 2
              && (Bound(model, arguments[0]) is { } service
                  ? ConfigurationSurface.OptionsInterfaceOfSymbol(service) != null
                  : ConfigurationSurface.OptionsInterfaceOf(arguments[0]) != null);
        return configuresOptions
               && !(model.GetSymbolInfo(invocation).Symbol is IMethodSymbol method && ConfigurationSurface.IsDeclaredInSource(method));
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

    /// <summary>Whether <paramref name="span"/> crosses one of <paramref name="regions"/> (disjoint, in order): a binary search.</summary>
    private static bool Crosses(List<TextSpan> regions, TextSpan span)
    {
        // The first region that ends after the span starts; it crosses the span when it starts before the span ends.
        int low = 0, high = regions.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (regions[middle].End <= span.Start)
                low = middle + 1;
            else
                high = middle;
        }
        return low < regions.Count && regions[low].Start < span.End;
    }

    // =========================================================================
    // Symbols known
    // =========================================================================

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
            else if (TypedOptions(invocation, Bind) is { } options)
            {
                yield return new InactiveCall(fragment.Tree, position, ConfigurationSurface.MethodName(invocation.Expression)!,
                    ConfigurationSurface.AreasOf(options)[0], ConfigurationNodes.PackageOfOptions(options), RegisteredClass: null);
            }
            else if (Registration(invocation, Bind, declarations) is { } registration)
            {
                yield return new InactiveCall(fragment.Tree, position, ConfigurationSurface.MethodName(invocation.Expression)!,
                    registration.Options is { } known ? ConfigurationSurface.AreasOf(known)[0] : null,
                    ConfigurationNodes.PackageOfOptions(registration.Options), registration.Class);
            }
        }
    }

    /// <summary>The type <paramref name="type"/> of a compiled tree binds to, if any.</summary>
    private static INamedTypeSymbol? Bound(SemanticModel model, TypeSyntax type) =>
        model.GetSymbolInfo(type).Symbol switch
        {
            INamedTypeSymbol named and not IErrorTypeSymbol => named,
            IAliasSymbol { Target: INamedTypeSymbol target and not IErrorTypeSymbol } => target,
            _ => null,
        };

    /// <summary>The name of the called method: where a warning of a call stands.</summary>
    private static SyntaxNode NameOf(InvocationExpressionSyntax invocation) => invocation.Expression switch
    {
        MemberAccessExpressionSyntax member => member.Name,
        MemberBindingExpressionSyntax binding => binding.Name,
        _ => invocation.Expression,
    };

    private static GenericNameSyntax? GenericNameOf(InvocationExpressionSyntax invocation) => invocation.Expression switch
    {
        MemberAccessExpressionSyntax { Name: GenericNameSyntax g } => g,
        MemberBindingExpressionSyntax { Name: GenericNameSyntax g } => g,
        GenericNameSyntax g => g,
        _ => null,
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
    /// The options of the document a typed call of the list (<c>Configure</c>, <c>PostConfigure</c>, <c>…All</c>)
    /// configures when its written type does not name them: its type argument, or the type of the
    /// <c>AddOptions&lt;T&gt;()</c> its receiver starts with, bound at the place of the branch (an alias, a type
    /// imported by a using).
    /// </summary>
    private static OptionsKind? TypedOptions(InvocationExpressionSyntax invocation, Func<TypeSyntax, INamedTypeSymbol?> bind)
    {
        if (ConfigurationSurface.MethodName(invocation.Expression) is not { } name
            || !ConfigurationNodes.TypedRegistrations.Contains(name, StringComparer.Ordinal))
            return null;

        TypeSyntax?[] types = [GenericNameOf(invocation)?.TypeArgumentList.Arguments is [var argument] ? argument : null, OptionsBuilderType(invocation)];
        return types.OfType<TypeSyntax>()
            .Select(type => ConfigurationSurface.OptionsOfTypeSyntax(type) ?? (bind(type) is { } bound ? ConfigurationSurface.OptionsOfType(bound) : null))
            .FirstOrDefault(options => options != null);
    }

    /// <summary>The type argument of the <c>AddOptions&lt;T&gt;()</c> the chain of receivers of <paramref name="invocation"/> holds, if any.</summary>
    private static TypeSyntax? OptionsBuilderType(InvocationExpressionSyntax invocation)
    {
        var receiver = (invocation.Expression as MemberAccessExpressionSyntax)?.Expression;
        while (receiver is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member })
        {
            if (member.Name is GenericNameSyntax { Identifier.ValueText: "AddOptions", TypeArgumentList.Arguments: [var type] })
                return type;
            receiver = member.Expression;
        }
        return null;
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
        if (GenericNameOf(invocation) is not { } generic)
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

    /// <summary>The options of the document a bound class or interface configures, by the options interfaces it implements.</summary>
    private static OptionsKind? OptionsOfClass(INamedTypeSymbol type) =>
        (type.TypeKind == TypeKind.Interface ? type.AllInterfaces.Prepend(type) : type.AllInterfaces.AsEnumerable())
            .Select(ConfigurationSurface.OptionsInterfaceOfSymbol)
            .FirstOrDefault(shape => shape != null)?.Options;

    private static string? SimpleName(TypeSyntax type) => type switch
    {
        SimpleNameSyntax simple => simple.Identifier.Text,
        QualifiedNameSyntax qualified => qualified.Right.Identifier.Text,
        AliasQualifiedNameSyntax aliased => aliased.Name.Identifier.Text,
        _ => null,
    };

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
