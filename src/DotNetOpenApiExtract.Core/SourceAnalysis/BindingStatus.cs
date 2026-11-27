using System.Globalization;
using System.Text.RegularExpressions;
using DotNetOpenApiExtract.Core.Loading;
using Microsoft.CodeAnalysis;

namespace DotNetOpenApiExtract.Core.SourceAnalysis;

/// <summary>Why an input of configuration binding is not in the source compilation.</summary>
internal enum BindingInputKind
{
    /// <summary>A configuration assembly the target references has no file in its directory.</summary>
    MissingAssembly,

    /// <summary>A configuration assembly the target references has a file that cannot be read.</summary>
    UnreadableAssembly,

    /// <summary>The ASP.NET Core shared framework is not installed.</summary>
    MissingSharedFramework,

    /// <summary>The implicit <c>using</c> file is a document of the PDB but is not on disk.</summary>
    ImplicitUsingsFileMissing,

    /// <summary>A resolved reference could not be read when the compilation was created; it was left out.</summary>
    ReferenceNotRead,

    /// <summary>The compilation with the resolved references could not be created.</summary>
    CompilationNotBuilt,
}

/// <summary>An input of configuration binding that the source compilation lacks.</summary>
/// <param name="Name">How the input is reported: an assembly name, a file name, or a fixed name of the kind.</param>
/// <param name="Kind">Why the input is lacking.</param>
internal sealed record BindingInput(string Name, BindingInputKind Kind);

/// <summary>
/// A compiler error of the binding class: a type, namespace or member is not found, or a type is defined
/// in an assembly without a reference. It becomes an input of <see cref="BindingStatus"/> only when its
/// location is on a configuration node or on the receiver chain of one; that attribution is made by the
/// configuration walk, not here.
/// </summary>
/// <param name="Code">The compiler error code, e.g. <c>CS0246</c>.</param>
/// <param name="Location">Where the error is reported.</param>
/// <param name="InputName">
/// The input the error names: the assembly of a <c>CS0012</c>, otherwise the type, namespace or member
/// name that is not found.
/// </param>
internal sealed record BindingError(string Code, Location Location, string InputName);

/// <summary>
/// Whether the source compilation has every input configuration binding needs: the established input
/// failures, and the compiler errors of the binding class for the walk to attribute.
/// </summary>
/// <remarks>
/// The status does not decide whether a step of the configuration walk is proved. It only gives the
/// reason "binding" to a step that neither a symbol nor the syntax proved.
/// </remarks>
internal sealed class BindingStatus
{
    /// <summary>
    /// The compiler errors of the binding class, the one definition: not found type, namespace or member
    /// (<c>CS0234</c>, <c>CS0246</c>, <c>CS0103</c>, <c>CS0117</c>, <c>CS1061</c>), and a type defined in
    /// an assembly without a reference (<c>CS0012</c>). Other compiler errors are not inputs.
    /// </summary>
    internal static readonly IReadOnlySet<string> BindingErrorCodes =
        new HashSet<string>(StringComparer.Ordinal) { "CS0012", "CS0234", "CS0246", "CS0103", "CS0117", "CS1061" };

    /// <summary>The name a compilation that could not be built with the full reference set is reported under.</summary>
    internal const string FullCompilationName = "full-compilation";

    /// <summary>The file name suffix of the implicit <c>using</c> file the SDK generates.</summary>
    private const string GlobalUsingsSuffix = ".GlobalUsings.g.cs";

    private static readonly Regex ReferencedAssembly = new(@"reference to assembly '(?<name>[^',]+)", RegexOptions.CultureInvariant);

    private readonly Lazy<IReadOnlyList<BindingError>> _errors;

    private BindingStatus(IReadOnlyList<BindingInput> inputs, Func<IReadOnlyList<BindingError>> errors)
    {
        Inputs = inputs;
        _errors = new Lazy<IReadOnlyList<BindingError>>(errors, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>A compilation that does not bind configuration: no inputs, no errors to attribute.</summary>
    internal static BindingStatus NotBound { get; } = new([], static () => []);

    /// <summary>The input failures established before the walk, in a fixed order; empty when every input is present.</summary>
    public IReadOnlyList<BindingInput> Inputs { get; }

    /// <summary>Whether an input failure is established before the walk.</summary>
    public bool HasInputFailure => Inputs.Count > 0;

    /// <summary>
    /// The compiler errors of the binding class in the compilation, in source order; computed on first
    /// use, once.
    /// </summary>
    public IReadOnlyList<BindingError> BindingErrors => _errors.Value;

    /// <summary>
    /// The status of a compilation of <paramref name="record"/>'s files against <paramref name="resolution"/>:
    /// the inputs of the resolution, a missing implicit <c>using</c> file of a build that uses one, a
    /// resolved reference that could not be read (<paramref name="unreadReferences"/>, by assembly name), a
    /// compilation not created with the resolved references, and the binding
    /// errors of <paramref name="compilation"/>.
    /// </summary>
    internal static BindingStatus Of(
        AssemblyResolution resolution,
        BuildRecord record,
        IReadOnlyList<string> unreadReferences,
        bool fullCompilationBuilt,
        Compilation compilation)
    {
        var inputs = new List<BindingInput>();
        foreach (var input in resolution.MissingInputs)
        {
            inputs.Add(new BindingInput(input.Name, input switch
            {
                { Name: AssemblyResolution.AspNetCoreSharedFrameworkName } => BindingInputKind.MissingSharedFramework,
                { Problem: ResolutionInputProblem.Unreadable } => BindingInputKind.UnreadableAssembly,
                _ => BindingInputKind.MissingAssembly,
            }));
        }

        // Only an established lack counts: the implicit using file of a build that uses one is a document
        // of its PDB but absent on disk. Files unknown without a confirmed PDB are a matter of
        // source.compiled-files-unconfirmed, not of binding.
        foreach (var missing in record.MissingGeneratedFiles)
        {
            if (missing.EndsWith(GlobalUsingsSuffix, StringComparison.OrdinalIgnoreCase))
                inputs.Add(new BindingInput(Path.GetFileName(missing), BindingInputKind.ImplicitUsingsFileMissing));
        }

        foreach (var reference in unreadReferences)
            inputs.Add(new BindingInput(reference, BindingInputKind.ReferenceNotRead));

        if (!fullCompilationBuilt)
            inputs.Add(new BindingInput(FullCompilationName, BindingInputKind.CompilationNotBuilt));

        return new BindingStatus(inputs, () => ReadBindingErrors(compilation));
    }

    private static IReadOnlyList<BindingError> ReadBindingErrors(Compilation compilation)
    {
        var errors = new List<BindingError>();
        foreach (var diagnostic in compilation.GetDiagnostics())
        {
            if (diagnostic.Severity != DiagnosticSeverity.Error || !BindingErrorCodes.Contains(diagnostic.Id))
                continue;
            if (!diagnostic.Location.IsInSource)
                continue;
            errors.Add(new BindingError(diagnostic.Id, diagnostic.Location, InputName(diagnostic)));
        }

        errors.Sort(static (a, b) =>
        {
            var byFile = string.CompareOrdinal(a.Location.SourceTree?.FilePath, b.Location.SourceTree?.FilePath);
            return byFile != 0 ? byFile : a.Location.SourceSpan.Start.CompareTo(b.Location.SourceSpan.Start);
        });
        return errors;
    }

    /// <summary>
    /// The input a binding error names: for <c>CS0012</c> the simple name of the assembly the compiler asks
    /// to reference, otherwise the name at the error's location — the type, namespace or member not found.
    /// </summary>
    private static string InputName(Diagnostic diagnostic)
    {
        if (diagnostic.Id == "CS0012"
            && ReferencedAssembly.Match(diagnostic.GetMessage(CultureInfo.InvariantCulture)) is { Success: true } match)
            return match.Groups["name"].Value;

        var tree = diagnostic.Location.SourceTree;
        return tree == null ? string.Empty : tree.GetText().ToString(diagnostic.Location.SourceSpan);
    }
}
