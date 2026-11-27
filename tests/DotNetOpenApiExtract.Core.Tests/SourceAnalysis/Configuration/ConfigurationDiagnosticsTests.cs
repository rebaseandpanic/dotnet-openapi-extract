using AwesomeAssertions;
using DotNetOpenApiExtract.Core.Diagnostics;
using DotNetOpenApiExtract.Core.Tests.Harness;
using Xunit;
using static DotNetOpenApiExtract.Core.Tests.SourceAnalysis.Configuration.WalkHarness;

namespace DotNetOpenApiExtract.Core.Tests.SourceAnalysis.Configuration;

/// <summary>The ConditionalFormsApi fixture built with its PDB, and the same output without it.</summary>
public sealed class ConditionalFormsFixture
{
    public static readonly string Dll = TestPaths.FixtureDll("ConditionalFormsApi");

    public ConditionalFormsFixture()
    {
        WithPdb = Build(Dll);
        WithoutPdb = Build(OutputWithoutPdb.Of(Dll), BuildOutputVariants.ProjectDirectory(Dll));
    }

    public IReadOnlyList<ExtractionDiagnostic> WithPdb { get; }

    public IReadOnlyList<ExtractionDiagnostic> WithoutPdb { get; }
}

/// <summary>The CallGraphApi fixture: repeated calls, a deep graph, recursion.</summary>
public sealed class CallGraphFixture
{
    public CallGraphFixture() => Diagnostics = Build(TestPaths.FixtureDll("CallGraphApi"));

    public IReadOnlyList<ExtractionDiagnostic> Diagnostics { get; }
}

/// <summary>
/// The warnings of ПР-9 for configuration the walk reached but did not apply: one per unit (the decisive
/// link and the area), at the decisive link — the link of the highest priority, the first from the entry
/// point among equals — and the same on the path of degradation.
/// </summary>
public class ConfigurationDiagnosticsTests(ConditionalFormsFixture conditional, CallGraphFixture callGraph)
    : IClassFixture<ConditionalFormsFixture>, IClassFixture<CallGraphFixture>
{
    private static readonly string Dll = ConditionalFormsFixture.Dll;

    // =========================================================================
    // The unit (M022)
    // =========================================================================

    [Fact]
    public void OneBranchWithTwoActionsOfOneArea_GivesOneWarningNamingBoth()
    {
        var program = ProgramHeader + """
            builder.Services.AddSwaggerGen(c =>
            {
                if (flag) { // branch
                    c.AddSecurityDefinition("A", Scheme("X-A"));
                    c.AddSecurityRequirement(document => new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("A", document)] = [] });
                }
            });
            builder.Build().Run();
            """ + SchemeFactory;

        var notApplied = BuildWithProgram(Dll, program).NotApplied();

        var warning = notApplied.Should().ContainSingle().Subject;
        warning.SourceLocation.Should().Be(ProgramLine(program, "// branch"));
        warning.Feature.Should().Be("security");
        warning.Subjects.Should().Equal("conditional", "AddSecurityDefinition", "AddSecurityRequirement");
    }

    [Fact]
    public void OneLinkWithTwoAreas_GivesTwoWarningsAtOnePlace()
    {
        var program = ProgramHeader + """
            if (flag) { // branch
                builder.Services.AddSwaggerGen(c =>
                {
                    c.SwaggerDoc("v1", new OpenApiInfo { Title = "T", Version = "1" });
                    c.AddSecurityDefinition("B", Scheme("X-B"));
                });
            }
            builder.Build().Run();
            """ + SchemeFactory;

        var notApplied = BuildWithProgram(Dll, program).NotApplied();

        notApplied.Should().HaveCount(2);
        notApplied.Select(d => d.SourceLocation).Distinct().Should().Equal(ProgramLine(program, "// branch"));
        notApplied.Select(d => d.Feature).Should().BeEquivalentTo(["info", "security"]);
    }

    [Fact]
    public void IfAndElseOnOneLine_AreTwoUnits()
    {
        var program = ProgramHeader + """
            if (flag) builder.Services.AddSwaggerGen(c => c.AddSecurityDefinition("C1", Scheme("X-C1"))); else builder.Services.AddSwaggerGen(c => c.AddSecurityDefinition("C2", Scheme("X-C2")));
            builder.Build().Run();
            """ + SchemeFactory;

        var notApplied = BuildWithProgram(Dll, program).NotApplied();

        notApplied.Should().HaveCount(2);
        notApplied.Select(d => d.SourceLocation).Distinct().Should().Equal(ProgramLine(program, "if (flag) builder"));
        notApplied.Select(d => d.Message).Distinct().Should().HaveCount(2);
    }

    [Fact]
    public void OneNameAtTwoPlacesWithTwoReasons_GivesTwoWarnings()
    {
        var program = ProgramHeader + """
            if (flag) { builder.Services.AddSwaggerGen(c => c.AddSecurityDefinition("D", Scheme("X-D"))); } // conditional
            new ServiceCollection().AddSwaggerGen(c => c.AddSecurityDefinition("D", Scheme("X-D"))); // foreign
            builder.Build().Run();
            """ + SchemeFactory;

        var notApplied = BuildWithProgram(Dll, program).NotApplied();

        notApplied.Select(d => (d.SourceLocation, d.Subjects[0])).Should().BeEquivalentTo(
        [
            (ProgramLine(program, "// conditional"), "conditional"),
            (ProgramLine(program, "// foreign"), "foreign-collection"),
        ]);
    }

    // =========================================================================
    // The decisive link (M023)
    // =========================================================================

    [Fact]
    public void ConditionInsideAnUntracedRegistration_IsDecisive()
    {
        var program = ProgramHeader + """
            IServiceCollection other = SpareServices.Find()!;
            other.AddSwaggerGen(c =>
            {
                if (flag) { // branch
                    c.SwaggerDoc("a", new OpenApiInfo { Title = "A", Version = "1" });
                }
            });
            builder.Build().Run();
            """;

        var warning = BuildWithProgram(Dll, program).NotApplied().Should().ContainSingle().Subject;

        warning.SourceLocation.Should().Be(ProgramLine(program, "// branch"));
        warning.Subjects[0].Should().Be("conditional");
        warning.Feature.Should().Be("info");
    }

    [Fact]
    public void OuterAndNestedCondition_TheOuterIsDecisive()
    {
        var program = ProgramHeader + """
            if (flag) { // outer
                Helpers.Add(builder.Services, flag);
            }
            builder.Build().Run();

            static class Helpers
            {
                public static void Add(IServiceCollection services, bool condition)
                {
                    if (condition)
                    {
                        services.AddSwaggerGen(c => c.SwaggerDoc("b", new OpenApiInfo { Title = "B", Version = "1" }));
                    }
                }
            }
            """;

        BuildWithProgram(Dll, program).NotApplied().Should().ContainSingle()
            .Which.SourceLocation.Should().Be(ProgramLine(program, "// outer"));
    }

    [Fact]
    public void ConditionalCallOfAHelperWithAnUnknownReceiver_IsDecidedByTheCondition()
    {
        var program = ProgramHeader + """
            if (flag) { // outer
                Helpers.WithUnknown(builder.Services, flag);
            }
            builder.Build().Run();

            static class Helpers
            {
                public static void WithUnknown(IServiceCollection services, bool condition)
                {
                    SetupBase setup = condition ? new SetupDerived() : new SetupBase();
                    services.AddSwaggerGen(c => setup.Configure(c));
                }
            }

            class SetupBase
            {
                public virtual void Configure(SwaggerGenOptions c) =>
                    c.AddSecurityDefinition("E", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-E" });
            }

            sealed class SetupDerived : SetupBase
            {
                public override void Configure(SwaggerGenOptions c) =>
                    c.AddSecurityDefinition("E", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-E2" });
            }
            """;

        var warning = BuildWithProgram(Dll, program).NotApplied().Should().ContainSingle().Subject;

        warning.SourceLocation.Should().Be(ProgramLine(program, "// outer"));
        warning.Subjects[0].Should().Be("conditional");
    }

    // =========================================================================
    // Conditional forms (M024, M026)
    // =========================================================================

    /// <summary>Each conditional form of the fixture and the place of its branch, as written in the fixture.</summary>
    private static readonly (string Form, string Place)[] Forms =
    [
        ("if branch", "Program.cs:24"),
        ("else branch", "Program.cs:32"),
        ("case label", "Program.cs:46"),
        ("arm of a switch expression", "Program.cs:62"),
        ("arm of the conditional operator", "Program.cs:76"),
        ("loop body", "Program.cs:89"),
        ("catch block", "Program.cs:106"),
        ("right side of &&", "Program.cs:120"),
        ("right side of ||", "Program.cs:129"),
        ("right side of ??", "Program.cs:139"),
        ("conditional access", "Program.cs:151"),
        ("after a conditional return", "ConditionalSetup.cs:14"),
        ("after a conditional throw", "ConditionalSetup.cs:33"),
        ("after a conditional break", "Program.cs:169"),
        ("after a conditional continue", "Program.cs:188"),
        ("after a conditional goto", "Program.cs:205"),
    ];

    public static TheoryData<string, string> ConditionalForms
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var (form, place) in Forms)
                data.Add(form, place);
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(ConditionalForms))]
    public void EveryConditionalForm_GivesOneWarningAtItsPlace(string form, string place)
    {
        var warnings = conditional.WithPdb.NotApplied().At(place);

        var warning = warnings.Should().ContainSingle(form).Subject;
        warning.Feature.Should().Be("security", form);
        warning.Subjects.Should().StartWith(["conditional"], form);
        warning.Subjects.Should().Contain("AddSecurityDefinition", form);
    }

    [Fact]
    public void UnconditionalRegistration_GivesNoWarning_TheWarningsAreThoseOfTheConditionalForms()
    {
        // The warnings of the fixture are exactly those of its conditional forms (M024, M025): none is
        // left for the unconditional registration of C_Unconditional, and none of the forms is lost.
        var expected = Forms.Select(f => f.Place)
            .Concat(["Program.cs:220", "Program.cs:225", "Program.cs:228"]);

        conditional.WithPdb.NotApplied().Select(d => d.SourceLocation).Should().BeEquivalentTo(expected);
    }

    [Theory]
    [InlineData("Program.cs:11")]
    [InlineData("Program.cs:14")]
    public void UseStartupInABranch_GivesOneWarningPerAreaOfItsStartup(string branch)
    {
        var warnings = Build(TestPaths.FixtureDll("StartupBranchApi")).NotApplied().At(branch);

        warnings.Select(d => d.Feature).Should().BeEquivalentTo(["info", "security", "json"]);
        warnings.Should().OnlyContain(d => d.Subjects[0] == "conditional");
    }

    [Fact]
    public void WithoutPdb_TheConditionalWarningsAreTheSame()
    {
        static IEnumerable<string> Keys(IEnumerable<ExtractionDiagnostic> diagnostics) =>
            diagnostics.NotApplied().Select(d => $"{d.Code}|{d.SourceLocation}|{d.Feature}|{string.Join(",", d.Subjects)}");

        Keys(conditional.WithoutPdb).Should().BeEquivalentTo(Keys(conditional.WithPdb));
        Keys(conditional.WithPdb).Should().NotBeEmpty();
        conditional.WithoutPdb.ReferencesIncomplete().SelectMany(d => d.Subjects)
            .Should().NotContain(["AddSecurityDefinition", "SwaggerDoc"]);
    }

    // =========================================================================
    // A registration chosen by a condition (M025)
    // =========================================================================

    private const string ChoiceProgram = ProgramHeader + """
        var infoA = new OpenApiInfo { Title = "A", Version = "1" };
        var infoB = new OpenApiInfo { Title = "B", Version = "1" };
        OpenApiInfo? maybeInfo = SpareServices.Find() == null ? null : infoA;
        var holder = new InfoHolder();
        var mode = builder.Configuration["Mode"];
        builder.Services.AddSwaggerGen(c =>
        {
            c.SwaggerDoc("v1", (flag ? infoA : infoB)); // parenthesized
            c.SwaggerDoc("v2", (OpenApiInfo)(mode switch { "a" => infoA, _ => infoB })); // cast switch
            c.SwaggerDoc("v3", maybeInfo ?? infoB); // coalesce
            c.SwaggerDoc("v4", holder?.Info!); // conditional access
        });
        builder.Services.Configure<SwaggerGenOptions>(flag ? Setups.Development : Setups.Production); // delegate
        builder.Build().Run();

        sealed class InfoHolder
        {
            public OpenApiInfo? Info { get; set; }
        }

        static class Setups
        {
            public static void Development(SwaggerGenOptions c) =>
                c.AddSecurityDefinition("M_Development", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-Development" });

            public static void Production(SwaggerGenOptions c) =>
                c.AddSecurityDefinition("M_Production", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-Production" });
        }
        """;

    [Theory]
    [InlineData("// parenthesized", "info", "SwaggerDoc")]
    [InlineData("// cast switch", "info", "SwaggerDoc")]
    [InlineData("// coalesce", "info", "SwaggerDoc")]
    [InlineData("// conditional access", "info", "SwaggerDoc")]
    [InlineData("// delegate", "security", "AddSecurityDefinition")]
    public void ArgumentChosenByACondition_GivesOneWarningAtTheChoice(string marker, string feature, string call)
    {
        var warnings = BuildWithProgram(Dll, ChoiceProgram).NotApplied().At(ProgramLine(ChoiceProgram, marker));

        var warning = warnings.Should().ContainSingle().Subject;
        warning.Feature.Should().Be(feature);
        warning.Subjects.Should().Equal("conditional", call);
    }

    [Fact]
    public void Jumps_ConditionLastsUntilTheLabelAndAnUnreachedStatementIsNotRead()
    {
        // ПР-3: code after a conditional goto is conditional up to its label, for every goto to it, in a
        // nested block too; code an unconditional goto jumps over is not reached; the condition of a do
        // runs only when the body did not break out.
        var program = ProgramHeader + """
            goto Skip;
            builder.Services.AddSwaggerGen(c => c.AddSecurityDefinition("J_Skipped", Scheme("X-J1")));
            Skip:
            if (flag) { goto Join; } // first goto
            if (!flag) { goto Join; }
            builder.Services.AddSwaggerGen(c => c.AddSecurityDefinition("J_Between", Scheme("X-J2")));
            Join:
            builder.Services.AddSwaggerGen(c => c.AddSecurityDefinition("J_AfterJoin", Scheme("X-J3")));
            {
                if (flag) { goto Out; } // nested goto
                builder.Services.AddSwaggerGen(c => c.AddSecurityDefinition("J_InBlock", Scheme("X-J4")));
            }
            builder.Services.AddSwaggerGen(c => c.AddSecurityDefinition("J_BeforeOut", Scheme("X-J5")));
            Out:
            builder.Services.AddSwaggerGen(c => c.AddSecurityDefinition("J_AfterOut", Scheme("X-J6")));
            do
            {
                if (flag) { break; } // do break
            } while (Helpers.Register(builder.Services));
            builder.Build().Run();
            """ + SchemeFactory + """

            static class Helpers
            {
                public static bool Register(IServiceCollection services)
                {
                    services.AddSwaggerGen(c => c.AddSecurityDefinition("J_Predicate", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-J7" }));
                    return false;
                }
            }
            """;

        var notApplied = BuildWithProgram(Dll, program).NotApplied();

        notApplied.Select(d => (d.SourceLocation, d.Subjects[0])).Should().BeEquivalentTo(
        [
            (ProgramLine(program, "// first goto"), "conditional"),
            (ProgramLine(program, "// nested goto"), "conditional"),
            (ProgramLine(program, "// do break"), "conditional"),
        ]);
    }

    [Fact]
    public void RepeatedCallsOfMethodsAndLocalFunctions_WithAnEventInTheLeaf_Finish()
    {
        // ИНВ-5: the walk ends on any source. Thirty levels of methods and of local functions, each
        // calling the next twice, with an early read in the leaf: each leaf condition gives one warning.
        // The graph stands in a registration delegate, which the reader of ApiExplorerOptions does not walk.
        var levels = new System.Text.StringBuilder();
        var functions = new System.Text.StringBuilder();
        for (var level = 1; level < 30; level++)
        {
            levels.AppendLine($"    public static void L{level:00}(SwaggerGenOptions c, IServiceCollection s) {{ L{level + 1:00}(c, s); L{level + 1:00}(c, s); }}");
            functions.AppendLine($"static void F{level:00}(SwaggerGenOptions c, IServiceCollection s) {{ F{level + 1:00}(c, s); F{level + 1:00}(c, s); }}");
        }

        var program = ProgramHeader + """
            builder.Services.AddSwaggerGen(c => Graph.L01(c, builder.Services));
            builder.Services.AddSwaggerGen(c => F01(c, builder.Services));
            builder.Build().Run();

            """ + functions + """
            static void F30(SwaggerGenOptions c, IServiceCollection s)
            {
                if (DateTime.UtcNow.Ticks > 0) { // local leaf
                    c.AddSecurityDefinition("N_Local", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-N1" });
                }
                _ = s.BuildServiceProvider();
            }

            static class Graph
            {
            """ + levels + """
                public static void L30(SwaggerGenOptions c, IServiceCollection s)
                {
                    if (DateTime.UtcNow.Ticks > 0) { // static leaf
                        c.AddSecurityDefinition("N_Static", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-N2" });
                    }
                    _ = s.BuildServiceProvider();
                }
            }
            """;

        var notApplied = BuildWithProgram(Dll, program).NotApplied();

        notApplied.Select(d => (d.SourceLocation, d.Subjects[0])).Should().BeEquivalentTo(
        [
            (ProgramLine(program, "// local leaf"), "conditional"),
            (ProgramLine(program, "// static leaf"), "conditional"),
        ]);
    }

    [Fact]
    public void CoalescingAssignmentOfASetting_IsAConditionalWrite()
    {
        // ПР-3: the right operand of ??= runs only under a condition. A setting of ApiExplorerOptions keeps
        // its unit (api-version.setting-conditional on the assignment, the field in Subjects); a JSON setting
        // gives document.configuration-not-applied with Feature json.
        var program = """
            using System.Text.Json;
            using Asp.Versioning.ApiExplorer;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddApiVersioning().AddMvc().AddApiExplorer(o => o.SubstitutionFormat ??= "VV"); // explorer
            builder.Services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy ??= JsonNamingPolicy.CamelCase); // json
            builder.Build().Run();
            """;

        var diagnostics = BuildWithProgram(TestPaths.FixtureDll("EarlyReadApi"), program);

        diagnostics.Where(d => d.Code == ExtractionDiagnosticCodes.ApiVersionSettingConditional).Should().ContainSingle()
            .Which.Should().Match<ExtractionDiagnostic>(d => d.SourceLocation == ProgramLine(program, "// explorer") && d.Subjects.Single() == "SubstitutionFormat");
        diagnostics.NotApplied().Should().ContainSingle()
            .Which.Should().Match<ExtractionDiagnostic>(d => d.SourceLocation == ProgramLine(program, "// json") && d.Feature == "json" && d.Subjects[0] == "conditional");
    }

    [Fact]
    public void NotAppliedWarning_NamesTheFlagThatSetsItsValue()
    {
        // Observability: where a CLI option sets the value, the warning names it — --naming-policy for the
        // JSON naming policy, the info options for the document info.
        var program = ProgramHeader + """
            if (flag) { // json branch
                builder.Services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower);
            }
            if (flag) { // info branch
                builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo { Title = "T", Version = "1" }));
            }
            builder.Build().Run();
            """;

        var notApplied = BuildWithProgram(Dll, program).NotApplied();

        notApplied.At(ProgramLine(program, "// json branch")).Should().ContainSingle().Which.Message.Should().Contain("--naming-policy");
        notApplied.At(ProgramLine(program, "// info branch")).Should().ContainSingle().Which.Message.Should().Contain("--title");
    }

    // =========================================================================
    // Summaries of bodies (M031)
    // =========================================================================

    [Fact]
    public void CallGraph_GivesOneWarningPerConditionalPlace()
    {
        callGraph.Diagnostics.NotApplied().Select(d => d.SourceLocation).Should().BeEquivalentTo(
        [
            "CallGraph.cs:215",   // (a) the condition of the deepest of 30 levels, each called twice
            "Program.cs:22",      // (b) the helper called in the if branch
            "Program.cs:25",      // (b) and in the else branch
            "Program.cs:32",      // (c) the helper called first under a condition, then unconditionally
            "Recursion.cs:12",    // (d) mutual recursion entered at Ping
            "Recursion.cs:30",    // (d) and at Pong
            "Recursion.cs:53",    // (e) the condition after the recursive call
        ]);
    }

    /// <summary>
    /// A Program.cs whose local functions <c>Level01</c> … <c>Level30</c> each call the next one twice;
    /// the last one runs <paramref name="leaf"/>.
    /// </summary>
    private static string LocalFunctionGraph(string leaf)
    {
        var levels = Enumerable.Range(1, 29).Select(i => $"void Level{i:00}() {{ Level{i + 1:00}(); Level{i + 1:00}(); }}");
        return ProgramHeader + "Level01();\nbuilder.Build().Run();\n\n" + string.Join("\n", levels) + "\n" + $$"""
            void Level30()
            {
            {{leaf}}
            }
            """ + SchemeFactory;
    }

    [Fact]
    public void LocalFunctionGraph_GivesOneWarningAtTheDeepestCondition()
    {
        // Ф8: the same graph of 30 levels made of local functions of the entry point, which capture the builder.
        var program = LocalFunctionGraph("""
                if (flag)
                { // deepest condition
                    builder.Services.AddSwaggerGen(c => c.AddSecurityDefinition("L_Deep", Scheme("X-L-Deep")));
                }
            """);

        var diagnostics = BuildWithProgram(Dll, program);

        diagnostics.NotApplied().Should().ContainSingle()
            .Which.SourceLocation.Should().Be(ProgramLine(program, "// deepest condition"));
    }

    [Fact]
    public void LocalFunctionGraphWithAnEarlyReadInItsLeaf_GivesOneWarningAtTheRead()
    {
        // Ф8: the leaf of the graph builds a service provider while the configuration runs and registers after
        // it (ПР-7): its definition is not applied, one warning at the read, however many times the leaf runs.
        var program = LocalFunctionGraph("""
                var provider = builder.Services.BuildServiceProvider(); // early read
                builder.Services.AddSwaggerGen(c => c.AddSecurityDefinition("E_Deep", Scheme("X-E-Deep")));
            """);

        var diagnostics = BuildWithProgram(Dll, program);

        var warning = diagnostics.NotApplied().Should().ContainSingle().Subject;
        warning.SourceLocation.Should().Be(ProgramLine(program, "// early read"));
        warning.Subjects.Should().Equal("early-read", "AddSecurityDefinition");
    }

    [Fact]
    public void GraphWhoseSecondCallGoesThroughAHelper_GivesOneWarningAtTheDeepestCondition()
    {
        // ИНВ-5 (Ф1): thirty levels, each calling the next directly and once more through a helper of its own;
        // the condition is in the last level only. The walk and the consumers finish, one warning.
        var levels = Enumerable.Range(1, 29).Select(i =>
            $"void Level{i:00}() {{ Level{i + 1:00}(); Via{i:00}(); }}\nvoid Via{i:00}() => Level{i + 1:00}();");
        var program = ProgramHeader + "Level01();\nbuilder.Build().Run();\n\n" + string.Join("\n", levels) + "\n" + """
            void Level30()
            {
                if (flag)
                { // deepest condition
                    builder.Services.AddSwaggerGen(c => c.AddSecurityDefinition("V_Deep", Scheme("X-V-Deep")));
                }
            }
            """ + SchemeFactory;

        var diagnostics = BuildWithProgram(Dll, program);

        diagnostics.NotApplied().Should().ContainSingle()
            .Which.SourceLocation.Should().Be(ProgramLine(program, "// deepest condition"));
    }
}
