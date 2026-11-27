using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DotNetOpenApiExtract.Core.SourceAnalysis.Configuration;

/// <summary>A body of an options class a registration reads (Р-3, Р-4): its method, the options it configures, the position of its options parameter.</summary>
/// <param name="Method">The <c>Configure</c> / <c>PostConfigure</c> declaration.</param>
/// <param name="Options">The options type.</param>
/// <param name="Phase">The phase of the method.</param>
/// <param name="OptionsParameter">The position of the options parameter of the method.</param>
internal sealed record OptionsClassBody(MethodDeclarationSyntax Method, OptionsKind Options, OptionsPhase Phase, int OptionsParameter);

/// <summary>The options-class bodies a registration reads, and whether a class of the project is left undecided.</summary>
/// <param name="Bodies">The bodies to read.</param>
/// <param name="Undecided">The class is of the project, but which of its bodies runs is not decided: the registration is not applied.</param>
internal sealed record OptionsClasses(IReadOnlyList<OptionsClassBody> Bodies, bool Undecided)
{
    /// <summary>No class of the project.</summary>
    public static OptionsClasses None { get; } = new([], false);
}

/// <summary>
/// The links of the origin of options (Р-3, ПР-5) and the one definition of the event of an early read
/// of options (ПР-7).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>A registration reaches the options of the document when it is made on the host collection —
/// <c>builder.Services</c> of a host builder got straight, the parameter of <c>ConfigureServices</c>, a
/// straight alias of them, a parameter of a method of the project that received them — or on an
/// intermediate builder of it (<c>AddControllers()</c>, <c>AddAuthentication()</c>, <c>AddApiVersioning()</c>,
/// <c>AddOptions&lt;T&gt;()</c>), the ownership being carried by the walk. A collection of another origin
/// (<c>new ServiceCollection()</c>) is proved foreign; an untraced one leaves the applicability
/// unknown.</item>
/// <item>JSON options and <c>ApiExplorerOptions</c> are read from the instance of the default name: a
/// registration for every name (<c>…All</c>) or without a name reaches it, another constant name is
/// foreign, a name that is not a constant leaves the applicability unknown. The documents of
/// <c>AddOpenApi</c> and the schemes of <c>AddJwtBearer</c> are keyed by their own names instead.</item>
/// <item>An options class is read at each registration: the body of its <c>Configure</c> or
/// <c>PostConfigure</c> with the registered options. A deferred node gives no action.</item>
/// <item><c>RemoveAll</c> / <c>Replace</c> of an options service of the document removes every action of
/// that options type gathered up to the command; the registrations after it apply as usual, other
/// types are not touched. A <c>TryAdd…</c> registration is not applied; what was read before it stays.</item>
/// <item>A read of options during the configuration — <c>IOptions&lt;T&gt;.Value</c> and the like, or a
/// service provider built from the host collection before its end — makes the moment the options are
/// observed unknown: the actions of that type (of every type, for a built provider) are not applied
/// for that reason, at the place of the read.</item>
/// </list>
/// </remarks>
internal static class OptionsBinding
{
    /// <summary>The default options name: <c>Options.DefaultName</c>, the empty string.</summary>
    private const string DefaultName = "";

    /// <summary>
    /// The outcome of the origin of <paramref name="receiver"/> for a registration made on it: proved for
    /// the host's, foreign for another collection, applicability unknown for an untraced one. A call on
    /// options a registration handed in keeps the outcome of that registration, which its path already holds.
    /// </summary>
    public static LinkOutcome Origin(TracedValue receiver) => receiver switch
    {
        OptionsValue or NestedOptionsValue => LinkOutcome.Yes,
        ReceiverValue { Origin.Kind: OriginKind.Host } => LinkOutcome.Yes,
        ReceiverValue { Origin.Kind: OriginKind.Foreign } => LinkOutcome.Elsewhere(LinkReason.ForeignCollection),
        _ => LinkOutcome.No(LinkReason.UnknownApplicability),
    };

    /// <summary>
    /// The outcome of the options name of a registration of <paramref name="surface"/>: JSON options and
    /// <c>ApiExplorerOptions</c> reach the default instance with no name, the default name or <c>…All</c>;
    /// another constant name is foreign; a name that is not a constant leaves the applicability unknown.
    /// Other options are keyed by their own names and always pass.
    /// </summary>
    public static LinkOutcome Name(InvocationExpressionSyntax invocation, SurfaceCall surface, IMethodSymbol? symbol, CSharpCompilation compilation)
    {
        if (surface.Options is not { } kind || !ConfigurationSurface.IsNameFiltered(kind) || surface.Entry.AllNames)
            return LinkOutcome.Yes;
        return NameOutcome(NameArgument(invocation, symbol), compilation);
    }

    /// <summary>The outcome of an options name written as <paramref name="argument"/>; no argument is the default name.</summary>
    private static LinkOutcome NameOutcome(ExpressionSyntax? argument, CSharpCompilation compilation)
    {
        if (argument == null)
            return LinkOutcome.Yes;
        return InvocationMatcher.GetStringValue(argument, compilation) switch
        {
            // Options.DefaultName is a static field, not a constant: taken by what it is, not by its name.
            null => IsOptionsDefaultName(argument, compilation) ? LinkOutcome.Yes : LinkOutcome.No(LinkReason.UnknownApplicability),
            DefaultName => LinkOutcome.Yes,
            _ => LinkOutcome.Elsewhere(LinkReason.ForeignName),
        };
    }

    /// <summary>
    /// Whether <paramref name="argument"/> is <c>Microsoft.Extensions.Options.Options.DefaultName</c>: by its
    /// symbol, or — when it does not bind — written as <c>Options.DefaultName</c>.
    /// </summary>
    private static bool IsOptionsDefaultName(ExpressionSyntax argument, CSharpCompilation compilation)
    {
        if (ObjectView.Strip(argument) is not MemberAccessExpressionSyntax { Name.Identifier.Text: "DefaultName" } member)
            return false;
        var symbol = compilation.ContainsSyntaxTree(member.SyntaxTree) ? compilation.GetSemanticModel(member.SyntaxTree).GetSymbolInfo(member).Symbol : null;
        if (symbol != null)
            return symbol.ContainingType is { Name: "Options" } type && type.ContainingNamespace?.ToDisplayString() == "Microsoft.Extensions.Options";
        return member.Expression switch
        {
            IdentifierNameSyntax { Identifier.Text: "Options" } => true,
            MemberAccessExpressionSyntax { Name.Identifier.Text: "Options" } => true,
            _ => false,
        };
    }

    /// <summary>
    /// The outcome of the name an <c>OptionsBuilder&lt;T&gt;</c> is created for by <c>AddOptions&lt;T&gt;(name)</c>,
    /// by the same rule as a registration's name; <see langword="null"/> for another builder.
    /// </summary>
    public static LinkOutcome? BuilderName(InvocationExpressionSyntax invocation, SurfaceCall surface, IMethodSymbol? symbol, CSharpCompilation compilation)
    {
        if (surface.Name != "AddOptions" || surface.Options is not { } kind || !ConfigurationSurface.IsNameFiltered(kind))
            return null;
        var argument = symbol != null
            ? NameArgument(invocation, symbol)
            : invocation.ArgumentList.Arguments is [var only] ? only.Expression : null;
        return argument == null ? LinkOutcome.Yes : NameOutcome(argument, compilation);
    }

    /// <summary>
    /// The argument that names the options of a <c>Configure&lt;T&gt;(name, …)</c>-like registration: the
    /// parameter <c>name</c> of type string by symbol; without a symbol, a first argument that is not the
    /// last one and not a delegate.
    /// </summary>
    private static ExpressionSyntax? NameArgument(InvocationExpressionSyntax invocation, IMethodSymbol? symbol)
    {
        var arguments = invocation.ArgumentList.Arguments;
        if (symbol != null)
        {
            var parameters = symbol.Parameters;
            for (var i = 0; i < arguments.Count; i++)
            {
                var parameter = arguments[i].NameColon is { } named
                    ? parameters.FirstOrDefault(p => p.Name == named.Name.Identifier.Text)
                    : i < parameters.Length ? parameters[i] : null;
                if (parameter is { Name: "name", Type.SpecialType: SpecialType.System_String })
                    return arguments[i].Expression;
            }
            return null;
        }

        return arguments.Count >= 2 && ObjectView.Strip(arguments[0].Expression) is not AnonymousFunctionExpressionSyntax
            ? arguments[0].Expression
            : null;
    }

    /// <summary>
    /// The options-class bodies a registration reads: the class <c>T</c> of <c>ConfigureOptions&lt;T&gt;()</c>,
    /// of <c>AddTransient|AddSingleton|AddScoped&lt;IConfigureOptions&lt;X&gt;, T&gt;()</c> and their
    /// <c>TryAdd…</c> forms, of <c>ServiceDescriptor</c> factories in <c>Replace</c> / <c>TryAddEnumerable</c>,
    /// or of an instance <c>new T()</c> passed to the registration; <see cref="OptionsClasses.Undecided"/>
    /// when the class is of the project but which body runs is not decided.
    /// </summary>
    /// <remarks>
    /// With symbols, the registered interface (every options interface of the document <c>T</c> implements,
    /// for <c>ConfigureOptions</c>) decides, and the body is its implementation on <c>T</c>, found the way the
    /// runtime finds it — in a base class too. Without symbols, the method of the interface's name and arity
    /// whose options parameter is written with the registered options type is taken; none or several of them
    /// leave the body undecided. A deferred interface gives no body.
    /// </remarks>
    public static OptionsClasses ClassBodies(InvocationExpressionSyntax invocation, CSharpCompilation compilation)
    {
        var (classType, service) = ClassAndService(invocation);
        if (classType == null)
            return OptionsClasses.None;

        if (TypeOf(classType, compilation) is { } type)
            return BodiesBySymbol(type, service, compilation);

        var declarations = Declarations(classType, compilation).ToList();
        if (declarations.Count == 0)
            return OptionsClasses.None;

        var interfaces = new List<(OptionsKind Options, OptionsPhase Phase, bool Deferred)>();
        if (service != null)
        {
            if (ConfigurationSurface.OptionsInterfaceOf(service) is { Deferred: false } registered)
                interfaces.Add(registered);
        }
        else
        {
            foreach (var baseType in declarations.SelectMany(d => d.BaseList?.Types ?? default))
            {
                if (ConfigurationSurface.OptionsInterfaceOf(baseType.Type) is { Deferred: false } written)
                    interfaces.Add(written);
            }
        }

        var bodies = new List<OptionsClassBody>();
        foreach (var (options, phase, _) in interfaces)
        {
            var (method, arity) = MethodOf(phase);
            var fitting = declarations
                .SelectMany(d => d.Members.OfType<MethodDeclarationSyntax>())
                .Where(m => m.Identifier.Text == method && m.ParameterList.Parameters.Count == arity && (m.Body != null || m.ExpressionBody != null))
                .Where(m => m.ParameterList.Parameters[arity - 1].Type is { } written
                            && ConfigurationSurface.OptionsOfTypeSyntax(written) is { } writtenKind && Compatible(writtenKind, options))
                .ToList();
            if (fitting.Count != 1)
                return new OptionsClasses(bodies, Undecided: true);
            bodies.Add(new OptionsClassBody(fitting[0], options, phase, arity - 1));
        }
        return new OptionsClasses(bodies, Undecided: false);
    }

    /// <summary>The bodies of the options interfaces <paramref name="type"/> implements, by symbol.</summary>
    private static OptionsClasses BodiesBySymbol(INamedTypeSymbol type, TypeSyntax? service, CSharpCompilation compilation)
    {
        IEnumerable<INamedTypeSymbol> interfaces = type.AllInterfaces;
        if (service != null)
        {
            var bound = compilation.ContainsSyntaxTree(service.SyntaxTree)
                ? compilation.GetSemanticModel(service.SyntaxTree).GetTypeInfo(service).Type as INamedTypeSymbol
                : null;
            if (bound is { TypeKind: not TypeKind.Error })
            {
                interfaces = interfaces.Where(i => SymbolEqualityComparer.Default.Equals(i, bound));
            }
            else
            {
                // The service type does not bind: the interfaces of the class it can name.
                var written = ConfigurationSurface.OptionsInterfaceOf(service);
                interfaces = interfaces.Where(i => ConfigurationSurface.OptionsInterfaceOfSymbol(i) is { } shape
                                                   && written is { } w && w.Phase == shape.Phase && Compatible(w.Options, shape.Options));
            }
        }

        // IConfigureNamedOptions<T> is deferred for its T (US-8): the Configure of its base IConfigureOptions<T>
        // is not read either. Its PostConfigure of the same T (IPostConfigureOptions<T>), and the options of
        // other types the class configures, are read.
        var named = type.AllInterfaces
            .Where(i => i.Name == "IConfigureNamedOptions" && ConfigurationSurface.OptionsInterfaceOfSymbol(i) is { } shape && shape.Deferred)
            .Select(i => ConfigurationSurface.OptionsInterfaceOfSymbol(i)!.Value.Options)
            .ToHashSet();

        var bodies = new List<OptionsClassBody>();
        foreach (var implemented in interfaces)
        {
            if (ConfigurationSurface.OptionsInterfaceOfSymbol(implemented) is not { Deferred: false } shape
                || shape.Phase == OptionsPhase.Configure && named.Contains(shape.Options))
                continue;
            var (method, _) = MethodOf(shape.Phase);
            var member = implemented.GetMembers(method).OfType<IMethodSymbol>().FirstOrDefault();
            if (member == null || type.FindImplementationForInterfaceMember(member) is not IMethodSymbol implementation)
                continue;
            var declaration = implementation.DeclaringSyntaxReferences.Select(r => r.GetSyntax())
                .OfType<MethodDeclarationSyntax>().FirstOrDefault(m => m.Body != null || m.ExpressionBody != null);
            if (declaration == null)
                return new OptionsClasses(bodies, Undecided: true);
            bodies.Add(new OptionsClassBody(declaration, shape.Options, shape.Phase, implementation.Parameters.Length - 1));
        }
        return new OptionsClasses(bodies, Undecided: false);
    }

    private static (string Method, int Arity) MethodOf(OptionsPhase phase) =>
        phase == OptionsPhase.PostConfigure ? ("PostConfigure", 2) : ("Configure", 1);

    /// <summary>Whether two options types written or bound can be the same: equal, or a JSON options of an unknown context and a JSON options.</summary>
    private static bool Compatible(OptionsKind a, OptionsKind b) =>
        a == b || IsJson(a) && IsJson(b) && (a == OptionsKind.JsonUnknownContext || b == OptionsKind.JsonUnknownContext);

    private static bool IsJson(OptionsKind kind) => kind is OptionsKind.MvcJson or OptionsKind.HttpJson or OptionsKind.JsonUnknownContext;

    /// <summary>
    /// The declarations of the class a registration of an options class names (every partial part), by its
    /// symbol or, without one, by its name; empty when it names none.
    /// </summary>
    public static IEnumerable<SyntaxNode> ClassDeclarations(InvocationExpressionSyntax invocation, CSharpCompilation compilation)
    {
        var (classType, _) = ClassAndService(invocation);
        if (classType == null)
            return [];
        return TypeOf(classType, compilation) is { } type
            ? type.DeclaringSyntaxReferences.Select(r => r.GetSyntax())
            : Declarations(classType, compilation);
    }

    /// <summary>The class a registration registers and the options interface it registers it as, if named.</summary>
    private static (TypeSyntax? Class, TypeSyntax? Service) ClassAndService(InvocationExpressionSyntax invocation)
    {
        var typeArguments = invocation.Expression switch
        {
            MemberAccessExpressionSyntax { Name: GenericNameSyntax generic } => generic.TypeArgumentList.Arguments.ToList(),
            MemberBindingExpressionSyntax { Name: GenericNameSyntax generic } => generic.TypeArgumentList.Arguments.ToList(),
            GenericNameSyntax generic => generic.TypeArgumentList.Arguments.ToList(),
            _ => [],
        };
        var descriptors = invocation.ArgumentList.Arguments
            .SelectMany(a => a.Expression.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
            .Select(i => i.Expression switch
            {
                MemberAccessExpressionSyntax { Name: GenericNameSyntax generic } => generic.TypeArgumentList.Arguments.ToList(),
                _ => [],
            })
            .Where(list => list.Count == 2)
            .ToList();

        // ConfigureOptions<T>(): T itself.
        if (ConfigurationSurface.MethodName(invocation.Expression) == "ConfigureOptions")
            return (typeArguments.FirstOrDefault(), null);

        foreach (var pair in descriptors.Prepend(typeArguments))
        {
            if (pair.Count == 2 && ConfigurationSurface.OptionsInterfaceOf(pair[0]) != null)
                return (pair[1], pair[0]);
        }

        // AddSingleton<IConfigureOptions<X>>(new T()): the class of the instance.
        if (typeArguments is [var only] && ConfigurationSurface.OptionsInterfaceOf(only) != null
            && invocation.ArgumentList.Arguments.Select(a => ObjectView.Strip(a.Expression)).OfType<ObjectCreationExpressionSyntax>().FirstOrDefault() is { } creation)
            return (creation.Type, only);

        return (null, null);
    }

    /// <summary>The declarations of a class of the project named by <paramref name="classType"/>.</summary>
    private static IEnumerable<TypeDeclarationSyntax> Declarations(TypeSyntax classType, CSharpCompilation compilation)
    {
        if (TypeOf(classType, compilation) is { } type)
        {
            return type.DeclaringSyntaxReferences.Select(r => r.GetSyntax()).OfType<TypeDeclarationSyntax>();
        }

        var name = TypeSyntaxHelper.GetUnqualifiedTypeName(classType);
        var matching = compilation.SyntaxTrees
            .SelectMany(t => t.GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>())
            .Where(t => t.Identifier.Text == name)
            .ToList();
        // Without a symbol only one class of that name is taken; several are not decided.
        return matching.Count == 1 ? matching : [];
    }

    private static INamedTypeSymbol? TypeOf(TypeSyntax type, CSharpCompilation compilation)
    {
        if (!compilation.ContainsSyntaxTree(type.SyntaxTree))
            return null;
        return compilation.GetSemanticModel(type.SyntaxTree).GetTypeInfo(type).Type is INamedTypeSymbol { TypeKind: not TypeKind.Error } named
               && ConfigurationSurface.IsDeclaredInSource(named)
            ? named
            : null;
    }

    /// <summary>
    /// The options type a removal (<c>RemoveAll&lt;IConfigureOptions&lt;X&gt;&gt;()</c>,
    /// <c>Replace(ServiceDescriptor…&lt;IConfigureOptions&lt;X&gt;, T&gt;())</c>) removes the registrations
    /// of, as the surface recognized it.
    /// </summary>
    public static OptionsKind? Removed(SurfaceCall surface) => surface.Kind == SurfaceKind.Removal ? surface.Options : null;

    /// <summary>
    /// Whether a registration of <paramref name="surface"/> binds its options to a configuration section
    /// instead of a delegate: <c>Configure&lt;T&gt;(section)</c>, <c>OptionsBuilder&lt;T&gt;.Bind</c> /
    /// <c>.BindConfiguration</c>.
    /// </summary>
    public static bool BindsSection(InvocationExpressionSyntax invocation, SurfaceCall surface, IMethodSymbol? symbol)
    {
        if (surface.Kind == SurfaceKind.SectionBinding)
            return true;
        if (surface.Kind != SurfaceKind.Registration || surface.Entry.ImpliedOptions != null)
            return false;
        var arguments = invocation.ArgumentList.Arguments;
        for (var i = 0; i < arguments.Count; i++)
        {
            var parameter = symbol == null ? null
                : i + (symbol.ReducedFrom == null && symbol.IsExtensionMethod ? 1 : 0) < symbol.Parameters.Length
                    ? symbol.Parameters[i + (symbol.ReducedFrom == null && symbol.IsExtensionMethod ? 1 : 0)]
                    : null;
            if (ConfigurationSurface.IsSectionArgument(arguments[i].Expression, parameter))
                return true;
        }
        return false;
    }

    /// <summary>
    /// The one definition of the early read of options (ПР-7) at a member read: <c>.Value</c> of
    /// <c>IOptions&lt;T&gt;</c> / <c>IOptionsSnapshot&lt;T&gt;</c>, <c>.CurrentValue</c> of
    /// <c>IOptionsMonitor&lt;T&gt;</c>, for an options type <c>T</c> of the document — by the bound type of
    /// the receiver, else by the type written at <c>GetRequiredService&lt;IOptions&lt;T&gt;&gt;()</c> or at the
    /// declaration of the field, parameter or local read. <see langword="null"/> when the read is not one.
    /// </summary>
    public static OptionsKind? EarlyRead(ExpressionSyntax node, string name, SemanticModel? model)
    {
        if (node is not MemberAccessExpressionSyntax member || !ConfigurationSurface.OptionsAccessors.Values.Contains(name))
            return null;

        if (model?.GetTypeInfo(member.Expression).Type is INamedTypeSymbol { IsGenericType: true, TypeArguments: [var argument] } accessor
            and not IErrorTypeSymbol
            && ConfigurationSurface.OptionsAccessors.TryGetValue(accessor.Name, out var accessorMember) && accessorMember == name
            && accessor.ContainingNamespace?.ToDisplayString() == "Microsoft.Extensions.Options")
            return ConfigurationSurface.OptionsOfType(argument);

        var written = member.Expression switch
        {
            InvocationExpressionSyntax resolution when ConfigurationSurface.MethodName(resolution.Expression) is { } method
                                                       && ConfigurationSurface.ServiceResolutions.Contains(method) =>
                resolution.Expression switch
                {
                    MemberAccessExpressionSyntax { Name: GenericNameSyntax { TypeArgumentList.Arguments: [var type] } } => type,
                    GenericNameSyntax { TypeArgumentList.Arguments: [var type] } => type,
                    _ => null,
                },
            IdentifierNameSyntax identifier => DeclaredType(identifier),
            MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name: IdentifierNameSyntax field } => DeclaredType(field),
            _ => null,
        };
        return written is GenericNameSyntax { TypeArgumentList.Arguments: [var options] } generic
               && ConfigurationSurface.OptionsAccessors.TryGetValue(generic.Identifier.Text, out var read) && read == name
            ? ConfigurationSurface.OptionsOfTypeSyntax(options)
            : written is QualifiedNameSyntax { Right: GenericNameSyntax { TypeArgumentList.Arguments: [var qualifiedOptions] } qualified }
              && ConfigurationSurface.OptionsAccessors.TryGetValue(qualified.Identifier.Text, out var qualifiedRead) && qualifiedRead == name
                ? ConfigurationSurface.OptionsOfTypeSyntax(qualifiedOptions)
                : null;
    }

    /// <summary>The type written at the declaration of the field, parameter or local <paramref name="name"/> reads, searched in the enclosing type.</summary>
    private static TypeSyntax? DeclaredType(IdentifierNameSyntax name)
    {
        var text = name.Identifier.Text;
        for (SyntaxNode? scope = name.Parent; scope != null; scope = scope.Parent)
        {
            switch (scope)
            {
                case BaseMethodDeclarationSyntax method when method.ParameterList.Parameters.FirstOrDefault(p => p.Identifier.Text == text) is { Type: { } type }:
                    return type;
                case BlockSyntax block when block.Statements.OfType<LocalDeclarationStatementSyntax>()
                        .FirstOrDefault(d => d.Declaration.Variables.Any(v => v.Identifier.Text == text)) is { } local
                        && !local.Declaration.Type.IsVar:
                    return local.Declaration.Type;
                case TypeDeclarationSyntax type:
                    foreach (var field in type.Members.OfType<FieldDeclarationSyntax>())
                    {
                        if (field.Declaration.Variables.Any(v => v.Identifier.Text == text))
                            return field.Declaration.Type;
                    }
                    foreach (var property in type.Members.OfType<PropertyDeclarationSyntax>())
                    {
                        if (property.Identifier.Text == text)
                            return property.Type;
                    }
                    return null;
            }
        }
        return null;
    }
}
