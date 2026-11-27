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

    public static TheoryData<string, string> ConditionalForms => new()
    {
        // form → the place of the branch, as written in the fixture
        { "if branch", "Program.cs:24" },
        { "else branch", "Program.cs:32" },
        { "case label", "Program.cs:46" },
        { "arm of a switch expression", "Program.cs:62" },
        { "arm of the conditional operator", "Program.cs:76" },
        { "loop body", "Program.cs:89" },
        { "catch block", "Program.cs:106" },
        { "right side of &&", "Program.cs:120" },
        { "right side of ||", "Program.cs:129" },
        { "right side of ??", "Program.cs:139" },
        { "conditional access", "Program.cs:151" },
        { "after a conditional return", "ConditionalSetup.cs:14" },
        { "after a conditional throw", "ConditionalSetup.cs:33" },
        { "after a conditional break", "Program.cs:169" },
        { "after a conditional continue", "Program.cs:188" },
        { "after a conditional goto", "Program.cs:205" },
    };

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
    public void UnconditionalRegistration_GivesNoWarning()
    {
        conditional.WithPdb.NotApplied().Should().NotContain(d => d.SourceLocation == "Program.cs:10" || d.SourceLocation == "Program.cs:12");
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
}
