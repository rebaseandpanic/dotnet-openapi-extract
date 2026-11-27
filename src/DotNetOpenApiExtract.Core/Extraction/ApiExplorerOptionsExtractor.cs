using DotNetOpenApiExtract.Core.Diagnostics;
using DotNetOpenApiExtract.Core.SourceAnalysis;
using DotNetOpenApiExtract.Core.SourceAnalysis.Configuration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DotNetOpenApiExtract.Core.Extraction;

/// <summary>
/// The <c>Asp.Versioning</c> API explorer options the application's source sets:
/// <c>SubstituteApiVersionInUrl</c> and <c>SubstitutionFormat</c>.
/// </summary>
public sealed class ApiExplorerOptionsExtractionResult
{
    /// <summary>
    /// The value of <c>SubstituteApiVersionInUrl</c>: <see langword="null"/> when the code the tool reads
    /// does not set it, or sets it to a value that is not a constant (reported).
    /// </summary>
    public bool? SubstituteApiVersionInUrl { get; init; }

    /// <summary>
    /// The value of <c>SubstitutionFormat</c>: <see langword="null"/> when the code the tool reads does
    /// not set it, or sets it to a value that is not a constant (reported).
    /// </summary>
    public string? SubstitutionFormat { get; init; }

    /// <summary>
    /// Whether a setting was given a value that is not a constant: the tool does not know it, and the
    /// option that sets it explicitly should be used instead.
    /// </summary>
    public bool HasUnreadableValue { get; init; }

    /// <summary>Where <see cref="SubstituteApiVersionInUrl"/> is set (<c>file:line</c>), or <see langword="null"/>.</summary>
    public string? SubstituteApiVersionInUrlLocation { get; init; }

    internal static readonly ApiExplorerOptionsExtractionResult Empty = new();
}

/// <summary>
/// Reads the <c>Asp.Versioning</c> API explorer options the configuration of the application sets, from
/// the one trace of the configuration (<see cref="SourceAnalysisContext"/>): the entry point, the methods
/// of the project it calls, a startup type and the options classes it registers.
/// </summary>
/// <remarks>
/// <para>
/// The settings are the assignments <c>o.SubstituteApiVersionInUrl = …</c> and <c>o.SubstitutionFormat = …</c>
/// on the options a registration hands to its code: <c>AddApiExplorer(o =&gt; …)</c>,
/// <c>Configure&lt;ApiExplorerOptions&gt;</c>, <c>PostConfigure&lt;ApiExplorerOptions&gt;</c>, their <c>…All</c>
/// forms and an options class registered for them. They apply in the order the options run them — every
/// <c>Configure</c> in execution order, then every <c>PostConfigure</c> — and the last applied assignment wins.
/// </para>
/// <para>
/// An assignment the trace does not apply (it runs under a condition, its link is not proved, the options
/// are read while the configuration still runs) leaves the setting unknown until the next applied one;
/// the warning of such an assignment comes from the emitter of the configuration
/// (<c>api-version.setting-conditional</c>, <c>api-version.setting-not-static</c>). An assignment proved to
/// configure other options (another name, another collection) does not take part. An applied value must be
/// a constant (a literal or a <c>const</c>); otherwise it is reported here with its <c>file:line</c>
/// (<c>api-version.setting-not-static</c>) and the setting is unknown from there. An unknown setting is
/// filled by the CLI option, else by its default.
/// </para>
/// </remarks>
public static class ApiExplorerOptionsExtractor
{
    private const string SubstituteName = "SubstituteApiVersionInUrl";
    private const string FormatName = "SubstitutionFormat";

    /// <summary>
    /// Reads the API explorer options the configuration of <paramref name="context"/> applies; warnings go
    /// to <paramref name="onDiagnostic"/> (or to <c>Console.Error</c> when it is <see langword="null"/>).
    /// </summary>
    public static ApiExplorerOptionsExtractionResult Extract(
        SourceAnalysisContext context, Action<ExtractionDiagnostic>? onDiagnostic)
    {
        if (!context.IsAvailable || context.EntryPointNode is null)
            return ApiExplorerOptionsExtractionResult.Empty;

        var compilation = context.CompilationResult!.Compilation;
        bool? substitute = null;
        string? substituteLocation = null;
        string? format = null;
        var unreadable = false;

        foreach (var traced in context.Trace.InApplicationOrder(byLastRun: true, OptionsKind.ApiExplorer))
        {
            // A registration the trace does not apply and whose writes are not seen (a delegate the tool does
            // not read, a section binding) may set either field (ПР-6): both are unknown from here.
            if (traced is { Action.Kind: ActionKind.Registration, Verdict.Kind: VerdictKind.NotApplied })
            {
                unreadable = true;
                substitute = null;
                substituteLocation = null;
                format = null;
                continue;
            }

            if (traced.Action is not { Kind: ActionKind.FieldWrite, Field: SubstituteName or FormatName, Node: AssignmentExpressionSyntax assignment } action)
                continue;

            switch (traced.Verdict.Kind)
            {
                case VerdictKind.Foreign:
                    continue;

                case VerdictKind.NotApplied:
                    // Whether and when it runs is not known: the setting is unknown until the next applied one.
                    // Its warning is the emitter's.
                    unreadable = true;
                    if (action.Field == SubstituteName)
                    {
                        substitute = null;
                        substituteLocation = null;
                    }
                    else
                    {
                        format = null;
                    }
                    continue;
            }

            var where = SourceLocations.Of(assignment, context);
            // A parameter of a helper is the argument of its call on the path of this write.
            var value = ArgumentValues.Resolve(assignment.Right, traced.CallPath);
            if (action.Field == SubstituteName)
            {
                substitute = BoolConstant(value, compilation);
                substituteLocation = substitute == null ? null : where;
                if (substitute == null)
                {
                    unreadable = true;
                    NotConstant(onDiagnostic, where, SubstituteName, "--substitute-api-version-in-url");
                }
                continue;
            }

            format = InvocationMatcher.GetStringValue(value, compilation);
            if (format == null)
            {
                unreadable = true;
                NotConstant(onDiagnostic, where, FormatName, "--api-version-format");
            }
        }

        return new ApiExplorerOptionsExtractionResult
        {
            SubstituteApiVersionInUrl         = substitute,
            SubstitutionFormat                = format,
            HasUnreadableValue                = unreadable,
            SubstituteApiVersionInUrlLocation = substituteLocation,
        };
    }

    private static void NotConstant(Action<ExtractionDiagnostic>? onDiagnostic, string where, string setting, string flag) =>
        DiagnosticBag.Deliver(onDiagnostic, new ExtractionDiagnostic
        {
            Code           = ExtractionDiagnosticCodes.ApiVersionSettingNotStatic,
            Message        = $"{where}: ApiExplorerOptions.{setting} is set to a value that is not a constant; " +
                             $"the tool does not run the code and leaves it unknown. Set it with {flag}.",
            SourceLocation = where,
            Feature        = "paths",
            Subjects       = [setting],
        });

    private static bool? BoolConstant(ExpressionSyntax expression, CSharpCompilation compilation)
    {
        if (expression is LiteralExpressionSyntax literal)
        {
            if (literal.IsKind(SyntaxKind.TrueLiteralExpression)) return true;
            if (literal.IsKind(SyntaxKind.FalseLiteralExpression)) return false;
        }

        try
        {
            var constant = compilation.GetSemanticModel(expression.SyntaxTree).GetConstantValue(expression);
            return constant is { HasValue: true, Value: bool value } ? value : null;
        }
        catch (ArgumentException)
        {
            // The expression's tree is not part of the compilation.
            return null;
        }
    }
}
