using System.Text.Json.Nodes;
using AwesomeAssertions;
using DotNetOpenApiExtract.Core.Diagnostics;
using DotNetOpenApiExtract.Core.Tests.Harness;
using Microsoft.OpenApi;
using Xunit;

namespace DotNetOpenApiExtract.Core.Tests.SourceAnalysis;

/// <summary>
/// US-7 by the state of the record of the preprocessor symbols. The three fixtures share one Program.cs and
/// differ only in their symbols (<c>SYMBOL</c>, <c>OTHER</c>, none — the last with a Compilation Options
/// record without <c>define</c>). Program.cs holds, under <c>#if SYMBOL</c> / <c>#elif OTHER</c> / <c>#else</c>
/// in the delegate of <c>AddSwaggerGen</c>, the calls <c>AddSecurityDefinition</c> of lines 12, 19 and 26
/// (schemes <c>P_If</c>, <c>P_Elif</c>, <c>P_Else</c>); under <c>#if SYMBOL</c> the calls of lines 36–40
/// (<c>AddSwaggerGen</c> with <c>SwaggerDoc</c> of the title <c>Symbol</c>, <c>AddJsonOptions</c>,
/// <c>AddApiExplorer</c>, <c>ConfigureOptions&lt;BranchSwaggerOptions&gt;</c>,
/// <c>AddTransient&lt;IConfigureOptions&lt;SwaggerGenOptions&gt;, BranchTransientSwaggerOptions&gt;</c>); under
/// <c>#if OTHER</c> configuration names only in a comment (line 44) and a string (line 45). The unknown
/// record is a variant of the build output: no PDB, a damaged PDB, a PDB without the record or with a
/// damaged record.
/// </summary>
public sealed class PreprocessorBranchTests
{
    private const string Inactive = ExtractionDiagnosticCodes.SourceInactivePreprocessorBranch;
    private const string Unknown = ExtractionDiagnosticCodes.SourcePreprocessorSymbolsUnknown;
    private const string NotReached = ExtractionDiagnosticCodes.DocumentConfigurationNotInEntryPoint;

    private static string AssemblyOf(string build) => build switch
    {
        "SYMBOL" => TestPaths.PreprocessorSymbolApiDll,
        "OTHER"  => TestPaths.PreprocessorOtherApiDll,
        _        => TestPaths.PreprocessorNoneApiDll,
    };

    private static (JsonNode Document, IReadOnlyList<ExtractionDiagnostic> Diagnostics) Build(string assemblyPath, string sourceRoot)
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

    private static (JsonNode Document, IReadOnlyList<ExtractionDiagnostic> Diagnostics) BuildFixture(string build) =>
        Build(AssemblyOf(build), BuildOutputVariants.ProjectDirectory(AssemblyOf(build)));

    private static List<string> SchemeNames(JsonNode document) =>
        document["components"]?["securitySchemes"]?.AsObject().Select(p => p.Key).ToList() ?? [];

    private static List<ExtractionDiagnostic> OfCode(IReadOnlyList<ExtractionDiagnostic> diagnostics, string code) =>
        diagnostics.Where(d => d.Code == code).ToList();

    /// <summary>The variant of the SYMBOL build output whose record of the symbols is unknown.</summary>
    private static BuildOutputVariants.BuildOutput UnknownRecord(string variant)
    {
        var output = BuildOutputVariants.CopyOf(TestPaths.PreprocessorSymbolApiDll);
        return variant switch
        {
            "no-pdb"         => output.WithoutPdb(),
            "damaged-pdb"    => output.WithTruncatedPdb(),
            "no-record"      => output.WithPdbWithoutCompilationOptions(),
            _                => output.WithDamagedCompilationOptions(),
        };
    }

    /// <summary>
    /// A program whose only directives hold plain code and names in a comment and a string. With unknown symbols
    /// it gives one warning: any directive may change the configuration (spec.md, changelog 2026-12-11).
    /// </summary>
    private const string PlainDirectivesProgram = """
        using Microsoft.AspNetCore.Builder;
        using Microsoft.Extensions.DependencyInjection;
        using Microsoft.OpenApi;

        var builder = WebApplication.CreateBuilder(args);
        builder.Services.AddSwaggerGen(c => c.AddSecurityDefinition("P_Plain", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-P-Plain",
        }));

        #if OTHER
        // c.AddSecurityDefinition("P_InComment", …) is a comment, not a call.
        _ = "c.SwaggerDoc(\"in a string\")";
        #endif

        #if SYMBOL || OTHER
        _ = "plain code under a directive";
        #endif

        var app = builder.Build();
        app.Run();
        """;

    /// <summary>The same program without any directive: <c>#if</c> stands only in a comment.</summary>
    private const string NoDirectiveProgram = """
        using Microsoft.AspNetCore.Builder;
        using Microsoft.Extensions.DependencyInjection;
        using Microsoft.OpenApi;

        var builder = WebApplication.CreateBuilder(args);
        // #if SYMBOL c.SwaggerDoc("v1", …) #endif is a comment, not a directive.
        builder.Services.AddSwaggerGen(c => c.AddSecurityDefinition("P_Plain", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-P-Plain",
        }));

        var app = builder.Build();
        app.Run();
        """;

    // ── M092: a configuration call in an inactive branch ─────────────────────

    /// <summary>The calls of each build's inactive branches: line, name, area (<see langword="null"/>: not named by the spec).</summary>
    private static (int Line, string Name, string? Feature)[] InactiveCallsOf(string build) => build switch
    {
        "SYMBOL" =>
        [
            (19, "AddSecurityDefinition", "security"),
            (26, "AddSecurityDefinition", "security"),
        ],
        "OTHER" =>
        [
            (12, "AddSecurityDefinition", "security"),
            (26, "AddSecurityDefinition", "security"),
            .. SymbolBlockCalls,
        ],
        _ =>
        [
            (12, "AddSecurityDefinition", "security"),
            (19, "AddSecurityDefinition", "security"),
            .. SymbolBlockCalls,
        ],
    };

    private static readonly (int Line, string Name, string? Feature)[] SymbolBlockCalls =
    [
        (36, "AddSwaggerGen", null),
        (36, "SwaggerDoc", "info"),
        (37, "AddJsonOptions", "json"),
        (38, "AddApiExplorer", "paths"),
        (39, "ConfigureOptions", null),
        (40, "AddTransient", null),
    ];

    public static TheoryData<string> Builds => new() { "SYMBOL", "OTHER", "none" };

    [Theory]
    [MemberData(nameof(Builds))]
    public void ConfigurationCallsInInactiveBranches_GiveOneWarningEach_AtTheCall_WithItsNameAndArea(string build)
    {
        var (_, diagnostics) = BuildFixture(build);
        var expected = InactiveCallsOf(build);

        var inactive = OfCode(diagnostics, Inactive);
        inactive.Select(d => (d.SourceLocation, Subjects: string.Join("|", d.Subjects)))
            .Should().BeEquivalentTo(expected.Select(c => ((string?)$"Program.cs:{c.Line}", c.Name)));
        foreach (var (line, name, feature) in expected.Where(c => c.Feature != null))
            inactive.Should().ContainSingle(d => d.SourceLocation == $"Program.cs:{line}" && d.Subjects.SequenceEqual(new[] { name }))
                .Which.Feature.Should().Be(feature);
        OfCode(diagnostics, Unknown).Should().BeEmpty();
    }

    [Theory]
    [InlineData("OTHER", "P_Elif")]
    [InlineData("none", "P_Else")]
    public void TheInactiveBranches_GiveNoConfiguration(string build, string activeScheme)
    {
        var (document, _) = BuildFixture(build);

        // The branch the build took is read: the document is not empty of the configuration of the sources.
        SchemeNames(document).Should().Contain(activeScheme);
        SchemeNames(document).Should().NotContain(["P_If", "P_OptionsClass", "P_TransientClass"]);
        (document["info"]?["title"]?.GetValue<string>()).Should().NotBe("Symbol");
    }

    // ── M093: a record without define is the known empty set ─────────────────

    [Fact]
    public void RecordWithoutDefine_ReadsTheElseBranch_WarnsOfTheIfBranch_AndDoesNotCallTheSymbolsUnknown()
    {
        var (document, diagnostics) = BuildFixture("none");

        SchemeNames(document).Should().Contain("P_Else").And.NotContain(["P_If", "P_Elif"]);
        OfCode(diagnostics, Inactive).Should().ContainSingle(d => d.SourceLocation == "Program.cs:12")
            .Which.Subjects.Should().Equal("AddSecurityDefinition");
        OfCode(diagnostics, Unknown).Should().BeEmpty();
    }

    // ── M094: the PDB is unusable as a whole — the symbols are unknown ───────

    public static TheoryData<string> UnusablePdb => new() { "no-pdb", "damaged-pdb" };

    [Theory]
    [MemberData(nameof(UnusablePdb))]
    public void UnusablePdb_ConfigurationCallInsideADirective_GivesOneSymbolsUnknown_AndReadsTheEmptySetBranch(string variant)
    {
        using var output = UnknownRecord(variant);

        var (document, diagnostics) = Build(output.AssemblyPath, BuildOutputVariants.ProjectDirectory(TestPaths.PreprocessorSymbolApiDll));

        var unknown = OfCode(diagnostics, Unknown).Should().ContainSingle().Subject;
        unknown.SourceLocation.Should().BeNull();
        unknown.Feature.Should().BeNullOrEmpty();
        unknown.Subjects.Should().BeEmpty();
        OfCode(diagnostics, Inactive).Should().BeEmpty();
        SchemeNames(document).Should().Contain("P_Else").And.NotContain(["P_If", "P_Elif"]);
    }

    [Theory]
    [MemberData(nameof(UnusablePdb))]
    public void UnusablePdb_DirectivesWithoutConfigurationCalls_GiveOneSymbolsUnknown(string variant)
    {
        using var output = UnknownRecord(variant);
        using var root = new TempDirectory();
        File.WriteAllText(Path.Combine(root.Path, "Program.cs"), PlainDirectivesProgram);

        var (document, diagnostics) = Build(output.AssemblyPath, root.Path);

        SchemeNames(document).Should().Contain("P_Plain");
        var unknown = OfCode(diagnostics, Unknown).Should().ContainSingle().Subject;
        unknown.SourceLocation.Should().BeNull();
        unknown.Feature.Should().BeNullOrEmpty();
        unknown.Subjects.Should().BeEmpty();
        OfCode(diagnostics, Inactive).Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(UnusablePdb))]
    public void UnusablePdb_NoDirective_GivesNoWarningOfUs7(string variant)
    {
        using var output = UnknownRecord(variant);
        using var root = new TempDirectory();
        File.WriteAllText(Path.Combine(root.Path, "Program.cs"), NoDirectiveProgram);

        var (document, diagnostics) = Build(output.AssemblyPath, root.Path);

        SchemeNames(document).Should().Contain("P_Plain");
        OfCode(diagnostics, Unknown).Should().BeEmpty();
        OfCode(diagnostics, Inactive).Should().BeEmpty();
    }

    // ── M103: the documents of the PDB are usable, its record is not ─────────

    public static TheoryData<string> UnknownRecordWithDocuments => new() { "no-record", "damaged-record" };

    [Theory]
    [MemberData(nameof(UnknownRecordWithDocuments))]
    public void UnknownRecord_KeepsTheConfirmedSet_GivesOneSymbolsUnknown_AndReadsTheEmptySetBranch(string variant)
    {
        using var output = UnknownRecord(variant);
        using var root = BuildOutputVariants.SourceRootCopy(TestPaths.PreprocessorSymbolApiDll, withObj: true);
        // A file the PDB does not name: under the confirmed set it is not compiled, so its configuration
        // gives no warning of configuration the walk did not reach.
        File.WriteAllText(Path.Combine(root.Path, "Stray.cs"), """
            using Microsoft.Extensions.DependencyInjection;
            using Microsoft.OpenApi;

            internal static class Stray
            {
                internal static void Register(IServiceCollection services) =>
                    services.AddSwaggerGen(c => c.SwaggerDoc("stray", new OpenApiInfo { Title = "Stray", Version = "1" }));
            }
            """);

        var (document, diagnostics) = Build(output.AssemblyPath, root.Path);

        OfCode(diagnostics, ExtractionDiagnosticCodes.SourceCompiledFilesUnconfirmed).Should().BeEmpty();
        diagnostics.Should().NotContain(d => d.SourceLocation != null && d.SourceLocation.StartsWith("Stray.cs", StringComparison.Ordinal));
        var unknown = OfCode(diagnostics, Unknown).Should().ContainSingle().Subject;
        unknown.SourceLocation.Should().BeNull();
        unknown.Feature.Should().BeNullOrEmpty();
        unknown.Subjects.Should().BeEmpty();
        OfCode(diagnostics, Inactive).Should().BeEmpty();
        SchemeNames(document).Should().Contain("P_Else").And.NotContain(["P_If", "P_Elif"]);
    }

    [Theory]
    [MemberData(nameof(UnknownRecordWithDocuments))]
    public void UnknownRecord_DirectivesWithoutConfigurationCalls_GiveOneSymbolsUnknown(string variant)
    {
        using var output = UnknownRecord(variant);
        using var root = BuildOutputVariants.SourceRootCopy(TestPaths.PreprocessorSymbolApiDll, withObj: true);
        File.WriteAllText(Path.Combine(root.Path, "Program.cs"), PlainDirectivesProgram);

        var (document, diagnostics) = Build(output.AssemblyPath, root.Path);

        OfCode(diagnostics, ExtractionDiagnosticCodes.SourceCompiledFilesUnconfirmed).Should().BeEmpty();
        SchemeNames(document).Should().Contain("P_Plain");
        var unknown = OfCode(diagnostics, Unknown).Should().ContainSingle().Subject;
        unknown.SourceLocation.Should().BeNull();
        unknown.Feature.Should().BeNullOrEmpty();
        unknown.Subjects.Should().BeEmpty();
        OfCode(diagnostics, Inactive).Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(UnknownRecordWithDocuments))]
    public void UnknownRecord_NoDirective_GivesNoWarningOfUs7(string variant)
    {
        using var output = UnknownRecord(variant);
        using var root = BuildOutputVariants.SourceRootCopy(TestPaths.PreprocessorSymbolApiDll, withObj: true);
        File.WriteAllText(Path.Combine(root.Path, "Program.cs"), NoDirectiveProgram);

        var (document, diagnostics) = Build(output.AssemblyPath, root.Path);

        OfCode(diagnostics, ExtractionDiagnosticCodes.SourceCompiledFilesUnconfirmed).Should().BeEmpty();
        SchemeNames(document).Should().Contain("P_Plain");
        OfCode(diagnostics, Unknown).Should().BeEmpty();
        OfCode(diagnostics, Inactive).Should().BeEmpty();
    }

    // ── M095: a name in a comment or a string is not a call ──────────────────

    [Theory]
    [InlineData("SYMBOL")]
    [InlineData("none")]
    public void NamesInACommentOrAStringOfAnInactiveBranch_AreNotCalls(string build)
    {
        var (_, diagnostics) = BuildFixture(build);

        var inactive = OfCode(diagnostics, Inactive);
        inactive.Should().NotBeEmpty();
        inactive.Should().NotContain(d => d.SourceLocation == "Program.cs:44" || d.SourceLocation == "Program.cs:45");
    }

    // ── M096: one reason, one warning ────────────────────────────────────────

    [Fact]
    public void InactiveCallsAndClassesRegisteredOnlyThere_GiveNoWarningOfUnreachedConfiguration()
    {
        var (_, diagnostics) = BuildFixture("OTHER");

        var inactive = OfCode(diagnostics, Inactive);
        inactive.Should().Contain(d => d.SourceLocation == "Program.cs:39" && d.Subjects.SequenceEqual(new[] { "ConfigureOptions" }));
        inactive.Should().Contain(d => d.SourceLocation == "Program.cs:40" && d.Subjects.SequenceEqual(new[] { "AddTransient" }));

        var notReached = OfCode(diagnostics, NotReached);
        notReached.Should().NotContain(d => d.SourceLocation != null && inactive.Select(i => i.SourceLocation).Contains(d.SourceLocation));
        notReached.Should().NotContain(d => d.Subjects.Contains("BranchSwaggerOptions") || d.Subjects.Contains("BranchTransientSwaggerOptions"));
    }

    [Fact]
    public void PackageWhoseOnlyConfigurationIsInAnInactiveBranch_GivesNoPackageWarning()
    {
        using var root = BuildOutputVariants.SourceRootCopy(TestPaths.PreprocessorNoneApiDll, withObj: true);
        File.WriteAllText(Path.Combine(root.Path, "Program.cs"), """
            using Microsoft.OpenApi;

            var builder = WebApplication.CreateBuilder(args);

            #if SYMBOL
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo { Title = "Symbol", Version = "1.0" }));
            #endif

            var app = builder.Build();
            app.Run();
            """);

        var (_, diagnostics) = Build(TestPaths.PreprocessorNoneApiDll, root.Path);

        OfCode(diagnostics, Inactive).Should().Contain(d => d.SourceLocation == "Program.cs:6" && d.Subjects.SequenceEqual(new[] { "AddSwaggerGen" }));
        OfCode(diagnostics, NotReached).Should().NotContain(d => d.Subjects.Contains("Swashbuckle.AspNetCore.SwaggerGen"));
    }

    // ── M097: an ambiguous match scans nothing ───────────────────────────────

    [Fact]
    public void AmbiguousMatch_GivesOnlyTheAmbiguityWarning_WhileTheSameFilesOnAnUnambiguousRootWarnOfTheInactiveBranch()
    {
        using var ambiguous = BuildOutputVariants.SourceRootCopy(TestPaths.PreprocessorSymbolApiDll);
        var project = BuildOutputVariants.ProjectDirectory(TestPaths.PreprocessorSymbolApiDll);
        Directory.CreateDirectory(Path.Combine(ambiguous.Path, "PreprocessorSymbolApi"));
        foreach (var file in new[] { "Program.cs", "BranchOptions.cs" })
            File.Copy(Path.Combine(project, file), Path.Combine(ambiguous.Path, "PreprocessorSymbolApi", file));
        using var unambiguous = BuildOutputVariants.SourceRootCopy(TestPaths.PreprocessorSymbolApiDll);

        var (_, onAmbiguous) = Build(TestPaths.PreprocessorSymbolApiDll, ambiguous.Path);
        var (_, onUnambiguous) = Build(TestPaths.PreprocessorSymbolApiDll, unambiguous.Path);

        OfCode(onAmbiguous, ExtractionDiagnosticCodes.SourceCompiledFilesAmbiguous).Should().ContainSingle();
        OfCode(onAmbiguous, Inactive).Should().BeEmpty();
        OfCode(onAmbiguous, Unknown).Should().BeEmpty();
        OfCode(onUnambiguous, ExtractionDiagnosticCodes.SourceCompiledFilesAmbiguous).Should().BeEmpty();
        OfCode(onUnambiguous, Inactive).Should().Contain(d => d.SourceLocation == "Program.cs:19");
    }

    // ── Programs on a copy of a fixture's project ────────────────────────────

    /// <summary>
    /// The diagnostics of the fixture build <paramref name="build"/> read with its Program.cs replaced by
    /// <paramref name="program"/> and <paramref name="branchOptions"/> appended to its BranchOptions.cs — a file
    /// the PDB names, so it is compiled.
    /// </summary>
    private static IReadOnlyList<ExtractionDiagnostic> DiagnosticsWithProgram(string build, string program, string branchOptions = "")
    {
        using var root = BuildOutputVariants.SourceRootCopy(AssemblyOf(build), withObj: true);
        File.WriteAllText(Path.Combine(root.Path, "Program.cs"), program);
        File.AppendAllText(Path.Combine(root.Path, "BranchOptions.cs"), branchOptions);
        return Build(AssemblyOf(build), root.Path).Diagnostics;
    }

    /// <summary>
    /// The SYMBOL build read with an unknown record of the symbols (<paramref name="variant"/>): without a PDB
    /// the source root holds only <paramref name="program"/>; with a PDB without the record, a copy of the
    /// project with its Program.cs replaced.
    /// </summary>
    private static (JsonNode Document, IReadOnlyList<ExtractionDiagnostic> Diagnostics) BuildUnknownWithProgram(string variant, string program)
    {
        using var output = UnknownRecord(variant);
        using var root = variant == "no-pdb"
            ? new TempDirectory()
            : BuildOutputVariants.SourceRootCopy(TestPaths.PreprocessorSymbolApiDll, withObj: true);
        File.WriteAllText(Path.Combine(root.Path, "Program.cs"), program);
        return Build(output.AssemblyPath, root.Path);
    }

    // ── With unknown symbols, configuration under a directive in any form ────

    private const string UnknownHeader = """
        using System.Text.Json;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.Extensions.DependencyInjection;
        using Microsoft.Extensions.Options;
        using Microsoft.OpenApi;
        using Swashbuckle.AspNetCore.SwaggerGen;
        using MvcJson = Microsoft.AspNetCore.Mvc.JsonOptions;

        var builder = WebApplication.CreateBuilder(args);
        builder.Services.AddSwaggerGen();

        """;

    private const string UnknownFooter = """

        var app = builder.Build();
        app.Run();

        sealed class NotSymbolSwaggerOptions : IConfigureOptions<SwaggerGenOptions>
        {
            public void Configure(SwaggerGenOptions c) => c.AddSecurityDefinition("P_NotSymbolClass", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = "X-P-NotSymbolClass",
            });
        }

        """;

    private const string NotSymbolSwaggerGen = """
        builder.Services.AddSwaggerGen(c => c.AddSecurityDefinition("P_NotSymbol", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-P-NotSymbol",
        }));
        """;

    /// <summary>
    /// Programs with a directive <c>#if</c>: the statements of the program, the declarations after it, and the
    /// scheme the branch read gives (<see langword="null"/>: not asserted). Each gives one warning, whatever the
    /// directive holds (spec.md, changelog 2026-12-11).
    /// </summary>
    private static readonly (string Statements, string Declarations, string? Scheme)[] OnlyUnderADirective =
    [
        // a registration of an options class is a configuration call (the example of the review)
        ("#if !SYMBOL\nbuilder.Services.ConfigureOptions<NotSymbolSwaggerOptions>();\n#endif", "", null),
        ("#if !SYMBOL\nbuilder.Services.AddSingleton<IConfigureOptions<SwaggerGenOptions>, NotSymbolSwaggerOptions>();\n#endif", "", null),
        // the class of ConfigureOptions<T> declared in a branch left out without symbols, after the program
        ("#if SYMBOL\nbuilder.Services.ConfigureOptions<SymbolOnlySwaggerOptions>();\n#endif",
         "#if SYMBOL\nsealed class SymbolOnlySwaggerOptions : IConfigureOptions<SwaggerGenOptions>\n{\n    public void Configure(SwaggerGenOptions c) { }\n}\n#endif", null),
        // the name of the call under the directive, the start of its receiver before it (the example of the review)
        ("builder.Services.AddControllers()\n#if !SYMBOL\n    .AddJsonOptions(o => o.JsonSerializerOptions.WriteIndented = true)\n#endif\n    ;", "", null),
        ("builder.Services.AddRouting()\n#if !SYMBOL\n    .AddSwaggerGen(c => c.IncludeXmlComments(\"api.xml\"))\n#endif\n    ;", "", null),
        // a listed call: only the branch read stands under the directive, plain or nested
        ($"#if !SYMBOL\n{NotSymbolSwaggerGen}\n#endif", "", "P_NotSymbol"),
        ($"#if !SYMBOL\n#if !OTHER\n{NotSymbolSwaggerGen}\n#endif\n#endif", "", "P_NotSymbol"),
        // the directive inside the arguments of a call (the example of the review), inside its delegate
        ("builder.Services.AddSwaggerGen(c => c.SwaggerDoc(\"v1\", new OpenApiInfo\n{\n#if SYMBOL\n    Title = \"Symbol\",\n#else\n    Title = \"NotSymbol\",\n#endif\n    Version = \"1.0\",\n}));", "", null),
        ("builder.Services.AddControllers().AddJsonOptions(o =>\n{\n#if !SYMBOL\n    o.JsonSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower;\n#endif\n});", "", null),
        // an options class declared in both branches; a directive inside the body of an options class
        ("builder.Services.ConfigureOptions<BothBranchesJsonSetup>();",
         "#if SYMBOL\nsealed class BothBranchesJsonSetup : IConfigureOptions<MvcJson>\n{\n    public void Configure(MvcJson o) => o.JsonSerializerOptions.WriteIndented = true;\n}\n#else\nsealed class BothBranchesJsonSetup : IConfigureOptions<MvcJson>\n{\n    public void Configure(MvcJson o) => o.JsonSerializerOptions.WriteIndented = false;\n}\n#endif", null),
        ("builder.Services.ConfigureOptions<BodyJsonSetup>();",
         "sealed class BodyJsonSetup : IConfigureOptions<MvcJson>\n{\n    public void Configure(MvcJson o)\n    {\n#if !SYMBOL\n        o.JsonSerializerOptions.WriteIndented = true;\n#endif\n    }\n}", null),
        // a typed call through an alias of its type (the example of the review); the type in the receiver
        ("#if SYMBOL\nbuilder.Services.PostConfigure<MvcJson>(o => o.JsonSerializerOptions.WriteIndented = true);\n#endif", "", null),
        ("#if SYMBOL\nbuilder.Services.AddOptions<Microsoft.AspNetCore.Mvc.JsonOptions>().Configure(o => o.JsonSerializerOptions.WriteIndented = true);\n#endif", "", null),
        // the class of ConfigureOptions<T> declared in the branch, a class of its name without options in the other
        // (the example of the review); the same in a namespace
        ("_ = BuildJsonOptions.Mode;\n\n#if SYMBOL\nbuilder.Services.ConfigureOptions<BuildJsonOptions>();\n#endif",
         "#if SYMBOL\npublic sealed class BuildJsonOptions : IConfigureOptions<MvcJson>\n{\n    public const string Mode = \"special\";\n    public void Configure(MvcJson o) => o.JsonSerializerOptions.WriteIndented = true;\n}\n#else\npublic sealed class BuildJsonOptions\n{\n    public const string Mode = \"default\";\n}\n#endif", null),
        ("_ = new Tools.Setup();\n\n#if SYMBOL\nbuilder.Services.ConfigureOptions<Tools.Setup>();\n#endif",
         "#if SYMBOL\nnamespace Tools\n{\n    sealed class Setup : IConfigureOptions<MvcJson>\n    {\n        public void Configure(MvcJson o) { }\n    }\n}\n#else\nnamespace Tools\n{\n    sealed class Setup { }\n}\n#endif", null),
        // a directive inside the delegate of Configure on AddOptions<T>()
        ("""
         builder.Services.AddOptions<MvcJson>().Configure(options =>
         {
         #if SYMBOL
             options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
         #else
             options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
         #endif
         });
         """, "", null),
        // a directive inside the part of a partial options class without the base list
        ("builder.Services.ConfigureOptions<ReviewSetup>();",
         """
         sealed partial class ReviewSetup : IConfigureOptions<MvcJson> { }

         sealed partial class ReviewSetup
         {
             public void Configure(MvcJson options)
             {
         #if SYMBOL
                 options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
         #else
                 options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
         #endif
             }
         }
         """, null),
        // a call written with a verbatim name under a directive
        ("""
         builder.Services.Configure<MvcJson>(options =>
             options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);
         #if SYMBOL
         builder.Services.@PostConfigure<MvcJson>(options =>
             options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
         #endif
         """, "", null),
        // a directive in the body of a method group given as the delegate of a registration
        ("builder.Services.AddSwaggerGen(SwaggerSetup.Configure);",
         """
         static class SwaggerSetup
         {
             public static void Configure(SwaggerGenOptions c)
             {
                 var info = new OpenApiInfo { Title = "NotSymbol", Version = "1.0" };
         #if SYMBOL
                 info.Title = "Symbol";
         #endif
                 c.SwaggerDoc("v1", info);
             }
         }
         """, null),
        // the same in a method group of the JSON options
        ("builder.Services.AddControllers().AddJsonOptions(JsonSetup.Configure);",
         """
         static class JsonSetup
         {
             public static void Configure(MvcJson o)
             {
         #if SYMBOL
                 o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
         #else
                 o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
         #endif
             }
         }
         """, null),
        // a directive inside the delegate of PostConfigure on AddOptions<T>()
        ("""
         builder.Services.AddOptions<MvcJson>().PostConfigure(options =>
         {
         #if SYMBOL
             options.JsonSerializerOptions.WriteIndented = true;
         #endif
         });
         """, "", null),
        // a directive around a whole method of the part of a partial options class without the base list
        ("builder.Services.ConfigureOptions<ReviewSetupWhole>();",
         """
         sealed partial class ReviewSetupWhole : IConfigureOptions<MvcJson> { }

         sealed partial class ReviewSetupWhole
         {
         #if SYMBOL
             public void Configure(MvcJson options) => options.JsonSerializerOptions.WriteIndented = true;
         #else
             public void Configure(MvcJson options) => options.JsonSerializerOptions.WriteIndented = false;
         #endif
         }
         """, null),
        // a record of an object read by the configuration (US-5) under a directive, outside the delegate
        ("""
         var info = new OpenApiInfo { Title = "NotSymbol", Version = "1.0" };
         #if SYMBOL
         info.Title = "Symbol";
         #endif
         builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", info));
         """, "", null),
        // the argument of a method of the project under a directive
        ("""
         #if SYMBOL
         builder.Services.AddDocs("Symbol");
         #else
         builder.Services.AddDocs("NotSymbol");
         #endif
         """,
         """
         static class DocsSetup
         {
             public static IServiceCollection AddDocs(this IServiceCollection services, string title) =>
                 services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo { Title = title, Version = "1.0" }));
         }
         """, null),
        // a constant the configuration reads, under a directive
        ("builder.Services.AddSwaggerGen(c => c.SwaggerDoc(\"v1\", new OpenApiInfo { Title = Titles.Name, Version = \"1.0\" }));",
         """
         static class Titles
         {
         #if SYMBOL
             public const string Name = "Symbol";
         #else
             public const string Name = "NotSymbol";
         #endif
         }
         """, null),
        // a return and a removal of the registrations under a directive
        ("""
         #if SYMBOL
         return;
         #endif
         builder.Services.ConfigureOptions<NotSymbolSwaggerOptions>();
         """, "", null),
        ("""
         builder.Services.ConfigureOptions<NotSymbolSwaggerOptions>();
         #if SYMBOL
         builder.Services.RemoveAll<IConfigureOptions<SwaggerGenOptions>>();
         #endif
         """, "", null),
        // a method of the project named as a registration of an options class, under a directive
        ("builder.Services.ConfigureOptions<NotSymbolSwaggerOptions>();\n\n#if !SYMBOL\nRegistry.ConfigureOptions<NotSymbolSwaggerOptions>();\n#endif",
         "static class Registry\n{\n    public static void ConfigureOptions<T>() { }\n}", null),
        ("builder.Services.ConfigureOptions<NotSymbolSwaggerOptions>();\n\n#if !SYMBOL\nRegistry.AddSingleton<IConfigureOptions<SwaggerGenOptions>, NotSymbolSwaggerOptions>();\n#endif",
         "static class Registry\n{\n    public static void AddSingleton<TService, TImplementation>() { }\n}", null),
    ];

    public static TheoryData<string, int> OnlyUnderADirectiveRows()
    {
        var rows = new TheoryData<string, int>();
        foreach (var variant in new[] { "no-pdb", "no-record" })
            for (var i = 0; i < OnlyUnderADirective.Length; i++)
                rows.Add(variant, i);
        return rows;
    }

    [Theory]
    [MemberData(nameof(OnlyUnderADirectiveRows))]
    public void UnknownSymbols_AnyDirective_GivesOneSymbolsUnknown(string variant, int row)
    {
        var (statements, declarations, scheme) = OnlyUnderADirective[row];

        var (document, diagnostics) = BuildUnknownWithProgram(variant, UnknownHeader + statements + "\n" + UnknownFooter + declarations + "\n");

        var unknown = OfCode(diagnostics, Unknown).Should().ContainSingle().Subject;
        unknown.SourceLocation.Should().BeNull();
        unknown.Subjects.Should().BeEmpty();
        OfCode(diagnostics, Inactive).Should().BeEmpty();
        if (scheme != null)
            SchemeNames(document).Should().Contain(scheme);
    }

    // ── With known symbols, the inactive call in any form ────────────────────

    /// <summary>
    /// A program with one call in an inactive branch: the line and the name of that call, and its area
    /// (<see langword="null"/>: not asserted; empty: none) — or no name when the branch holds no configuration call.
    /// </summary>
    public static TheoryData<string, int, string?, string?> InactiveCallForms => new()
    {
        // ConfigureOptions<T> whose class is declared in the same inactive branch (the example of the review)
        { """
          using Microsoft.Extensions.Options;

          var builder = WebApplication.CreateBuilder(args);

          #if SYMBOL
          builder.Services.ConfigureOptions<SymbolOnlyJson>();
          #endif

          var app = builder.Build();
          app.Run();

          #if SYMBOL
          sealed class SymbolOnlyJson : IConfigureOptions<Microsoft.AspNetCore.Mvc.JsonOptions>
          {
              public void Configure(Microsoft.AspNetCore.Mvc.JsonOptions o) => o.JsonSerializerOptions.WriteIndented = true;
          }
          #endif
          """, 6, "ConfigureOptions", "json" },
        // … declared in another inactive branch
        { """
          using Microsoft.Extensions.Options;

          var builder = WebApplication.CreateBuilder(args);

          #if SYMBOL
          builder.Services.ConfigureOptions<OtherOnlyJson>();
          #endif

          var app = builder.Build();
          app.Run();

          #if OTHER
          sealed class OtherOnlyJson : IConfigureOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>
          {
              public void Configure(Microsoft.AspNetCore.Http.Json.JsonOptions o) => o.SerializerOptions.WriteIndented = true;
          }
          #endif
          """, 6, "ConfigureOptions", "json" },
        // … declared nowhere: still a registration of an options class, of no known area
        { """
          var builder = WebApplication.CreateBuilder(args);

          #if SYMBOL
          builder.Services.ConfigureOptions<NowhereOptions>();
          #endif

          var app = builder.Build();
          app.Run();
          """, 4, "ConfigureOptions", "" },
        // the name of the call in the branch, the start of its receiver before it
        { """
          var builder = WebApplication.CreateBuilder(args);

          builder.Services.AddControllers()
          #if SYMBOL
              .AddJsonOptions(o => o.JsonSerializerOptions.WriteIndented = true)
          #endif
              ;

          var app = builder.Build();
          app.Run();
          """, 5, "AddJsonOptions", "json" },
        // a typed registration by a conditional access (the example of the review)
        { """
          var builder = WebApplication.CreateBuilder(args);
          IServiceCollection? services = builder.Services;

          #if SYMBOL
          services?.Configure<Microsoft.AspNetCore.Mvc.JsonOptions>(_ => { });
          #endif

          var app = builder.Build();
          app.Run();
          """, 5, "Configure", "json" },
        { """
          var builder = WebApplication.CreateBuilder(args);
          IServiceCollection? services = builder.Services;

          #if SYMBOL
          services?.PostConfigureAll<Microsoft.AspNetCore.Http.Json.JsonOptions>(_ => { });
          #endif

          var app = builder.Build();
          app.Run();
          """, 5, "PostConfigureAll", "json" },
        // … of options not of the document: no configuration call
        { """
          var builder = WebApplication.CreateBuilder(args);
          IServiceCollection? services = builder.Services;

          #if SYMBOL
          services?.Configure<Microsoft.AspNetCore.Routing.RouteOptions>(_ => { });
          #endif

          var app = builder.Build();
          app.Run();
          """, 0, null, null },
        // a typed call through an alias of its type (the example of the review); the type in the receiver
        { """
          using MvcJson = Microsoft.AspNetCore.Mvc.JsonOptions;

          var builder = WebApplication.CreateBuilder(args);

          #if SYMBOL
          builder.Services.PostConfigure<MvcJson>(o => o.JsonSerializerOptions.WriteIndented = true);
          #endif

          var app = builder.Build();
          app.Run();
          """, 6, "PostConfigure", "json" },
        { """
          var builder = WebApplication.CreateBuilder(args);

          #if SYMBOL
          builder.Services.AddOptions<Microsoft.AspNetCore.Mvc.JsonOptions>().Configure(o => o.JsonSerializerOptions.WriteIndented = true);
          #endif

          var app = builder.Build();
          app.Run();
          """, 4, "Configure", "json" },
        // the class declared in the branch, a class of its name without options in the other (the example of the
        // review); a class of its name in an imported namespace
        { """
          using Microsoft.Extensions.Options;

          var builder = WebApplication.CreateBuilder(args);
          _ = BuildJsonOptions.Mode;

          #if SYMBOL
          builder.Services.ConfigureOptions<BuildJsonOptions>();
          #endif

          var app = builder.Build();
          app.Run();

          #if SYMBOL
          public sealed class BuildJsonOptions : IConfigureOptions<Microsoft.AspNetCore.Mvc.JsonOptions>
          {
              public const string Mode = "special";
              public void Configure(Microsoft.AspNetCore.Mvc.JsonOptions o) { }
          }
          #else
          public sealed class BuildJsonOptions
          {
              public const string Mode = "default";
          }
          #endif
          """, 7, "ConfigureOptions", "json" },
        { """
          using Microsoft.Extensions.Options;
          using Tools;

          var builder = WebApplication.CreateBuilder(args);

          #if SYMBOL
          builder.Services.ConfigureOptions<Setup>();
          #endif

          var app = builder.Build();
          app.Run();

          #if SYMBOL
          sealed class Setup : IConfigureOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>
          {
              public void Configure(Microsoft.AspNetCore.Http.Json.JsonOptions o) { }
          }
          #endif

          namespace Tools
          {
              public sealed class Setup { }
          }
          """, 7, "ConfigureOptions", "json" },
        // the class of the inactive text by its qualified name (the example of the review); a simple name two
        // classes of different options answer: no known area
        { """
          using Microsoft.Extensions.Options;
          using Swashbuckle.AspNetCore.SwaggerGen;

          var builder = WebApplication.CreateBuilder(args);

          #if SYMBOL
          builder.Services.ConfigureOptions<HttpOnly.Setup>();
          #endif

          var app = builder.Build();
          app.Run();

          #if SYMBOL
          namespace SwaggerOnly
          {
              sealed class Setup : IConfigureOptions<SwaggerGenOptions>
              {
                  public void Configure(SwaggerGenOptions c) { }
              }
          }

          namespace HttpOnly
          {
              sealed class Setup : IConfigureOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>
              {
                  public void Configure(Microsoft.AspNetCore.Http.Json.JsonOptions o) { }
              }
          }
          #endif
          """, 7, "ConfigureOptions", "json" },
        { """
          using Microsoft.Extensions.Options;
          using Swashbuckle.AspNetCore.SwaggerGen;

          var builder = WebApplication.CreateBuilder(args);

          #if SYMBOL
          builder.Services.ConfigureOptions<Setup>();
          #endif

          var app = builder.Build();
          app.Run();

          #if SYMBOL
          namespace SwaggerOnly
          {
              sealed class Setup : IConfigureOptions<SwaggerGenOptions>
              {
                  public void Configure(SwaggerGenOptions c) { }
              }
          }

          namespace HttpOnly
          {
              sealed class Setup : IConfigureOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>
              {
                  public void Configure(Microsoft.AspNetCore.Http.Json.JsonOptions o) { }
              }
          }
          #endif
          """, 7, "ConfigureOptions", "" },
        // the class of the inactive text written as a verbatim identifier
        { """
          using Microsoft.Extensions.Options;

          var builder = WebApplication.CreateBuilder(args);

          #if SYMBOL
          builder.Services.ConfigureOptions<SymbolOnlyVerbatim>();
          #endif

          var app = builder.Build();
          app.Run();

          #if SYMBOL
          sealed class @SymbolOnlyVerbatim : IConfigureOptions<Microsoft.AspNetCore.Mvc.JsonOptions>
          {
              public void Configure(Microsoft.AspNetCore.Mvc.JsonOptions o) { }
          }
          #endif
          """, 6, "ConfigureOptions", "json" },
        // the class of the inactive text derives from a base class the compilation does not bind: options not known
        { """
          var builder = WebApplication.CreateBuilder(args);

          #if SYMBOL
          builder.Services.ConfigureOptions<DebugSetup>();
          #endif

          var app = builder.Build();
          app.Run();

          #if SYMBOL
          sealed class DebugSetup : ExternalSetupBase { }
          #endif
          """, 4, "ConfigureOptions", "" },
        // a typed call written with a verbatim name
        { """
          using System.Text.Json;
          using MvcJson = Microsoft.AspNetCore.Mvc.JsonOptions;

          var builder = WebApplication.CreateBuilder(args);
          builder.Services.Configure<MvcJson>(options =>
              options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);
          #if SYMBOL
          builder.Services.@PostConfigure<MvcJson>(options =>
              options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
          #endif

          var app = builder.Build();
          app.Run();
          """, 8, "PostConfigure", "json" },
        { """
          var builder = WebApplication.CreateBuilder(args);

          #if SYMBOL
          builder.Services.@Configure<Microsoft.AspNetCore.Mvc.JsonOptions>(o => o.JsonSerializerOptions.WriteIndented = true);
          #endif

          var app = builder.Build();
          app.Run();
          """, 4, "Configure", "json" },
        { """
          using Microsoft.Extensions.Options;

          var builder = WebApplication.CreateBuilder(args);

          #if SYMBOL
          builder.Services.@ConfigureOptions<VerbatimCallJson>();
          #endif

          var app = builder.Build();
          app.Run();

          #if SYMBOL
          sealed class VerbatimCallJson : IConfigureOptions<Microsoft.AspNetCore.Mvc.JsonOptions>
          {
              public void Configure(Microsoft.AspNetCore.Mvc.JsonOptions o) { }
          }
          #endif
          """, 6, "ConfigureOptions", "json" },
    };

    [Theory]
    [MemberData(nameof(InactiveCallForms))]
    public void KnownSymbols_TheInactiveCallInAnyForm_GivesOneWarningAtItsName(string program, int line, string? name, string? feature)
    {
        var diagnostics = DiagnosticsWithProgram("none", program);

        var inactive = OfCode(diagnostics, Inactive);
        if (name == null)
        {
            inactive.Should().BeEmpty();
            return;
        }

        var warning = inactive.Should().ContainSingle().Subject;
        warning.SourceLocation.Should().Be($"Program.cs:{line}");
        warning.Subjects.Should().Equal(name);
        if (feature == "")
            warning.Feature.Should().BeNullOrEmpty();
        else if (feature != null)
            warning.Feature.Should().Be(feature);
    }

    // ── An options class registered in active code in another form keeps US-8 ─

    private const string ClassProgramHeader = """
        using Microsoft.Extensions.Options;
        using Swashbuckle.AspNetCore.SwaggerGen;
        using PreprocessorNoneApi;

        var builder = WebApplication.CreateBuilder(args);

        #if SYMBOL
        builder.Services.ConfigureOptions<BranchSwaggerOptions>();
        #endif

        """;

    private const string ClassProgramFooter = """


        var app = builder.Build();
        app.Run();
        """;

    public static TheoryData<string> ActiveRegistrationsTheWalkDoesNotFollow => new()
    {
        // the examples of the review
        "builder.Services.AddSingleton(typeof(IConfigureOptions<SwaggerGenOptions>), typeof(BranchSwaggerOptions));",
        "builder.Services.Add(ServiceDescriptor.Transient<IConfigureOptions<SwaggerGenOptions>, BranchSwaggerOptions>());",
        // the type through a variable; a descriptor built by its constructor
        "var setupType = typeof(BranchSwaggerOptions); builder.Services.AddTransient(typeof(IConfigureOptions<SwaggerGenOptions>), setupType);",
        "builder.Services.Add(new ServiceDescriptor(typeof(IConfigureOptions<SwaggerGenOptions>), typeof(BranchSwaggerOptions), ServiceLifetime.Singleton));",
        // the class written as a verbatim identifier (the example of the review), in a descriptor
        "builder.Services.AddSingleton(typeof(IConfigureOptions<SwaggerGenOptions>), typeof(@BranchSwaggerOptions));",
        "builder.Services.Add(ServiceDescriptor.Transient<IConfigureOptions<SwaggerGenOptions>, @BranchSwaggerOptions>());",
    };

    [Theory]
    [MemberData(nameof(ActiveRegistrationsTheWalkDoesNotFollow))]
    public void ClassAlsoRegisteredInActiveCode_KeepsItsWarningOfUnreachedConfiguration(string activeRegistration)
    {
        var diagnostics = DiagnosticsWithProgram("none", ClassProgramHeader + activeRegistration + ClassProgramFooter);

        OfCode(diagnostics, Inactive).Should().ContainSingle(d => d.SourceLocation == "Program.cs:8")
            .Which.Subjects.Should().Equal("ConfigureOptions");
        OfCode(diagnostics, NotReached).Should().ContainSingle(d => d.Subjects.SequenceEqual(new[] { "BranchSwaggerOptions" }))
            .Which.SourceLocation.Should().Be("BranchOptions.cs:8");
    }

    [Fact]
    public void ClassOfTheSameNameInAnotherNamespace_IsNotTheClassRegisteredInTheInactiveBranch()
    {
        // The inactive branch registers Offline.BranchSwaggerOptions, registered nowhere else: no US-8 of its own.
        // PreprocessorNoneApi.BranchSwaggerOptions of the same name is registered nowhere: its US-8 stays.
        var diagnostics = DiagnosticsWithProgram("none", """
            using Microsoft.Extensions.Options;
            using Swashbuckle.AspNetCore.SwaggerGen;

            var builder = WebApplication.CreateBuilder(args);

            #if SYMBOL
            builder.Services.ConfigureOptions<Offline.BranchSwaggerOptions>();
            #endif

            var app = builder.Build();
            app.Run();

            namespace Offline
            {
                public sealed class BranchSwaggerOptions : IConfigureOptions<SwaggerGenOptions>
                {
                    public void Configure(SwaggerGenOptions c) { }
                }
            }
            """);

        OfCode(diagnostics, Inactive).Should().ContainSingle(d => d.SourceLocation == "Program.cs:7");
        var notReached = OfCode(diagnostics, NotReached).Where(d => d.Subjects.SequenceEqual(new[] { "BranchSwaggerOptions" })).ToList();
        notReached.Should().ContainSingle().Which.SourceLocation.Should().Be("BranchOptions.cs:8");
    }

    [Fact]
    public void ClassOfTheInactiveBranchDerivedFromAnActiveOptionsClass_IsARegistrationOfItsOptions()
    {
        // The base class is registered only through the class of the inactive branch: US-7, no US-8 of its own.
        var diagnostics = DiagnosticsWithProgram("none", """
            using Microsoft.Extensions.Options;

            var builder = WebApplication.CreateBuilder(args);

            #if SYMBOL
            builder.Services.ConfigureOptions<DebugJsonSetup>();
            #endif

            var app = builder.Build();
            app.Run();

            abstract class JsonSetupBase : IConfigureOptions<Microsoft.AspNetCore.Mvc.JsonOptions>
            {
                public virtual void Configure(Microsoft.AspNetCore.Mvc.JsonOptions o) { }
            }

            #if SYMBOL
            sealed class DebugJsonSetup : JsonSetupBase { }
            #endif
            """);

        var warning = OfCode(diagnostics, Inactive).Should().ContainSingle().Subject;
        warning.SourceLocation.Should().Be("Program.cs:6");
        warning.Subjects.Should().Equal("ConfigureOptions");
        warning.Feature.Should().Be("json");
        OfCode(diagnostics, NotReached).Should().NotContain(d => d.Subjects.Contains("JsonSetupBase"));
    }

    // ── The package check yields to US-7 only without an active candidate ───

    private const string PackageProgramHeader = """
        using Microsoft.OpenApi;

        var builder = WebApplication.CreateBuilder(args);

        #if SYMBOL
        builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo { Title = "Symbol", Version = "1.0" }));
        #endif

        """;

    /// <summary>
    /// The statement of line 8, the declarations, the file they stand in (Program.cs: after the program;
    /// BranchOptions.cs: appended to it), and the place of the package check (<see langword="null"/>: not asserted).
    /// </summary>
    public static TheoryData<string, string, string, string?> ActivePackageCandidates => new()
    {
        // the examples of the review: an extension of a library in the entry point; an unreached AddSwaggerGen()
        { "builder.Services.AddApiSwagger();", "", "Program.cs", "Program.cs:8" },
        { "", "public static class SwaggerSetup { public static void Register(IServiceCollection services) => services.AddSwaggerGen(); }", "Program.cs", null },
        // an unreached AddSwaggerGen() and AddSwaggerGen with a delegate in another file of the build: the check
        // stands at the entry point, beside the warning of the inactive branch
        { "", "public static class SwaggerSetup { public static void Register(IServiceCollection services) => services.AddSwaggerGen(); }", "BranchOptions.cs", null },
        { "", "public static class SwaggerSetup { public static void Register(IServiceCollection services) => services.AddSwaggerGen(c => c.SwaggerDoc(\"lib\", new OpenApiInfo { Title = \"Lib\", Version = \"1\" })); }", "BranchOptions.cs", null },
        // an uncalled local function with AddSwaggerGen()
        { "static void Uncalled(IServiceCollection s) => s.AddSwaggerGen();", "", "Program.cs", null },
    };

    [Theory]
    [MemberData(nameof(ActivePackageCandidates))]
    public void PackageWithAnActiveCandidateBesidesTheInactiveBranch_KeepsThePackageWarning(string statement, string declarations, string file, string? place)
    {
        var program = PackageProgramHeader + statement + "\n\nvar app = builder.Build();\napp.Run();\n\n" + (file == "Program.cs" ? declarations + "\n" : "");
        var diagnostics = DiagnosticsWithProgram("none", program, file == "Program.cs" ? "" : "\n" + declarations + "\n");

        OfCode(diagnostics, Inactive).Should().Contain(d => d.SourceLocation == "Program.cs:6" && d.Subjects.SequenceEqual(new[] { "AddSwaggerGen" }));
        var package = OfCode(diagnostics, NotReached).Should().ContainSingle(d => d.Subjects.SequenceEqual(new[] { "Swashbuckle.AspNetCore.SwaggerGen" })).Subject;
        if (place != null)
            package.SourceLocation.Should().Be(place);
    }

    /// <summary>A call of the entry point, and the method of the project it calls, appended to BranchOptions.cs.</summary>
    public static TheoryData<string, string> ProjectMethodsWithTheOnlyRegistrationInAnInactiveBranch => new()
    {
        // the example of the review: an extension of the project the walk enters
        { "builder.Services.AddApiSwagger();", """
            public static class SwaggerSetup
            {
                public static IServiceCollection AddApiSwagger(this IServiceCollection services)
                {
            #if SYMBOL
                    services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo { Title = "Symbol", Version = "1.0" }));
            #endif
                    return services;
                }
            }
            """ },
        // a static method of the project
        { "SwaggerSetup.RegisterSwagger(builder.Services);", """
            public static class SwaggerSetup
            {
                public static void RegisterSwagger(IServiceCollection services)
                {
            #if SYMBOL
                    services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo { Title = "Symbol", Version = "1.0" }));
            #endif
                }
            }
            """ },
    };

    [Theory]
    [MemberData(nameof(ProjectMethodsWithTheOnlyRegistrationInAnInactiveBranch))]
    public void ProjectMethodWhoseOnlyRegistrationIsInAnInactiveBranch_IsNotACandidateOfThePackageCheck(string call, string declarations)
    {
        var program = "using PreprocessorNoneApi;\n\nvar builder = WebApplication.CreateBuilder(args);\n\n" + call + "\n\nvar app = builder.Build();\napp.Run();\n";
        var diagnostics = DiagnosticsWithProgram("none", program, "\n" + declarations + "\n");

        OfCode(diagnostics, Inactive).Should().Contain(d => d.SourceLocation!.StartsWith("BranchOptions.cs:", StringComparison.Ordinal)
                                                         && d.Subjects.SequenceEqual(new[] { "AddSwaggerGen" }));
        OfCode(diagnostics, NotReached).Should().NotContain(d => d.Subjects.Contains("Swashbuckle.AspNetCore.SwaggerGen"));
    }

    /// <summary>A method of the project named as a registration of the package, not reached, appended to BranchOptions.cs.</summary>
    public static TheoryData<string> UnreachedProjectMethodsOfThePackageName => new()
    {
        // the example of the review: a static method
        """
        public static class Tooling
        {
            public static void Run() => AddSwaggerGen();
            private static void AddSwaggerGen() { }
        }
        """,
        // an instance method
        """
        public sealed class Fake
        {
            public void AddSwaggerGen() { }
            public static void Run() => new Fake().AddSwaggerGen();
        }
        """,
    };

    [Theory]
    [MemberData(nameof(UnreachedProjectMethodsOfThePackageName))]
    public void UnreachedProjectMethodOfThePackageName_IsNotACandidateOfThePackageCheck(string declarations)
    {
        var program = PackageProgramHeader + "\nvar app = builder.Build();\napp.Run();\n";
        var diagnostics = DiagnosticsWithProgram("none", program, "\n" + declarations + "\n");

        OfCode(diagnostics, Inactive).Should().Contain(d => d.SourceLocation == "Program.cs:6" && d.Subjects.SequenceEqual(new[] { "AddSwaggerGen" }));
        OfCode(diagnostics, NotReached).Should().NotContain(d => d.Subjects.Contains("Swashbuckle.AspNetCore.SwaggerGen"));
    }
}
