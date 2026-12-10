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
/// compilation binds, the class of the compilation whose configuration it runs.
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
/// options interface). A call stands where its name stands, not where its receiver starts. A type the inactive
/// text writes is bound in the compilation at the place of the branch, with the usings and the namespace there,
/// and looked for among the classes the inactive text declares, by its qualified name: when the two disagree, or
/// several classes answer, the registration has the options all of them agree on (else options not known) and no
/// class of the compilation — the owner is not proved. Found nowhere, the call is still a registration of an
/// options class, of options not known.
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
    /// What a class configures: its options (<see langword="null"/>: an options class of options not known) and the
    /// class of the compilation whose configuration it runs (<see langword="null"/>: none proved).
    /// </summary>
    private sealed record OptionsClass(OptionsKind? Options, INamedTypeSymbol? Class);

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

        var declarations = new InactiveDeclarations(fragments, compilation);
        var calls = fragments.SelectMany(fragment => CallsIn(fragment, declarations)).ToList();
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

    /// <summary>The configuration calls of the inactive text of <paramref name="fragment"/>.</summary>
    private static IEnumerable<InactiveCall> CallsIn(Fragment fragment, InactiveDeclarations declarations)
    {
        var bind = declarations.BinderAt(fragment);
        foreach (var invocation in fragment.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var position = fragment.Trivia.FullSpan.Start + NameOf(invocation).SpanStart;
            if (ConfigurationNodes.CallNode(invocation, model: null) is { } node)
            {
                if (AreaOfCall(node.Name, invocation) is { } area)
                    yield return new InactiveCall(fragment.Tree, position, node.Name, area, node.Package, RegisteredClass: null);
            }
            else if (TypedOptions(invocation, bind) is { } options)
            {
                yield return new InactiveCall(fragment.Tree, position, ConfigurationSurface.MethodName(invocation.Expression)!,
                    ConfigurationSurface.AreasOf(options)[0], ConfigurationNodes.PackageOfOptions(options), RegisteredClass: null);
            }
            else if (Registration(invocation, bind, declarations) is { } registration)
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
    /// The registration of an options class <paramref name="invocation"/> is, by its syntax, with the options it
    /// configures and the class of the compilation whose configuration it runs:
    /// <list type="bullet">
    /// <item><c>ConfigureOptions&lt;T&gt;</c> — the options of the classes <c>T</c> may be: the class it binds to at the
    /// place of the branch and the classes of the inactive text of its qualified name; none of them an options
    /// class: not a registration; found nowhere: options not known;</item>
    /// <item><c>AddTransient</c> / <c>AddSingleton</c> / <c>AddScoped</c> of an options interface of the document —
    /// its options, and the class of the second type argument, when one is bound and the inactive text declares no
    /// class of its name.</item>
    /// </list>
    /// </summary>
    private static OptionsClass? Registration(
        InvocationExpressionSyntax invocation, Func<TypeSyntax, INamedTypeSymbol?> bind, InactiveDeclarations declarations)
    {
        if (GenericNameOf(invocation) is not { } generic)
            return null;

        var name = generic.Identifier.ValueText;
        var arguments = generic.TypeArgumentList.Arguments;
        if (name == ConfigureOptions && arguments is [var type])
        {
            List<OptionsClass?> alternatives = [.. declarations.Of(type)];
            if (bind(type) is { } bound)
                alternatives.Add(OptionsOfClass(bound) is { } options ? new OptionsClass(options, bound.OriginalDefinition) : null);
            return alternatives.Count == 0 ? new OptionsClass(null, null) : Agreed(alternatives);
        }

        if (ServiceRegistrations.Contains(name, StringComparer.Ordinal) && arguments.Count is 1 or 2
            && (ConfigurationSurface.OptionsInterfaceOf(arguments[0])?.Options
                ?? (bind(arguments[0]) is { } service ? ConfigurationSurface.OptionsInterfaceOfSymbol(service)?.Options : null)) is { } registered)
        {
            var implementation = arguments.Count == 2 && declarations.Of(arguments[1]).Count == 0 ? bind(arguments[1])?.OriginalDefinition : null;
            return new OptionsClass(registered, implementation);
        }

        return null;
    }

    /// <summary>
    /// What the classes a written type may name agree on: none an options class — not a registration; else the
    /// options all the options classes among them configure (they differ: not known), and the class of the
    /// compilation only when one class alone answers.
    /// </summary>
    private static OptionsClass? Agreed(IReadOnlyList<OptionsClass?> alternatives)
    {
        var classes = alternatives.OfType<OptionsClass>().ToList();
        if (classes.Count == 0)
            return null;
        var options = classes.Select(c => c.Options).Distinct().ToList();
        return new OptionsClass(options is [var agreed] ? agreed : null, alternatives.Count == 1 ? classes[0].Class : null);
    }

    /// <summary>The options of the document a bound class or interface configures, by the options interfaces it implements.</summary>
    private static OptionsKind? OptionsOfClass(INamedTypeSymbol type) =>
        (type.TypeKind == TypeKind.Interface ? type.AllInterfaces.Prepend(type) : type.AllInterfaces.AsEnumerable())
            .Select(ConfigurationSurface.OptionsInterfaceOfSymbol)
            .FirstOrDefault(shape => shape != null)?.Options;

    /// <summary>
    /// The classes declared in the inactive text, by their qualified names: the namespaces and types around the
    /// branch in its tree, then those around the declaration in the branch.
    /// </summary>
    private sealed class InactiveDeclarations
    {
        private sealed record Declaration(string[] Path, Fragment Fragment, TypeDeclarationSyntax Type);

        private readonly ILookup<string, Declaration> _byName;
        private readonly CSharpCompilation _compilation;
        private readonly Dictionary<SyntaxTree, SemanticModel> _models = [];
        private readonly Dictionary<TypeDeclarationSyntax, OptionsClass?> _options = [];

        public InactiveDeclarations(IEnumerable<Fragment> fragments, CSharpCompilation compilation)
        {
            _compilation = compilation;
            _byName = fragments
                .SelectMany(fragment =>
                {
                    var around = ContainersAround(fragment);
                    return fragment.Root.DescendantNodes().OfType<TypeDeclarationSyntax>()
                        .Select(type => new Declaration([.. around, .. Containers(type.Parent), type.Identifier.ValueText], fragment, type));
                })
                .ToLookup(declaration => declaration.Path[^1], StringComparer.Ordinal);
        }

        /// <summary>Binds a type written in <paramref name="fragment"/> where the branch stands, with the usings and the namespace there.</summary>
        public Func<TypeSyntax, INamedTypeSymbol?> BinderAt(Fragment fragment)
        {
            if (!_models.TryGetValue(fragment.Tree, out var model))
                _models[fragment.Tree] = model = _compilation.GetSemanticModel(fragment.Tree);
            var at = fragment.Trivia.SpanStart;
            return type => model.GetSpeculativeTypeInfo(at, type, SpeculativeBindingOption.BindAsTypeOrNamespace).Type switch
            {
                INamedTypeSymbol named and not IErrorTypeSymbol => named,
                _ => null,
            };
        }

        /// <summary>
        /// What each class of the inactive text <paramref name="written"/> may name configures (<see langword="null"/>:
        /// not an options class): the classes whose qualified names end with the written one.
        /// </summary>
        public IReadOnlyList<OptionsClass?> Of(TypeSyntax written)
        {
            if (Segments(written) is not { Count: > 0 } segments)
                return [];
            return _byName[segments[^1]]
                .Where(declaration => declaration.Path.Length >= segments.Count && declaration.Path[^segments.Count..].SequenceEqual(segments))
                .Select(OptionsOf)
                .ToList();
        }

        /// <summary>
        /// What a class of the inactive text configures: the options interface its base list names; else the options
        /// of a base it derives from, bound at the place of its branch (that base is the class whose configuration
        /// runs); else, with a base not bound, options not known; else it is not an options class.
        /// </summary>
        private OptionsClass? OptionsOf(Declaration declaration)
        {
            if (_options.TryGetValue(declaration.Type, out var known))
                return known;

            OptionsClass? found = null;
            var bases = declaration.Type.BaseList?.Types.Select(t => t.Type).ToList() ?? [];
            if (bases.Select(ConfigurationSurface.OptionsInterfaceOf).FirstOrDefault(shape => shape != null) is { } shape)
                found = new OptionsClass(shape.Options, null);
            else
            {
                var bind = BinderAt(declaration.Fragment);
                var unbound = false;
                foreach (var type in bases)
                {
                    if (bind(type) is not { } bound)
                        unbound = true;
                    else if (OptionsOfClass(bound) is { } options)
                    {
                        found = new OptionsClass(options, bound.TypeKind == TypeKind.Class ? bound.OriginalDefinition : null);
                        break;
                    }
                }
                if (found == null && unbound)
                    found = new OptionsClass(null, null);
            }

            _options[declaration.Type] = found;
            return found;
        }

        /// <summary>The namespaces and types around the branch of <paramref name="fragment"/> in its tree, outermost first.</summary>
        private static List<string> ContainersAround(Fragment fragment)
        {
            var at = fragment.Trivia.SpanStart;
            var around = fragment.Trivia.Token.Parent?.AncestorsAndSelf().Where(node => node.Span.Contains(at)).ToList() ?? [];
            var names = Containers(around.FirstOrDefault()).ToList();

            // After the last member of a file-scoped namespace the branch is trivia of the end of the file.
            if (!around.Any(node => node is BaseNamespaceDeclarationSyntax)
                && fragment.Tree.GetRoot() is CompilationUnitSyntax { Members: var members }
                && members.OfType<FileScopedNamespaceDeclarationSyntax>().FirstOrDefault(ns => ns.SpanStart < at) is { } fileScoped)
                names.InsertRange(0, Segments(fileScoped.Name) ?? []);
            return names;
        }

        /// <summary>The names of the namespaces and types around <paramref name="node"/> and of itself, outermost first.</summary>
        private static IEnumerable<string> Containers(SyntaxNode? node) =>
            node == null ? [] : node.AncestorsAndSelf().Reverse().SelectMany(NamesOf);

        private static IEnumerable<string> NamesOf(SyntaxNode node) => node switch
        {
            BaseNamespaceDeclarationSyntax ns => Segments(ns.Name) ?? [],
            BaseTypeDeclarationSyntax type => [type.Identifier.ValueText],
            _ => [],
        };
    }

    /// <summary>The identifiers of a written name, as the compiler reads them (<c>@Setup</c> is <c>Setup</c>); an alias qualifier is left out.</summary>
    private static List<string>? Segments(TypeSyntax type) => type switch
    {
        QualifiedNameSyntax qualified => Segments(qualified.Left) is { } left ? [.. left, qualified.Right.Identifier.ValueText] : null,
        AliasQualifiedNameSyntax aliased => [aliased.Name.Identifier.ValueText],
        SimpleNameSyntax simple => [simple.Identifier.ValueText],
        _ => null,
    };

    // =========================================================================
    // Classes registered only in inactive branches
    // =========================================================================

    /// <summary>
    /// The options classes of the compilation registered in inactive branches and referenced nowhere in the
    /// compiled trees outside their declarations: one pass over the names of those classes, each name of them
    /// bound once and looked up in the classes of its name not yet referenced.
    /// </summary>
    private static IReadOnlySet<INamedTypeSymbol> ClassesOnlyInInactiveBranches(
        IReadOnlyList<InactiveCall> calls, IEnumerable<SyntaxTree> trees, CSharpCompilation compilation)
    {
        var unreferenced = calls
            .Select(c => c.RegisteredClass?.OriginalDefinition)
            .OfType<INamedTypeSymbol>()
            .Where(type => type.Locations.Any(l => l.IsInSource))
            .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default)
            .GroupBy(type => type.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToHashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default), StringComparer.Ordinal);
        if (unreferenced.Count == 0)
            return new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);

        foreach (var tree in trees)
        {
            SemanticModel? model = null;
            foreach (var name in tree.GetRoot().DescendantNodes().OfType<SimpleNameSyntax>())
            {
                // The compiler reads @Setup as Setup.
                if (!unreferenced.TryGetValue(name.Identifier.ValueText, out var classes) || classes.Count == 0)
                    continue;

                model ??= compilation.GetSemanticModel(tree);
                var info = model.GetSymbolInfo(name);
                if (info.Symbol == null && info.CandidateSymbols.IsEmpty)
                {
                    // Bound to nothing at all: it may be any of these classes — in doubt, a reference.
                    classes.RemoveWhere(type => !IsInDeclarationOf(name, type));
                    continue;
                }

                foreach (var symbol in info.Symbol is { } bound ? [bound] : info.CandidateSymbols)
                {
                    if (TypeOf(symbol) is { } type && classes.Contains(type) && !IsInDeclarationOf(name, type))
                        classes.Remove(type);
                }
            }
        }

        return unreferenced.Values.SelectMany(classes => classes).ToHashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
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
