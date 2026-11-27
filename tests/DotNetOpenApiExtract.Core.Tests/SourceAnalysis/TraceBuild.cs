using System.Text.Json.Nodes;
using DotNetOpenApiExtract.Core.Diagnostics;
using DotNetOpenApiExtract.Core.Tests.Harness;

namespace DotNetOpenApiExtract.Core.Tests.SourceAnalysis;

/// <summary>
/// Builds the documents of the corpus of the configuration read from the trace: a fixture as compiled, a
/// fixture with a Program.cs of the test's own, with and without its PDB, and reads what the document and
/// the warnings say.
/// </summary>
internal static class TraceBuild
{
    /// <summary>The fixture <paramref name="name"/> built with its PDB and its project directory.</summary>
    public static (JsonNode Document, IReadOnlyList<ExtractionDiagnostic> Diagnostics) Fixture(string name) =>
        ConfigFormsBuild.Build(TestPaths.FixtureDll(name), sourceRoot: null);

    /// <summary>The fixture <paramref name="name"/> built without its PDB, from its project directory.</summary>
    public static (JsonNode Document, IReadOnlyList<ExtractionDiagnostic> Diagnostics) FixtureWithoutPdb(string name)
    {
        var dll = TestPaths.FixtureDll(name);
        return ConfigFormsBuild.Build(OutputWithoutPdb.Of(dll), BuildOutputVariants.ProjectDirectory(dll));
    }

    /// <summary>
    /// The fixture <paramref name="dll"/> built with its Program.cs replaced by <paramref name="program"/>
    /// (and <paramref name="others"/> written next to it) in a copy of its project directory with
    /// <c>obj/</c>: the PDB confirms the compiled files and every input of binding is there.
    /// </summary>
    public static (JsonNode Document, IReadOnlyList<ExtractionDiagnostic> Diagnostics) WithProgram(
        string dll, string program, params (string RelativePath, string Text)[] others)
    {
        using var root = BuildOutputVariants.SourceRootCopy(dll, withObj: true);
        Write(root.Path, program, others);
        return ConfigFormsBuild.Build(dll, root.Path);
    }

    /// <summary>
    /// <see cref="WithProgram"/> without the PDB: every source file under the root is compiled, without the
    /// generated files, and the calls on framework types do not bind — the path of degradation.
    /// </summary>
    public static (JsonNode Document, IReadOnlyList<ExtractionDiagnostic> Diagnostics) WithProgramWithoutPdb(
        string dll, string program, params (string RelativePath, string Text)[] others)
    {
        using var root = BuildOutputVariants.SourceRootCopy(dll, withObj: false);
        Write(root.Path, program, others);
        return ConfigFormsBuild.Build(OutputWithoutPdb.Of(dll), root.Path);
    }

    private static void Write(string root, string program, (string RelativePath, string Text)[] others)
    {
        File.WriteAllText(Path.Combine(root, "Program.cs"), Creations(program));
        foreach (var (relativePath, text) in others)
            File.WriteAllText(Path.Combine(root, relativePath), text);
    }

    /// <summary>
    /// <paramref name="program"/> with each <c>Scheme("X-…")</c> of the factory of the tests written as the
    /// object creation it stands for: the readers of the security take a scheme from a creation, not from a
    /// call (a call is not static), and the line of every statement stays the same.
    /// </summary>
    public static string Creations(string program) =>
        System.Text.RegularExpressions.Regex.Replace(program, "\\bScheme\\((\"[^\"]*\")\\)",
            "new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = $1 }");

    /// <summary><c>file:N</c> of the first line of <paramref name="file"/> of the fixture <paramref name="name"/> that holds <paramref name="marker"/>.</summary>
    public static string Line(string name, string file, string marker)
    {
        var path = Path.Combine(BuildOutputVariants.ProjectDirectory(TestPaths.FixtureDll(name)), file);
        var lines = File.ReadAllLines(path);
        var index = Array.FindIndex(lines, l => l.Contains(marker, StringComparison.Ordinal));
        if (index < 0)
            throw new ArgumentException($"No line of {file} holds '{marker}'.", nameof(marker));
        return $"{file.Replace('\\', '/')}:{index + 1}";
    }

    /// <summary>The node at the JSON pointer <paramref name="pointer"/>, or <see langword="null"/>.</summary>
    public static JsonNode? At(JsonNode document, string pointer) => ConfigFormsBuild.At(document, pointer);

    /// <summary>The names of <c>components.securitySchemes</c>.</summary>
    public static IReadOnlyList<string> SchemeNames(JsonNode document) =>
        At(document, "/components/securitySchemes") is JsonObject schemes ? schemes.Select(s => s.Key).ToList() : [];

    /// <summary>The scheme names of each entry of the document's <c>security</c>, in order.</summary>
    public static IReadOnlyList<IReadOnlyList<string>> Requirements(JsonNode document) =>
        At(document, "/security") is JsonArray security
            ? security.Select(r => (IReadOnlyList<string>)(r as JsonObject ?? []).Select(e => e.Key).ToList()).ToList()
            : [];

    /// <summary>The string at <paramref name="pointer"/>, or <see langword="null"/>.</summary>
    public static string? Text(JsonNode document, string pointer) => At(document, pointer)?.GetValue<string>();

    /// <summary>The warnings of <paramref name="code"/>.</summary>
    public static List<ExtractionDiagnostic> OfCode(this IEnumerable<ExtractionDiagnostic> diagnostics, string code) =>
        diagnostics.Where(d => d.Code == code).ToList();

    /// <summary>The warnings as one line each, to say what a failed expectation saw.</summary>
    public static string Seen(IEnumerable<ExtractionDiagnostic> diagnostics) =>
        string.Join(" | ", diagnostics.Select(d => $"{d.Code} {d.SourceLocation} {d.Feature} [{string.Join(",", d.Subjects)}]"));
}
