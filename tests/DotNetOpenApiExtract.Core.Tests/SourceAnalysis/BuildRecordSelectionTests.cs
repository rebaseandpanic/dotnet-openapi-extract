using System.Text.Json.Nodes;
using AwesomeAssertions;
using DotNetOpenApiExtract.Core.Diagnostics;
using DotNetOpenApiExtract.Core.Tests.Harness;
using Microsoft.OpenApi;
using Xunit;

namespace DotNetOpenApiExtract.Core.Tests.SourceAnalysis;

/// <summary>
/// Which source files the configuration is read from, by how the PDB of the assembly matches the source
/// root. Confirmed: the files the PDB names plus its own generated files. No PDB, no match or a partial
/// match: every source file under the root, with one <c>source.compiled-files-unconfirmed</c>. Ambiguous:
/// nothing is read. A file changed after the build is read with its own warning on top of any state but
/// Ambiguous. StrayEntryApi is built from Program.cs (scheme <c>Real</c>) and Controllers/ItemsController.cs;
/// its Program.Legacy.cs (scheme <c>Stray</c>) is excluded from the build.
/// </summary>
public sealed class BuildRecordSelectionTests
{
    private static string FixtureDirectory => BuildOutputVariants.ProjectDirectory(TestPaths.StrayEntryApiDll);

    private static string RealProgram => File.ReadAllText(Path.Combine(FixtureDirectory, "Program.cs"));

    private static string StrayProgram => File.ReadAllText(Path.Combine(FixtureDirectory, "Program.Legacy.cs"));

    private static string EditedProgram => RealProgram.Replace("\"Real\"", "\"Edited\"");

    private static (JsonNode Document, IReadOnlyList<ExtractionDiagnostic> Diagnostics) Build(string assemblyPath, string? sourceRoot)
    {
        var (document, diagnostics) = VersionedDocumentHarness.BuildCollecting(onDiagnostic => new OpenApiDocumentOptions
        {
            AssemblyPath   = assemblyPath,
            SourceRoot     = sourceRoot,
            OpenApiVersion = OpenApiSpecVersion.OpenApi3_1,
            OnDiagnostic   = onDiagnostic,
        });
        return (JsonNode.Parse(document.SerializeAsJsonAsync(OpenApiSpecVersion.OpenApi3_1, CancellationToken.None).GetAwaiter().GetResult())!, diagnostics);
    }

    private static IEnumerable<string> SchemeNames(JsonNode document) =>
        document["components"]?["securitySchemes"]?.AsObject().Select(p => p.Key) ?? [];

    /// <summary>A source root holding <paramref name="files"/> (relative name → text).</summary>
    private static TempDirectory SourceRoot(params (string Name, string Text)[] files)
    {
        var directory = new TempDirectory();
        foreach (var (name, text) in files)
        {
            var path = Path.Combine(directory.Path, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }

        return directory;
    }

    private static string Controller => File.ReadAllText(Path.Combine(FixtureDirectory, "Controllers", "ItemsController.cs"));

    /// <summary>Every document of the PDB has its file: the compiled files are confirmed.</summary>
    private static TempDirectory ConfirmedRoot(string program) =>
        SourceRoot(("Program.cs", program), ("Controllers/ItemsController.cs", Controller));

    /// <summary>Controllers/ItemsController.cs, a document of the PDB, has no file: a partial match.</summary>
    private static TempDirectory PartialRoot(params (string Name, string Text)[] files) => SourceRoot(files);

    private static IReadOnlyList<ExtractionDiagnostic> Unconfirmed(IReadOnlyList<ExtractionDiagnostic> diagnostics) =>
        diagnostics.Where(d => d.Code == ExtractionDiagnosticCodes.SourceCompiledFilesUnconfirmed).ToList();

    // ── M006: the state table and source.compiled-files-unconfirmed ──────────

    [Fact]
    public void UnconfirmedStates_GiveOneWarningEach_WithoutLocationOrFeature_AndDistinctReasons()
    {
        using var withoutPdb = BuildOutputVariants.CopyOf(TestPaths.StrayEntryApiDll).WithoutPdb();
        using var noMatchRoot = SourceRoot(("Unrelated.cs", "internal static class Unrelated { }\n"));
        using var partialRoot = PartialRoot(("Program.cs", RealProgram));

        var noPdb = Unconfirmed(Build(withoutPdb.AssemblyPath, FixtureDirectory).Diagnostics);
        var noMatch = Unconfirmed(Build(TestPaths.StrayEntryApiDll, noMatchRoot.Path).Diagnostics);
        var partial = Unconfirmed(Build(TestPaths.StrayEntryApiDll, partialRoot.Path).Diagnostics);

        foreach (var warnings in new[] { noPdb, noMatch, partial })
        {
            var warning = warnings.Should().ContainSingle().Subject;
            warning.SourceLocation.Should().BeNull();
            warning.Feature.Should().BeNullOrEmpty();
            warning.Subjects.Should().ContainSingle();
        }

        new[] { noPdb[0].Subjects[0], noMatch[0].Subjects[0], partial[0].Subjects[0] }
            .Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void ConfirmedState_GivesNoUnconfirmedWarning()
    {
        var (document, diagnostics) = Build(TestPaths.StrayEntryApiDll, FixtureDirectory);

        SchemeNames(document).Should().Equal("Real");
        Unconfirmed(diagnostics).Should().BeEmpty();
    }

    // ── M007: a partial match reads every file under the root ────────────────

    [Fact]
    public void PartialMatch_CompilesACopyNotInThePdb()
    {
        using var root = PartialRoot(("Program.cs", RealProgram), ("Program.Old.cs", StrayProgram));

        var (document, diagnostics) = Build(TestPaths.StrayEntryApiDll, root.Path);

        SchemeNames(document).Should().Equal("Real");
        var subjects = diagnostics.Should().ContainSingle(d => d.Code == ExtractionDiagnosticCodes.SourceEntryPointAmbiguous)
            .Which.Subjects;
        subjects.Should().Contain(["Program.cs", "Program.Old.cs"]);
        subjects[^1].Should().Be("Program.cs");
    }

    /// <summary>
    /// A partial match whose only entry-point candidate is a copy the PDB does not name (Program.cs, which
    /// the PDB names, is absent): the copy is not read as the program.
    /// </summary>
    [Fact]
    public void PartialMatch_LoneCopyNotInThePdb_IsNotTheEntryPoint()
    {
        using var root = SourceRoot(("Controllers/ItemsController.cs", Controller), ("Program.Old.cs", StrayProgram));

        var (document, _) = Build(TestPaths.StrayEntryApiDll, root.Path);

        SchemeNames(document).Should().NotContain("Stray");
    }

    // ── M008: changed files are an overlay on the state ──────────────────────

    [Fact]
    public void ConfirmedWithAChangedProgram_GivesTheChangeWarningOnly_AndReadsTheFileOnDisk()
    {
        using var root = ConfirmedRoot(EditedProgram);

        var (document, diagnostics) = Build(TestPaths.StrayEntryApiDll, root.Path);

        SchemeNames(document).Should().Equal("Edited");
        diagnostics.Should().ContainSingle(d => d.Code == ExtractionDiagnosticCodes.SourceFileChangedSinceBuild)
            .Which.SourceLocation.Should().Be("Program.cs:1");
        Unconfirmed(diagnostics).Should().BeEmpty();
    }

    [Fact]
    public void PartialWithAChangedProgram_GivesBothWarnings_AndReadsTheFileOnDisk()
    {
        using var root = PartialRoot(("Program.cs", EditedProgram));

        var (document, diagnostics) = Build(TestPaths.StrayEntryApiDll, root.Path);

        SchemeNames(document).Should().Equal("Edited");
        diagnostics.Should().ContainSingle(d => d.Code == ExtractionDiagnosticCodes.SourceFileChangedSinceBuild);
        Unconfirmed(diagnostics).Should().ContainSingle();
    }

    [Fact]
    public void TwoChangedFiles_GiveTwoChangeWarnings()
    {
        using var root = SourceRoot(
            ("Program.cs", EditedProgram),
            ("Controllers/ItemsController.cs", Controller + "\n// edited after the build\n"));

        var (_, diagnostics) = Build(TestPaths.StrayEntryApiDll, root.Path);

        diagnostics.Where(d => d.Code == ExtractionDiagnosticCodes.SourceFileChangedSinceBuild)
            .Select(d => d.SourceLocation)
            .Should().BeEquivalentTo(["Program.cs:1", "Controllers/ItemsController.cs:1"]);
    }

    [Fact]
    public void AmbiguousWithAChangedFile_GivesOnlyTheAmbiguityWarning_AndNoScheme()
    {
        using var root = SourceRoot(
            ("StrayEntryApi/Program.cs", RealProgram + "\n// edited after the build\n"),
            ("Program.cs", StrayProgram));

        var (document, diagnostics) = Build(TestPaths.StrayEntryApiDll, root.Path);

        SchemeNames(document).Should().BeEmpty();
        diagnostics.Should().ContainSingle(d => d.Code == ExtractionDiagnosticCodes.SourceCompiledFilesAmbiguous);
        diagnostics.Should().NotContain(d => d.Code == ExtractionDiagnosticCodes.SourceFileChangedSinceBuild);
        Unconfirmed(diagnostics).Should().BeEmpty();
    }

    // ── M009: a generated file is compiled only as part of this build ────────

    [Fact]
    public void GeneratedFileOfAnotherBuild_IsNotCompiled()
    {
        using var root = BuildOutputVariants.SourceRootCopy(TestPaths.StrayEntryApiDll, withObj: true);
        var planted = Path.Combine(root.Path, "obj", "Other", "net10.0", "Planted.g.cs");
        Directory.CreateDirectory(Path.GetDirectoryName(planted)!);
        File.WriteAllText(planted, StrayProgram);

        var (document, diagnostics) = Build(TestPaths.StrayEntryApiDll, root.Path);

        SchemeNames(document).Should().Equal("Real");
        diagnostics.Should().NotContain(d => d.Code == ExtractionDiagnosticCodes.SourceEntryPointAmbiguous);
    }

    /// <summary>
    /// A generated document whose PDB name leads out of the source root with <c>..</c> is not read: the
    /// file it names, a top-level program declaring <c>Stray</c>, stays out of the compilation.
    /// </summary>
    [Fact]
    public void GeneratedDocumentNamingAFileOutsideTheRoot_IsNotRead()
    {
        using var output = BuildOutputVariants.CopyOf(TestPaths.StrayEntryApiDll).WithAddedPdbDocument("obj/../../Outside.cs");
        using var parent = new TempDirectory();
        var sourceRoot = Path.Combine(parent.Path, "src");
        Directory.CreateDirectory(Path.Combine(sourceRoot, "Controllers"));
        File.WriteAllText(Path.Combine(sourceRoot, "Program.cs"), RealProgram);
        File.WriteAllText(Path.Combine(sourceRoot, "Controllers", "ItemsController.cs"), Controller);
        File.WriteAllText(Path.Combine(parent.Path, "Outside.cs"), StrayProgram);

        var (document, diagnostics) = Build(output.AssemblyPath, sourceRoot);

        SchemeNames(document).Should().Equal("Real");
        diagnostics.Should().NotContain(d => d.Code == ExtractionDiagnosticCodes.SourceEntryPointAmbiguous);
    }

    // ── M013: incomplete inputs do not empty the extraction ──────────────────

    [Fact]
    public void WithoutPdbAndWithoutSwaggerGen_TheDocumentIsStillBuiltFromTheSources()
    {
        using var output = BuildOutputVariants.CopyOf(TestPaths.StrayEntryApiDll)
            .WithoutPdb()
            .WithoutFile("Swashbuckle.AspNetCore.SwaggerGen.dll");

        var (document, _) = Build(output.AssemblyPath, FixtureDirectory);

        SchemeNames(document).Should().Equal("Real");
    }

    // ── M014: extractions are isolated ───────────────────────────────────────

    [Fact]
    public async Task ParallelExtractions_EachMatchItsOwnInputs_AndARepeatMatchesTheFirst()
    {
        using var withoutPdb = BuildOutputVariants.CopyOf(TestPaths.StrayEntryApiDll).WithoutPdb();

        var stray = Task.Run(() => Build(withoutPdb.AssemblyPath, FixtureDirectory));
        var configForms = Task.Run(() => Build(TestPaths.ConfigFormsApiDll, sourceRoot: null));
        await Task.WhenAll(stray, configForms);
        var repeat = Build(withoutPdb.AssemblyPath, FixtureDirectory);

        SchemeNames(stray.Result.Document).Should().Equal("Real");
        SchemeNames(configForms.Result.Document).Should().BeEquivalentTo(["KeyHeader", "KeyCookie", "Bearer", "Partner"]);
        Keys(repeat.Diagnostics).Should().Equal(Keys(stray.Result.Diagnostics));
        SchemeNames(repeat.Document).Should().Equal("Real");
    }

    private static IEnumerable<string> Keys(IReadOnlyList<ExtractionDiagnostic> diagnostics) =>
        diagnostics.Select(d => $"{d.Code}|{d.SourceLocation}|{string.Join("\u001f", d.Subjects)}");
}
