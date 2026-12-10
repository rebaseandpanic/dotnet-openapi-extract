using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Linq;
using DotNetOpenApiExtract.Core.SourceAnalysis.Configuration;

namespace DotNetOpenApiExtract.Core.SourceAnalysis;

/// <summary>
/// Carries the results of Roslyn source analysis for a single assembly.
/// Created during <c>OpenApiDocumentBuilder.Build</c> and made available to
/// future analysis passes within the same build operation.
/// </summary>
/// <remarks>
/// All properties are <see langword="null"/> when source analysis was skipped
/// (e.g. no source root found or Roslyn compilation failed). Consumer code must
/// null-check before use.
/// </remarks>
public sealed class SourceAnalysisContext
{
    /// <summary>
    /// The compiled Roslyn result, or <see langword="null"/> if compilation was not
    /// performed or failed.
    /// </summary>
    public SourceCompilationResult? CompilationResult { get; }

    /// <summary>
    /// The entry-point syntax node, or <see langword="null"/> if it could not be found.
    /// This is either a <see cref="MethodDeclarationSyntax"/> (conventional Main)
    /// or a <see cref="CompilationUnitSyntax"/> (top-level statements).
    /// </summary>
    public SyntaxNode? EntryPointNode { get; }

    /// <summary>
    /// Whether source analysis was successfully performed (i.e. compilation result is available).
    /// </summary>
    public bool IsAvailable => CompilationResult != null;

    /// <summary>
    /// What the build of the assembly recorded about its sources: the match state of the PDB, the
    /// compiled and changed files, the preprocessor symbols. <see langword="null"/> when source analysis
    /// was skipped or the context was created without one.
    /// </summary>
    internal BuildRecord? BuildRecord { get; }

    /// <summary>
    /// The match state of the PDB to the source root; <see langword="null"/> without a
    /// <see cref="BuildRecord"/>.
    /// </summary>
    internal CompiledFilesState? CompiledFilesState => BuildRecord?.State;

    /// <summary>
    /// Whether the compilation has every input configuration binding needs;
    /// <see cref="BindingStatus.NotBound"/> without a compilation.
    /// </summary>
    internal BindingStatus Binding => CompilationResult?.Binding ?? BindingStatus.NotBound;

    /// <summary>
    /// Whether the configuration may be read from the sources. <see langword="false"/> when the PDB matches
    /// several sets of files and the content does not decide: no entry point is read, and no check scans
    /// the source trees for configuration.
    /// </summary>
    internal bool IsConfigurationReadable { get; }

    /// <summary>
    /// The path of the target assembly the sources were compiled for: what tells a call into a body the
    /// compilation does not hold (ПР-2). <see langword="null"/> when not known.
    /// </summary>
    internal string? TargetAssemblyPath { get; }

    private ILookup<string, InvocationExpressionSyntax>? _invocationIndex;
    private readonly Lazy<ConfigurationTrace> _trace;

    /// <summary>
    /// The configuration the walk from the entry point reached, built on first use and once per context:
    /// every consumer of the configuration reads this one trace. Empty when the configuration is not read.
    /// </summary>
    internal ConfigurationTrace Trace => _trace.Value;

    private readonly Lazy<InactiveBranchScan> _inactiveBranches;

    /// <summary>
    /// The configuration the build left out by its preprocessor symbols (US-7), scanned on first use and
    /// once per context: the warnings of US-7 and the check of US-8 read this one scan.
    /// </summary>
    internal InactiveBranchScan InactiveBranches => _inactiveBranches.Value;

    /// <summary>
    /// Lazy-built lookup of all invocations under <see cref="EntryPointNode"/>,
    /// keyed by simple method name. Shared across extractors to avoid repeated
    /// tree traversal.
    /// </summary>
    public ILookup<string, InvocationExpressionSyntax> InvocationsByName
    {
        get
        {
            if (_invocationIndex != null) return _invocationIndex;
            if (EntryPointNode == null)
            {
                _invocationIndex = Enumerable.Empty<InvocationExpressionSyntax>()
                    .ToLookup(_ => string.Empty);
                return _invocationIndex;
            }

            _invocationIndex = EntryPointNode.DescendantNodes()
                .OfType<InvocationExpressionSyntax>()
                .ToLookup(
                    inv => InvocationMatcher.GetSimpleMethodName(inv.Expression) ?? string.Empty,
                    StringComparer.Ordinal);
            return _invocationIndex;
        }
    }

    /// <summary>
    /// Creates a context with successful analysis results.
    /// </summary>
    internal SourceAnalysisContext(
        SourceCompilationResult compilationResult,
        SyntaxNode? entryPointNode)
        : this(compilationResult, entryPointNode, buildRecord: null, configurationReadable: true)
    {
    }

    /// <summary>
    /// Creates a context of an extraction: the compilation of the build record's files, the entry point,
    /// the record, and whether the configuration may be read.
    /// </summary>
    internal SourceAnalysisContext(
        SourceCompilationResult compilationResult,
        SyntaxNode? entryPointNode,
        BuildRecord? buildRecord,
        bool configurationReadable,
        string? targetAssemblyPath = null)
    {
        TargetAssemblyPath = targetAssemblyPath;
        CompilationResult = compilationResult;
        EntryPointNode = entryPointNode;
        BuildRecord = buildRecord;
        IsConfigurationReadable = configurationReadable;
        _trace = new Lazy<ConfigurationTrace>(() => ConfigurationWalker.Walk(this), LazyThreadSafetyMode.ExecutionAndPublication);
        _inactiveBranches = new Lazy<InactiveBranchScan>(() => InactiveBranchScanner.Scan(this), LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>
    /// Creates an empty context representing skipped or failed analysis.
    /// </summary>
    internal SourceAnalysisContext()
    {
        CompilationResult = null;
        EntryPointNode = null;
        BuildRecord = null;
        IsConfigurationReadable = false;
        _trace = new Lazy<ConfigurationTrace>(() => ConfigurationTrace.Empty);
        _inactiveBranches = new Lazy<InactiveBranchScan>(() => InactiveBranchScan.None);
    }

    /// <summary>
    /// The empty/unavailable context singleton used when source analysis is not possible.
    /// </summary>
    internal static readonly SourceAnalysisContext Empty = new();
}
