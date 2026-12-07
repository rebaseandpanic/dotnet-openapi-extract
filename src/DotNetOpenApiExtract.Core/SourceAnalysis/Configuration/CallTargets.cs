using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DotNetOpenApiExtract.Core.SourceAnalysis.Configuration;

/// <summary>
/// Where a call-link leads (ПР-4): the one body that runs, or why none is taken. When the link is not
/// proved, <see cref="Candidates"/> are the bodies it could lead to: they are read under the failing link,
/// so their actions are seen and not applied, and none of them is chosen (ИНВ-7).
/// </summary>
/// <param name="Outcome">Proved, or the reason of the link.</param>
/// <param name="BySymbol">The decision is the bound symbol's; otherwise the syntactic rule's.</param>
/// <param name="Candidates">The declarations with a body: the one that runs, or those it could be.</param>
/// <param name="ReceiverIsThis">Whether the receiver binds to the <c>this</c> parameter of an extension declaration.</param>
internal sealed record CallTarget(LinkOutcome Outcome, bool BySymbol, IReadOnlyList<SyntaxNode> Candidates, bool ReceiverIsThis);

/// <summary>The type a <c>UseStartup</c> names and the decision on its <c>ConfigureServices</c>.</summary>
/// <param name="Outcome">Proved when <c>ConfigureServices</c> runs; otherwise the reason.</param>
/// <param name="ConfigureServices">The <c>ConfigureServices</c> declaration to read when proved.</param>
internal sealed record StartupTarget(LinkOutcome Outcome, MethodDeclarationSyntax? ConfigureServices);

/// <summary>
/// The call-links of ПР-4 in the terms of <see cref="LinkProof"/>, and the one definition of the
/// syntactic resolution of a method of the project for a call that does not bind (ПР-8).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>A bound method of the project runs its own body when it is not virtual, when the exact type of
/// its receiver is known (an object created straight in the walk, a <c>sealed</c> type) — the body of the
/// override of that type — or when it is static. A virtual or interface call on a receiver of unknown
/// exact type runs none of its bodies.</item>
/// <item>A partial method is taken by its implementation part.</item>
/// <item>A call that does not bind is resolved by the declarations of the project of the same simple name
/// and a fitting form: an extension with <c>this</c> for <c>x.M(…)</c>, a static method of the type named
/// by the receiver, a method or local function for <c>M(…)</c>; the number of arguments fits with optional
/// parameters and <c>params</c>. Exactly one fitting declaration proves the link; several prove none. A
/// bound call is never revised by this rule.</item>
/// <item>A call that does not bind and that no declaration of the compilation fits, while the target
/// assembly declares a method of that name, leads into a body outside the compilation (ПР-2).</item>
/// <item>A delegate variable is read when its one value is its initializer — a lambda, an anonymous method
/// or a method group — and nothing writes it after its declaration in the body that declares it.</item>
/// </list>
/// </remarks>
internal sealed class CallTargets
{
    private readonly CSharpCompilation _compilation;
    private readonly string? _targetAssemblyPath;
    private ILookup<string, SyntaxNode>? _declarationsByName;
    private Lazy<TargetMethods>? _targetMethods;

    public CallTargets(CSharpCompilation compilation, string? targetAssemblyPath)
    {
        _compilation = compilation;
        _targetAssemblyPath = targetAssemblyPath;
    }

    // =========================================================================
    // Calls
    // =========================================================================

    /// <summary>
    /// Where <paramref name="invocation"/> leads, bound to <paramref name="symbol"/> or not, on
    /// <paramref name="receiver"/>; <see langword="null"/> when it is not a call of the project.
    /// </summary>
    public CallTarget? OfCall(InvocationExpressionSyntax invocation, IMethodSymbol? symbol, TracedValue receiver)
    {
        if (symbol != null)
            return ConfigurationSurface.IsDeclaredInSource(symbol) ? OfSymbol(symbol, receiver, ReceiverExpression(invocation.Expression)) : null;

        var matching = MatchingDeclarations(invocation.Expression, invocation.ArgumentList.Arguments.Count).ToList();
        var receiverIsThis = invocation.Expression is MemberAccessExpressionSyntax or MemberBindingExpressionSyntax;
        return matching.Count switch
        {
            0 => null,
            1 => new CallTarget(LinkOutcome.Yes, BySymbol: false, matching, receiverIsThis && IsExtension(matching[0])),
            _ => new CallTarget(LinkOutcome.No(LinkReason.AmbiguousDeclarations), BySymbol: false, matching,
                receiverIsThis && matching.All(IsExtension)),
        };
    }

    /// <summary>
    /// Whether a call that does not bind and that no declaration of the compilation fits names a method
    /// the target assembly declares: its body is outside the compilation (ПР-2).
    /// </summary>
    public bool LeadsOutsideCompilation(InvocationExpressionSyntax invocation)
    {
        if (ConfigurationSurface.MethodName(invocation.Expression) is not { } name)
            return false;
        var methods = TargetMethodsOfAssembly();
        var arguments = invocation.ArgumentList.Arguments.Count;
        return invocation.Expression switch
        {
            // T.M(…): a static method of T; x.M(…) on a value: an extension method taking x as this.
            MemberAccessExpressionSyntax member when Receiver(member.Expression) is { } type
                                                     && methods.Find(name).Any(m => m.Type == type && m.Accepts(arguments)) => true,
            MemberAccessExpressionSyntax or MemberBindingExpressionSyntax => methods.Find(name).Any(m => m.IsExtension && m.Accepts(arguments + 1)),
            _ => methods.Find(name).Any(m => m.Accepts(arguments)),
        };
    }

    /// <summary>The decision on a bound method of the project on <paramref name="receiver"/>.</summary>
    private CallTarget OfSymbol(IMethodSymbol symbol, TracedValue receiver, ExpressionSyntax? receiverExpression)
    {
        var method = symbol.ReducedFrom ?? symbol;
        method = method.PartialImplementationPart ?? method;
        var receiverIsThis = symbol.ReducedFrom != null;

        // base.M() calls the base implementation itself: not a virtual dispatch.
        if (!IsVirtual(method) || receiverExpression is BaseExpressionSyntax)
            return Single(method, receiverIsThis);

        // A virtual or interface call: the body of the exact type of the receiver, when it is known — an
        // object created straight in the walk, or an expression whose type is sealed.
        if (receiver is ObjectValue { Type: { } exact } && ImplementationOn(exact, method) is { } implementation)
            return Single(implementation, receiverIsThis);
        if (SealedTypeOf(receiverExpression) is { } sealedType && ImplementationOn(sealedType, method) is { } inherited)
            return Single(inherited, receiverIsThis);
        if (method.ContainingType is { IsSealed: true } || method.IsSealed)
            return Single(method, receiverIsThis);

        var candidates = new[] { method }.Concat(OverridesOf(method))
            .Select(BodyOf).OfType<SyntaxNode>().Distinct().ToList();
        return new CallTarget(LinkOutcome.No(LinkReason.UnknownReceiver), BySymbol: true, candidates, receiverIsThis);
    }

    /// <summary>The receiver expression of a call or group written <c>x.M</c>, if any.</summary>
    private static ExpressionSyntax? ReceiverExpression(ExpressionSyntax expression) =>
        expression is MemberAccessExpressionSyntax member ? member.Expression : null;

    /// <summary>The type of <paramref name="receiver"/> when it binds to a sealed class or a struct: the exact type of any value it has.</summary>
    private INamedTypeSymbol? SealedTypeOf(ExpressionSyntax? receiver)
    {
        if (receiver == null || !_compilation.ContainsSyntaxTree(receiver.SyntaxTree))
            return null;
        return _compilation.GetSemanticModel(receiver.SyntaxTree).GetTypeInfo(receiver).Type is INamedTypeSymbol { IsSealed: true, TypeKind: not TypeKind.Error } type
            ? type
            : null;
    }

    private static CallTarget Single(IMethodSymbol method, bool receiverIsThis)
    {
        var body = BodyOf(method);
        return new CallTarget(LinkOutcome.Yes, BySymbol: true, body != null ? [body] : [], receiverIsThis);
    }

    private static bool IsVirtual(IMethodSymbol method) =>
        method.IsVirtual || method.IsAbstract || method.IsOverride
        || method.ContainingType?.TypeKind == TypeKind.Interface && !method.IsStatic;

    /// <summary>The method of <paramref name="type"/> (or of its base types) that runs for a call of <paramref name="method"/>.</summary>
    private static IMethodSymbol? ImplementationOn(INamedTypeSymbol type, IMethodSymbol method)
    {
        if (method.ContainingType?.TypeKind == TypeKind.Interface)
            return type.FindImplementationForInterfaceMember(method) as IMethodSymbol;

        for (var current = type; current != null; current = current.BaseType)
        {
            foreach (var candidate in current.GetMembers(method.Name).OfType<IMethodSymbol>())
            {
                for (var overridden = candidate; overridden != null; overridden = overridden.OverriddenMethod)
                {
                    if (SymbolEqualityComparer.Default.Equals(overridden.OriginalDefinition, method.OriginalDefinition))
                        return candidate;
                }
            }
        }
        return null;
    }

    /// <summary>The overrides and implementations of <paramref name="method"/> declared in the project.</summary>
    private IEnumerable<IMethodSymbol> OverridesOf(IMethodSymbol method)
    {
        foreach (var type in SourceTypes())
        {
            if (ImplementationOn(type, method) is { } implementation
                && !SymbolEqualityComparer.Default.Equals(implementation.OriginalDefinition, method.OriginalDefinition))
                yield return implementation;
        }
    }

    private IEnumerable<INamedTypeSymbol> SourceTypes()
    {
        foreach (var tree in _compilation.SyntaxTrees)
        {
            var model = _compilation.GetSemanticModel(tree);
            foreach (var declaration in tree.GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                if (model.GetDeclaredSymbol(declaration) is { } type)
                    yield return type;
            }
        }
    }

    /// <summary>The declaration of <paramref name="method"/> that has a body.</summary>
    private static SyntaxNode? BodyOf(IMethodSymbol method)
    {
        var implementation = method.PartialImplementationPart ?? method;
        return implementation.DeclaringSyntaxReferences
            .Select(r => r.GetSyntax())
            .FirstOrDefault(HasBody);
    }

    /// <summary>Whether a method or local function declaration has a body the walk reads.</summary>
    internal static bool HasBody(SyntaxNode declaration) => declaration switch
    {
        MethodDeclarationSyntax method => method.Body != null || method.ExpressionBody != null,
        LocalFunctionStatementSyntax function => function.Body != null || function.ExpressionBody != null,
        _ => false,
    };

    // =========================================================================
    // The syntactic rule (ПР-8)
    // =========================================================================

    /// <summary>
    /// The declarations of the project with a body that fit a call of <paramref name="expression"/> with
    /// <paramref name="arguments"/> arguments: an extension method for <c>x.M(…)</c> (its <c>this</c>
    /// parameter takes the receiver), a static method of the type named by <c>T.M(…)</c>, a method or a
    /// local function for <c>M(…)</c>.
    /// </summary>
    /// <summary>
    /// Whether a declaration of the project has the name and the form of the call <paramref name="expression"/>
    /// whatever its parameters (an extension or a static method of the receiver type for <c>x.M(…)</c>, any
    /// method or local function for <c>M(…)</c>): a call that none of them fits is a call of the project that
    /// is not proved (ПР-8), not a call of another assembly.
    /// </summary>
    public bool HasDeclarationOfItsForm(ExpressionSyntax expression)
    {
        // The widest arity no declaration exceeds: only the form and the name are compared.
        _ = MatchingDeclarations(expression, 0).Any();
        var name = ConfigurationSurface.MethodName(expression);
        return name != null && _declarationsByName![name].Any(declaration => expression switch
        {
            MemberBindingExpressionSyntax => declaration is MethodDeclarationSyntax bound && IsExtension(bound),
            MemberAccessExpressionSyntax member =>
                declaration is MethodDeclarationSyntax method
                && (IsExtension(method) || IsStatic(method) && Receiver(member.Expression) == ContainingTypeName(method)),
            _ => true,
        });
    }

    public IEnumerable<SyntaxNode> MatchingDeclarations(ExpressionSyntax expression, int arguments)
    {
        var name = ConfigurationSurface.MethodName(expression);
        if (name == null)
            return [];

        _declarationsByName ??= _compilation.SyntaxTrees
            .SelectMany(tree => tree.GetRoot().DescendantNodes())
            .Where(node => node is MethodDeclarationSyntax or LocalFunctionStatementSyntax)
            .Where(HasBody)
            .ToLookup(node => node switch
            {
                MethodDeclarationSyntax method => method.Identifier.Text,
                _ => ((LocalFunctionStatementSyntax)node).Identifier.Text,
            }, StringComparer.Ordinal);

        return _declarationsByName[name].Where(declaration => expression switch
        {
            // x?.M(…): an extension on the receiver; the receiver is not a type here.
            MemberBindingExpressionSyntax =>
                declaration is MethodDeclarationSyntax bound && IsExtension(bound) && Accepts(bound.ParameterList, arguments + 1),
            MemberAccessExpressionSyntax member =>
                declaration is MethodDeclarationSyntax method
                && (IsExtension(method) && Accepts(method.ParameterList, arguments + 1)
                    || IsStatic(method) && Receiver(member.Expression) == ContainingTypeName(method)
                       && Accepts(method.ParameterList, arguments)),
            _ => declaration switch
            {
                MethodDeclarationSyntax method => Accepts(method.ParameterList, arguments),
                LocalFunctionStatementSyntax function => Accepts(function.ParameterList, arguments),
                _ => false,
            },
        });
    }

    private static bool IsExtension(SyntaxNode declaration) =>
        declaration is MethodDeclarationSyntax method
        && method.ParameterList.Parameters is [var first, ..] && first.Modifiers.Any(SyntaxKind.ThisKeyword);

    private static bool IsStatic(MethodDeclarationSyntax method) => method.Modifiers.Any(SyntaxKind.StaticKeyword);

    private static string? Receiver(ExpressionSyntax expression) => expression switch
    {
        IdentifierNameSyntax id => id.Identifier.Text,
        MemberAccessExpressionSyntax member => member.Name.Identifier.Text,
        _ => null,
    };

    private static string? ContainingTypeName(MethodDeclarationSyntax method) =>
        method.Parent is BaseTypeDeclarationSyntax type ? type.Identifier.Text : null;

    /// <summary>Whether a call with <paramref name="arguments"/> arguments fits <paramref name="parameters"/>.</summary>
    private static bool Accepts(ParameterListSyntax parameters, int arguments)
    {
        var list = parameters.Parameters;
        var hasParams = list.Any(p => p.Modifiers.Any(SyntaxKind.ParamsKeyword));
        var required = list.Count(p => p.Default == null && !p.Modifiers.Any(SyntaxKind.ParamsKeyword));
        return arguments >= required && (hasParams || arguments <= list.Count);
    }

    // =========================================================================
    // Delegates
    // =========================================================================

    /// <summary>
    /// Where a method group <paramref name="group"/> passed as a delegate leads: by its bound symbol (the
    /// same rule as a call, the delegate's parameter list taking the arguments), else by the syntactic rule
    /// with <paramref name="parameters"/> arguments. <see langword="null"/> when it is not a method of the project.
    /// </summary>
    public CallTarget? OfGroup(ExpressionSyntax group, IMethodSymbol? symbol, TracedValue receiver, int parameters)
    {
        if (symbol != null)
        {
            if (!ConfigurationSurface.IsDeclaredInSource(symbol))
                return null;
            var target = OfSymbol(symbol.ReducedFrom ?? symbol, receiver, ReceiverExpression(group));
            return target with { ReceiverIsThis = symbol.ReducedFrom != null };
        }

        // A group on a receiver fits an extension by its this parameter, a static method by its whole list.
        var matching = group is MemberAccessExpressionSyntax
            ? MatchingDeclarations(group, parameters).Where(IsExtension)
                .Concat(MatchingDeclarations(group, parameters).Where(d => !IsExtension(d)))
                .Distinct().ToList()
            : MatchingDeclarations(group, parameters).ToList();

        return matching.Count switch
        {
            0 => null,
            1 => new CallTarget(LinkOutcome.Yes, BySymbol: false, matching, IsExtension(matching[0])),
            _ => new CallTarget(LinkOutcome.No(LinkReason.AmbiguousDeclarations), BySymbol: false, matching, false),
        };
    }

    /// <summary>
    /// The one value of the delegate variable <paramref name="name"/> when it is read: the initializer of
    /// its declaration — a lambda, an anonymous method or a method group — of a local that nothing writes
    /// after its declaration in the body that declares it. <see langword="null"/> otherwise.
    /// </summary>
    /// <param name="name">The identifier of the variable at the registration.</param>
    /// <param name="local">The bound local, if any; without it the declaration is found by name in the enclosing bodies.</param>
    public ExpressionSyntax? SingleValue(IdentifierNameSyntax name, ILocalSymbol? local) =>
        SingleValueOf(local != null
            ? local.DeclaringSyntaxReferences.Select(r => r.GetSyntax()).OfType<VariableDeclaratorSyntax>().FirstOrDefault()
            : DeclarationByName(name), local);

    /// <summary>The one value of the delegate variable <paramref name="declarator"/> declares, as <see cref="SingleValue"/> gives it.</summary>
    public ExpressionSyntax? SingleValueOf(VariableDeclaratorSyntax? declarator, ILocalSymbol? local)
    {
        if (declarator?.Initializer?.Value is not { } initializer)
            return null;

        var value = ObjectView.Strip(initializer);
        if (value is not (AnonymousFunctionExpressionSyntax or IdentifierNameSyntax or MemberAccessExpressionSyntax))
            return null;

        var body = DeclaringBody(declarator);
        var model = local != null && _compilation.ContainsSyntaxTree(body.SyntaxTree) ? _compilation.GetSemanticModel(body.SyntaxTree) : null;
        var written = body.DescendantNodes().OfType<IdentifierNameSyntax>()
            .Where(id => id.Identifier.Text == declarator.Identifier.Text && IsWrite(id))
            .Any(id => model == null || SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(id).Symbol, local));
        var aliased = body.DescendantNodes().OfType<RefExpressionSyntax>()
            .Any(r => r.Expression is IdentifierNameSyntax id && id.Identifier.Text == declarator.Identifier.Text);
        return written || aliased ? null : value;
    }

    /// <summary>The declaration of the local named by <paramref name="name"/> in the bodies that enclose it, nearest first.</summary>
    private static VariableDeclaratorSyntax? DeclarationByName(IdentifierNameSyntax name)
    {
        for (SyntaxNode? scope = name.Parent; scope != null; scope = scope.Parent)
        {
            if (scope is not (BlockSyntax or CompilationUnitSyntax or SwitchSectionSyntax))
                continue;
            var declarator = scope.DescendantNodes(n => n == scope || n is not (BlockSyntax or AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or BaseTypeDeclarationSyntax))
                .OfType<VariableDeclaratorSyntax>()
                .FirstOrDefault(v => v.Identifier.Text == name.Identifier.Text && v.SpanStart < name.SpanStart);
            if (declarator != null)
                return declarator;
        }
        return null;
    }

    /// <summary>The body a local is declared in: its method, accessor, local function, lambda or the compilation unit.</summary>
    private static SyntaxNode DeclaringBody(SyntaxNode declarator)
    {
        for (var node = declarator.Parent; node != null; node = node.Parent)
        {
            if (node is BaseMethodDeclarationSyntax or AccessorDeclarationSyntax or LocalFunctionStatementSyntax
                or AnonymousFunctionExpressionSyntax or CompilationUnitSyntax)
                return node;
        }
        return declarator.SyntaxTree.GetRoot();
    }

    /// <summary>Whether <paramref name="name"/> stands where a value is stored into it or a reference to it is taken.</summary>
    private static bool IsWrite(IdentifierNameSyntax name) => name.Parent switch
    {
        AssignmentExpressionSyntax assignment => assignment.Left == name,
        ArgumentSyntax argument => !argument.RefKindKeyword.IsKind(SyntaxKind.None) && !argument.RefKindKeyword.IsKind(SyntaxKind.InKeyword),
        RefExpressionSyntax => true,
        PrefixUnaryExpressionSyntax or PostfixUnaryExpressionSyntax => true,
        _ => false,
    };

    // =========================================================================
    // UseStartup
    // =========================================================================

    /// <summary>
    /// The decision on <c>UseStartup&lt;T&gt;()</c> / <c>UseStartup(typeof(T))</c> with <c>T</c> of the
    /// project: <c>T.ConfigureServices</c> runs only when <c>T</c> has no <c>Configure{Environment}Services</c>;
    /// with one, the host chooses by the environment and none runs. <see langword="null"/> when <c>T</c> is
    /// not a type of the project, or the call names no type.
    /// </summary>
    public StartupTarget? OfStartup(InvocationExpressionSyntax invocation, IMethodSymbol? symbol)
    {
        var typeSyntax = StartupType(invocation);
        var type = symbol is { TypeArguments: [INamedTypeSymbol argument] } ? argument
            : typeSyntax != null && _compilation.ContainsSyntaxTree(typeSyntax.SyntaxTree)
                ? _compilation.GetSemanticModel(typeSyntax.SyntaxTree).GetTypeInfo(typeSyntax).Type as INamedTypeSymbol
                : null;

        IReadOnlyList<MethodDeclarationSyntax> methods;
        if (type is { TypeKind: not TypeKind.Error } && ConfigurationSurface.IsDeclaredInSource(type))
        {
            methods = type.GetMembers().OfType<IMethodSymbol>()
                .SelectMany(m => m.DeclaringSyntaxReferences.Select(r => r.GetSyntax()))
                .OfType<MethodDeclarationSyntax>().ToList();
        }
        else if (typeSyntax != null && TypeDeclarationsNamed(TypeSyntaxHelper.GetUnqualifiedTypeName(typeSyntax)) is [var declaration])
        {
            methods = declaration.Members.OfType<MethodDeclarationSyntax>().ToList();
        }
        else
        {
            return null;
        }

        var environment = methods
            .Select(m => m.Identifier.Text)
            .Where(n => n.Length > "ConfigureServices".Length && n.StartsWith("Configure", StringComparison.Ordinal)
                        && n.EndsWith("Services", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (environment.Count > 0)
            return new StartupTarget(LinkOutcome.No(LinkReason.StartupEnvironmentMethods, ["ConfigureServices", .. environment]), null);

        var configureServices = methods.FirstOrDefault(m => m.Identifier.Text == "ConfigureServices" && HasBody(m));
        return new StartupTarget(LinkOutcome.Yes, configureServices);
    }

    /// <summary>Whether <c>UseStartup</c> names its type by a string: <c>UseStartup("assembly")</c>, not walked.</summary>
    public static bool IsStartupByName(InvocationExpressionSyntax invocation, IMethodSymbol? symbol) =>
        StartupType(invocation) == null
        && (symbol?.Parameters.Any(p => p.Type.SpecialType == SpecialType.System_String) == true
            || symbol == null && invocation.ArgumentList.Arguments is [{ Expression: LiteralExpressionSyntax or InterpolatedStringExpressionSyntax or IdentifierNameSyntax or MemberAccessExpressionSyntax }]
               && invocation.ArgumentList.Arguments[0].Expression is not TypeOfExpressionSyntax);

    private static TypeSyntax? StartupType(InvocationExpressionSyntax invocation)
    {
        var name = invocation.Expression switch
        {
            MemberAccessExpressionSyntax member => member.Name,
            MemberBindingExpressionSyntax binding => binding.Name,
            SimpleNameSyntax simple => simple,
            _ => null,
        };
        if (name is GenericNameSyntax { TypeArgumentList.Arguments: [var argument] })
            return argument;
        return invocation.ArgumentList.Arguments is [{ Expression: TypeOfExpressionSyntax typeOf }] ? typeOf.Type : null;
    }

    private IReadOnlyList<TypeDeclarationSyntax> TypeDeclarationsNamed(string name) =>
        _compilation.SyntaxTrees
            .SelectMany(t => t.GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>())
            .Where(t => t.Identifier.Text == name)
            .ToList();

    // =========================================================================
    // The target assembly
    // =========================================================================

    private TargetMethods TargetMethodsOfAssembly()
    {
        _targetMethods ??= new Lazy<TargetMethods>(() => TargetMethods.Read(_targetAssemblyPath));
        return _targetMethods.Value;
    }

    /// <summary>The methods the target assembly declares, by the simple name of their type.</summary>
    /// <summary>A method the target assembly declares: its type, its parameters, whether it is an extension.</summary>
    private sealed record TargetMethod(string Type, int Parameters, int Optional, bool IsExtension)
    {
        /// <summary>Whether a call with <paramref name="arguments"/> arguments fits it.</summary>
        public bool Accepts(int arguments) => arguments <= Parameters && arguments >= Parameters - Optional;
    }

    /// <summary>The methods the target assembly declares, by name.</summary>
    private sealed class TargetMethods
    {
        private readonly Dictionary<string, List<TargetMethod>> _byName = new(StringComparer.Ordinal);

        public IReadOnlyList<TargetMethod> Find(string name) => _byName.TryGetValue(name, out var methods) ? methods : [];

        public static TargetMethods Read(string? path)
        {
            var methods = new TargetMethods();
            if (path == null || !File.Exists(path))
                return methods;
            try
            {
                using var stream = File.OpenRead(path);
                using var pe = new PEReader(stream);
                if (!pe.HasMetadata)
                    return methods;
                var reader = pe.GetMetadataReader();
                foreach (var typeHandle in reader.TypeDefinitions)
                {
                    var type = reader.GetTypeDefinition(typeHandle);
                    var typeName = reader.GetString(type.Name);
                    var tick = typeName.IndexOf('`');
                    if (tick >= 0)
                        typeName = typeName[..tick];
                    foreach (var methodHandle in type.GetMethods())
                    {
                        var definition = reader.GetMethodDefinition(methodHandle);
                        var name = reader.GetString(definition.Name);
                        var signature = reader.GetBlobReader(definition.Signature);
                        var header = signature.ReadSignatureHeader();
                        if (header.IsGeneric)
                            signature.ReadCompressedInteger();
                        var count = signature.ReadCompressedInteger();
                        var optional = definition.GetParameters()
                            .Select(reader.GetParameter)
                            .Count(p => p.SequenceNumber > 0 && (p.Attributes & System.Reflection.ParameterAttributes.Optional) != 0);
                        var extension = definition.GetCustomAttributes().Any(a => IsExtensionAttribute(reader, reader.GetCustomAttribute(a)));
                        if (!methods._byName.TryGetValue(name, out var list))
                            methods._byName[name] = list = [];
                        list.Add(new TargetMethod(typeName, count, optional, extension));
                    }
                }
            }
            catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                // An unreadable target gives no method: no call is said to lead outside the compilation.
            }

            return methods;
        }

        private static bool IsExtensionAttribute(MetadataReader reader, CustomAttribute attribute)
        {
            var parent = attribute.Constructor.Kind switch
            {
                HandleKind.MemberReference => reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent,
                HandleKind.MethodDefinition => reader.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).GetDeclaringType(),
                _ => default(EntityHandle),
            };
            return parent.Kind switch
            {
                HandleKind.TypeReference => reader.GetString(reader.GetTypeReference((TypeReferenceHandle)parent).Name) == "ExtensionAttribute",
                HandleKind.TypeDefinition => reader.GetString(reader.GetTypeDefinition((TypeDefinitionHandle)parent).Name) == "ExtensionAttribute",
                _ => false,
            };
        }
    }
}
