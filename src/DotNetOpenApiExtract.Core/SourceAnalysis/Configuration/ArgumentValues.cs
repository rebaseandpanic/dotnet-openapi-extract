using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DotNetOpenApiExtract.Core.SourceAnalysis.Configuration;

/// <summary>
/// The value an expression of an action stands for at its place in the trace: a parameter of a method of
/// the project is the argument the call on the path of the action passed to it, at the moment of the call
/// (ПР-7), through every call of the path. A helper called twice with different arguments gives each
/// action the value of its own call.
/// </summary>
internal static class ArgumentValues
{
    /// <summary>
    /// <paramref name="expression"/> as the call path <paramref name="callPath"/> of its action gives it:
    /// a parameter of the enclosing method replaced by the argument of the latest call of the path into that
    /// method (its default value when the call omits it), repeatedly; any other expression as it is.
    /// </summary>
    public static ExpressionSyntax Resolve(ExpressionSyntax expression, IReadOnlyList<SyntaxNode> callPath)
    {
        var current = ObjectView.Strip(expression);
        var end = callPath.Count;
        while (current is IdentifierNameSyntax identifier && ParameterOf(identifier) is { } parameter)
        {
            var index = LatestCallOf(parameter.Method, callPath, end);
            if (index < 0)
                return current;
            var call = (InvocationExpressionSyntax)callPath[index];
            if (ArgumentFor(call, parameter.Method, parameter.Parameter) is not { } argument)
                return current;
            current = ObjectView.Strip(argument);
            end = index;
        }
        return current;
    }

    internal sealed record EnclosingParameter(SyntaxNode Method, ParameterSyntax Parameter);

    /// <summary>
    /// The parameter of a method or a local function <paramref name="identifier"/> names, from the nearest
    /// enclosing declaration that declares it; <see langword="null"/> for a parameter of a lambda (the value
    /// the host hands it) and for anything else.
    /// </summary>
    internal static EnclosingParameter? ParameterOf(IdentifierNameSyntax identifier)
    {
        var name = identifier.Identifier.ValueText;
        // The name of a member (x.Name) or of a named argument is not a reference to a parameter.
        if (identifier.Parent is MemberAccessExpressionSyntax member && member.Name == identifier || identifier.Parent is NameColonSyntax)
            return null;
        for (var node = identifier.Parent; node != null; node = node.Parent)
        {
            switch (node)
            {
                case AnonymousFunctionExpressionSyntax lambda when ParametersOf(lambda).Any(p => p.Identifier.ValueText == name):
                    return null;
                case MethodDeclarationSyntax method when Find(method.ParameterList, name) is { } methodParameter:
                    return new EnclosingParameter(method, methodParameter);
                case LocalFunctionStatementSyntax function when Find(function.ParameterList, name) is { } functionParameter:
                    return new EnclosingParameter(function, functionParameter);
                case BaseTypeDeclarationSyntax:
                    return null;
            }
        }
        return null;
    }

    private static ParameterSyntax? Find(ParameterListSyntax list, string name) =>
        list.Parameters.FirstOrDefault(p => p.Identifier.ValueText == name);

    private static IEnumerable<ParameterSyntax> ParametersOf(AnonymousFunctionExpressionSyntax lambda) => lambda switch
    {
        SimpleLambdaExpressionSyntax simple => [simple.Parameter],
        ParenthesizedLambdaExpressionSyntax parenthesized => parenthesized.ParameterList.Parameters,
        AnonymousMethodExpressionSyntax method => method.ParameterList?.Parameters ?? [],
        _ => [],
    };

    /// <summary>The index of the latest call before <paramref name="end"/> in <paramref name="callPath"/> that calls <paramref name="method"/>, or -1.</summary>
    private static int LatestCallOf(SyntaxNode method, IReadOnlyList<SyntaxNode> callPath, int end)
    {
        var name = method switch
        {
            MethodDeclarationSyntax m => m.Identifier.ValueText,
            LocalFunctionStatementSyntax f => f.Identifier.ValueText,
            _ => null,
        };
        for (var i = end - 1; i >= 0; i--)
        {
            if (callPath[i] is InvocationExpressionSyntax call && ConfigurationSurface.MethodName(call.Expression) == name)
                return i;
        }
        return -1;
    }

    /// <summary>
    /// The expression <paramref name="call"/> passes to <paramref name="parameter"/> of <paramref name="method"/>:
    /// the named argument, the positional one (the receiver of an extension method called on it for its
    /// <c>this</c> parameter), the default value when it is omitted; <see langword="null"/> for <c>params</c>.
    /// </summary>
    internal static ExpressionSyntax? ArgumentFor(InvocationExpressionSyntax call, SyntaxNode method, ParameterSyntax parameter)
    {
        var parameters = method switch
        {
            MethodDeclarationSyntax m => m.ParameterList.Parameters,
            LocalFunctionStatementSyntax f => f.ParameterList.Parameters,
            _ => default,
        };
        var position = parameters.IndexOf(parameter);
        if (position < 0 || parameter.Modifiers.Any(SyntaxKind.ParamsKeyword))
            return null;

        var name = parameter.Identifier.ValueText;
        if (call.ArgumentList.Arguments.FirstOrDefault(a => a.NameColon?.Name.Identifier.ValueText == name) is { } named)
            return named.Expression;

        var extensionOnReceiver = parameters.Count > 0 && parameters[0].Modifiers.Any(SyntaxKind.ThisKeyword)
                                  && call.Expression is MemberAccessExpressionSyntax receiverAccess
                                  && !IsStaticForm(receiverAccess, method);
        if (extensionOnReceiver)
        {
            if (position == 0)
                return ((MemberAccessExpressionSyntax)call.Expression).Expression;
            position--;
        }

        // A positional argument at index i stands for parameter i: a named argument before it is in its own
        // position (C# 7.2), so the index runs over every argument, named ones included.
        var arguments = call.ArgumentList.Arguments;
        if (position < arguments.Count && arguments[position].NameColon == null)
            return arguments[position].Expression;
        return parameter.Default?.Value;
    }

    /// <summary>
    /// Whether an extension method is called in its static form (<c>Extensions.M(x, …)</c>): the receiver
    /// of the call names the class that declares <paramref name="method"/>.
    /// </summary>
    private static bool IsStaticForm(MemberAccessExpressionSyntax access, SyntaxNode method) =>
        method.Parent is BaseTypeDeclarationSyntax type
        && access.Expression switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            MemberAccessExpressionSyntax qualified => qualified.Name.Identifier.ValueText,
            _ => null,
        } == type.Identifier.ValueText;
}
