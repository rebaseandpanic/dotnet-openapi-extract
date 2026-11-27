using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using DotNetOpenApiExtract.Core.Diagnostics;
using DotNetOpenApiExtract.Core.Tests.Harness;

namespace DotNetOpenApiExtract.Core.Tests.SourceAnalysis.Configuration;

/// <summary>Builds fixtures of the configuration corpus and picks the warnings of the walk out of the result.</summary>
internal static class WalkHarness
{
    /// <summary>The diagnostics of building <paramref name="assemblyPath"/> with <paramref name="sourceRoot"/> (auto-detected when null).</summary>
    public static IReadOnlyList<ExtractionDiagnostic> Build(string assemblyPath, string? sourceRoot = null) =>
        ConfigFormsBuild.Build(assemblyPath, sourceRoot).Diagnostics;

    /// <summary>
    /// The diagnostics of building the fixture with its <c>Program.cs</c> replaced by <paramref name="program"/>
    /// in a copy of its project directory with <c>obj/</c>: the PDB confirms the compiled files, Program.cs
    /// changed after the build, every input of binding is there.
    /// </summary>
    public static IReadOnlyList<ExtractionDiagnostic> BuildWithProgram(string assemblyPath, string program, params (string RelativePath, string Text)[] others) =>
        BuildWithProgram(assemblyPath, program, withObj: true, others);

    /// <summary>
    /// <see cref="BuildWithProgram(string, string, ValueTuple{string, string}[])"/>; without <c>obj/</c>
    /// (<paramref name="withObj"/> false) the implicit usings are missing and the calls on framework types
    /// do not bind: the path of degradation.
    /// </summary>
    public static IReadOnlyList<ExtractionDiagnostic> BuildWithProgram(string assemblyPath, string program, bool withObj, params (string RelativePath, string Text)[] others)
    {
        using var root = BuildOutputVariants.SourceRootCopy(assemblyPath, withObj);
        File.WriteAllText(Path.Combine(root.Path, "Program.cs"), program);
        foreach (var (relativePath, text) in others)
            File.WriteAllText(Path.Combine(root.Path, relativePath), text);
        return Build(assemblyPath, root.Path);
    }

    /// <summary>The <c>document.configuration-not-applied</c> warnings.</summary>
    public static List<ExtractionDiagnostic> NotApplied(this IEnumerable<ExtractionDiagnostic> diagnostics) =>
        diagnostics.Where(d => d.Code == ExtractionDiagnosticCodes.DocumentConfigurationNotApplied).ToList();

    /// <summary>The <c>source.references-incomplete</c> warnings.</summary>
    public static List<ExtractionDiagnostic> ReferencesIncomplete(this IEnumerable<ExtractionDiagnostic> diagnostics) =>
        diagnostics.Where(d => d.Code == ExtractionDiagnosticCodes.SourceReferencesIncomplete).ToList();

    /// <summary>The not-applied warnings at <paramref name="location"/> (<c>file:line</c>).</summary>
    public static List<ExtractionDiagnostic> At(this IEnumerable<ExtractionDiagnostic> diagnostics, string location) =>
        diagnostics.Where(d => d.SourceLocation == location).ToList();

    /// <summary><c>Program.cs:N</c> of the line of <paramref name="program"/> that holds <paramref name="marker"/>.</summary>
    public static string ProgramLine(string program, string marker)
    {
        var lines = program.Replace("\r\n", "\n").Split('\n');
        var index = Array.FindIndex(lines, l => l.Contains(marker, StringComparison.Ordinal));
        if (index < 0)
            throw new ArgumentException($"No line holds '{marker}'.", nameof(marker));
        return $"Program.cs:{index + 1}";
    }

    /// <summary>Whether the assembly at <paramref name="assemblyPath"/> references the assembly <paramref name="name"/> in its metadata.</summary>
    public static bool References(string assemblyPath, string name)
    {
        using var stream = File.OpenRead(assemblyPath);
        using var pe = new PEReader(stream);
        var reader = pe.GetMetadataReader();
        return reader.AssemblyReferences.Any(h => reader.GetString(reader.GetAssemblyReference(h).Name) == name);
    }

    /// <summary>The usings and the builder every Program.cs of the tests starts with.</summary>
    public const string ProgramHeader = """
        using Microsoft.OpenApi;
        using Swashbuckle.AspNetCore.SwaggerGen;
        using ConditionalFormsApi;

        var builder = WebApplication.CreateBuilder(args);
        var flag = builder.Environment.IsDevelopment();

        """;

    /// <summary>A scheme factory the Program.cs of the tests declare at their end.</summary>
    public const string SchemeFactory = """

        static OpenApiSecurityScheme Scheme(string header) =>
            new() { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = header };
        """;
}
