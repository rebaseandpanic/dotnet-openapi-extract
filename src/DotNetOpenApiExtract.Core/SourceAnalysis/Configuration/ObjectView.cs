using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DotNetOpenApiExtract.Core.SourceAnalysis.Configuration;

/// <summary>Which version of the value of an object a <see cref="ObjectView"/> gives.</summary>
internal enum ObjectViewVersion
{
    /// <summary>The expression written at the call: the object as its initializer creates it.</summary>
    Initializer,
}

/// <summary>
/// The value of an object a configuration action receives, as its readers parse it. This version is the
/// expression written at the call, without parentheses and casts — the object creation with its
/// initializer, a literal, a variable — exactly what the readers of the entry point parse today.
/// </summary>
/// <param name="Expression">The argument expression without parentheses and casts.</param>
/// <param name="Version">The version of the value.</param>
internal sealed record ObjectView(ExpressionSyntax Expression, ObjectViewVersion Version)
{
    /// <summary>The view of <paramref name="argument"/> as written.</summary>
    public static ObjectView Of(ExpressionSyntax argument) => new(Strip(argument), ObjectViewVersion.Initializer);

    /// <summary><paramref name="expression"/> without enclosing parentheses and casts.</summary>
    public static ExpressionSyntax Strip(ExpressionSyntax expression)
    {
        while (true)
        {
            switch (expression)
            {
                case ParenthesizedExpressionSyntax paren:
                    expression = paren.Expression;
                    continue;
                case CastExpressionSyntax cast:
                    expression = cast.Expression;
                    continue;
                case BinaryExpressionSyntax { RawKind: (int)Microsoft.CodeAnalysis.CSharp.SyntaxKind.AsExpression } asCast:
                    expression = asCast.Left;
                    continue;
                case PostfixUnaryExpressionSyntax { RawKind: (int)Microsoft.CodeAnalysis.CSharp.SyntaxKind.SuppressNullableWarningExpression } bang:
                    expression = bang.Operand;
                    continue;
                default:
                    return expression;
            }
        }
    }
}
