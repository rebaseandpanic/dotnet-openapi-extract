using AwesomeAssertions;
using DotNetOpenApiExtract.Core.Diagnostics;
using DotNetOpenApiExtract.Core.Tests.SourceAnalysis.Configuration;
using Xunit;
using static DotNetOpenApiExtract.Core.Tests.SourceAnalysis.Configuration.WalkHarness;

namespace DotNetOpenApiExtract.Core.Tests.SourceAnalysis;

/// <summary>
/// The consumers apply what the emitter warns of as not applied, and nothing else (SC-002, US-9, ПР-3,
/// ПР-7, ПР-9): the values of a conditional form stay out of the document, with and without the PDB, an
/// early read leaves the fields of its options type unknown with one warning of the area and no code of
/// the area, a transformer that is not read gives its warning of the info, and every warning of the
/// corpus is the one unit the map of the diagnostics gives.
/// </summary>
public class ConditionalConfigurationTests
{
    private static readonly string Dll = ConditionalFormsFixture.Dll;

    private static readonly string[] Codes =
    [
        ExtractionDiagnosticCodes.DocumentConfigurationNotApplied,
        ExtractionDiagnosticCodes.DocumentConfigurationNotInEntryPoint,
        ExtractionDiagnosticCodes.SourceReferencesIncomplete,
        ExtractionDiagnosticCodes.DocumentMetadataNotStatic,
        ExtractionDiagnosticCodes.SecuritySchemeNotStatic,
        ExtractionDiagnosticCodes.SecuritySchemeFieldNotStatic,
        ExtractionDiagnosticCodes.JsonOptionsNonLiteralSetting,
        ExtractionDiagnosticCodes.SecurityRequirementsMayComeFromFilter,
    ];

    // =========================================================================
    // Early read (M052)
    // =========================================================================

    [Theory]
    [InlineData("EarlyReadApi", "E_BeforeRead", "E_AfterRead", "Program.cs", "BuildServiceProvider()")]
    [InlineData("EarlyOptionsValueApi", "V_BeforeRead", "V_AfterRead", "Startup.cs", "_swaggerOptions.Value")]
    public void EarlyReadOfSwaggerGenOptions_LeavesTheirFieldsUnknown_OneWarningPerArea(
        string fixture, string before, string after, string file, string read)
    {
        var (document, diagnostics) = TraceBuild.Fixture(fixture);

        // (а) the info and the schemes are unknown, those set after the read too.
        TraceBuild.SchemeNames(document).Should().NotContain([before, after]);
        TraceBuild.Text(document, "/info/title").Should().NotBe("Early Read").And.NotBe("Early Options Value");
        var place = TraceBuild.Line(fixture, file, read);
        diagnostics.NotApplied().Where(d => d.SourceLocation == place).Select(d => d.Feature)
            .Should().BeEquivalentTo(["info", "security"]);
        diagnostics.Should().NotContain(d => d.Code == ExtractionDiagnosticCodes.DocumentMetadataNotStatic
                                             || d.Code == ExtractionDiagnosticCodes.SecuritySchemeNotStatic);
        // The control is another options type: the JSON of the controllers, configured before the read
        // only, is applied — a type whose whole configuration ran before the read is seen complete.
        TraceBuild.At(document, "/components/schemas/AgentDto/properties/agent_id").Should().NotBeNull();
    }

    [Theory]
    [InlineData("EarlyJsonReadApi", "J_Swagger", "Program.cs", "BuildServiceProvider()")]
    [InlineData("EarlyJsonValueApi", "JV_Swagger", "Startup.cs", "_jsonOptions.Value")]
    public void EarlyReadOfJsonOptions_LeavesThePolicyUnknown_OneWarningOfJson(string fixture, string scheme, string file, string read)
    {
        var (document, diagnostics) = TraceBuild.Fixture(fixture);

        // (б) the policy of the controllers is the default one; one warning, no code of JSON.
        TraceBuild.At(document, "/components/schemas/ItemDto/properties/itemId").Should().NotBeNull();
        diagnostics.NotApplied().Should().ContainSingle(d => d.Feature == "json")
            .Which.SourceLocation.Should().Be(TraceBuild.Line(fixture, file, read));
        diagnostics.Should().NotContain(d => d.Code == ExtractionDiagnosticCodes.JsonOptionsNonLiteralSetting);
        // The schemes of SwaggerGenOptions, another type, are in the document.
        TraceBuild.SchemeNames(document).Should().Contain(scheme);
    }

    // =========================================================================
    // Transformers (M053)
    // =========================================================================

    [Fact]
    public void TransformerFormsThatAreNotRead_GiveAWarningOfTheInfoEach_AndOfTheFilters()
    {
        var (_, diagnostics) = TraceBuild.Fixture("TransformerFormsApi");

        var info = diagnostics.NotApplied().Where(d => d.Feature == "info").ToList();
        info.Select(d => d.SourceLocation).Should().BeEquivalentTo(
        [
            TraceBuild.Line("TransformerFormsApi", "Program.cs", "document.Info.Title = "),
            TraceBuild.Line("TransformerFormsApi", "Program.cs", "AddDocumentTransformer<InfoTransformer>()"),
            TraceBuild.Line("TransformerFormsApi", "Program.cs", "AddDocumentTransformer(new InfoTransformer())"),
        ]);
        info.Should().OnlyContain(d => d.Subjects[0] == "unreadable-transformer");
        // No global requirement is read: each transformer may set them.
        diagnostics.Where(d => d.Code == ExtractionDiagnosticCodes.SecurityRequirementsMayComeFromFilter).Should().HaveCount(3);
    }

    [Fact]
    public void TransformerWithReadRequirements_GivesOnlyTheWarningOfTheInfo()
    {
        // SC-002, ИНВ-1 (з): a transformer type is not read — one warning of the info at it; a global
        // requirement is read, so the warning of the security about filters is not given.
        var program = """
            using Microsoft.AspNetCore.OpenApi;
            using Microsoft.OpenApi;
            using Swashbuckle.AspNetCore.SwaggerGen;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers();
            builder.Services.AddSwaggerGen(c =>
            {
                c.AddSecurityDefinition("A", Scheme("X-A"));
                c.AddSecurityRequirement(document => new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("A", document)] = [] });
            });
            builder.Services.AddOpenApi(o => o.AddDocumentTransformer<Transformer>()); // transformer
            var app = builder.Build();
            app.MapControllers();
            app.Run();

            sealed class Transformer : IOpenApiDocumentTransformer
            {
                public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken) =>
                    Task.CompletedTask;
            }
            """;

        var (document, diagnostics) = TraceBuild.WithProgram(TestPaths.FixtureDll("ReferencesFormsApi"), program);

        // SC-002 (Р16): exactly one warning — the info at the transformer — and the requirement of A is written.
        diagnostics.NotApplied().Select(d => (d.SourceLocation, d.Feature)).Should().Equal((ProgramLine(program, "// transformer"), "info"));
        diagnostics.Should().NotContain(d => d.Code == ExtractionDiagnosticCodes.SecurityRequirementsMayComeFromFilter);
        TraceBuild.Requirements(document).Should().ContainSingle().Which.Should().Equal("A");
    }

    // =========================================================================
    // The units of the corpus (M060)
    // =========================================================================

    [Fact]
    public void FailureCorpus_GivesExactlyTheUnitsOfTheMap()
    {
        // ИНВ-2, SC-002: every place of a conditional form of ConditionalFormsApi gives one warning of the
        // security; the choice of the delegate and the two arguments chosen by a condition give one each,
        // the SwaggerDoc choice of the info; nothing else of the codes of the configuration.
        var (_, diagnostics) = TraceBuild.Fixture("ConditionalFormsApi");

        string[] security =
        [
            "Program.cs:24", "Program.cs:32", "Program.cs:46", "Program.cs:62", "Program.cs:76", "Program.cs:89",
            "Program.cs:106", "Program.cs:120", "Program.cs:129", "Program.cs:139", "Program.cs:151",
            "ConditionalSetup.cs:14", "ConditionalSetup.cs:33", "Program.cs:169", "Program.cs:188", "Program.cs:205",
            "Program.cs:220", "Program.cs:228",
        ];
        var expected = security.Select(p => $"{ExtractionDiagnosticCodes.DocumentConfigurationNotApplied}|{p}|security")
            .Append($"{ExtractionDiagnosticCodes.DocumentConfigurationNotApplied}|Program.cs:225|info");

        diagnostics.Where(d => Codes.Contains(d.Code)).Select(d => $"{d.Code}|{d.SourceLocation}|{d.Feature}")
            .Should().BeEquivalentTo(expected);
    }

    // =========================================================================
    // One trace per context (M064)
    // =========================================================================

    [Fact]
    public void ParallelExtractions_EachMatchItsOwnReference()
    {
        var results = new (System.Text.Json.Nodes.JsonNode Document, IReadOnlyList<ExtractionDiagnostic> Diagnostics)[3];
        Parallel.Invoke(
            () => results[0] = TraceBuild.Fixture("TraversalFormsApi"),
            () => results[1] = TraceBuild.Fixture("ConditionalFormsApi"));
        results[2] = TraceBuild.Fixture("TraversalFormsApi");

        TraceBuild.SchemeNames(results[0].Document).Should().Contain(["F_Extension", "F_DelegateChain"]).And.NotContain("C_Unconditional");
        TraceBuild.SchemeNames(results[1].Document).Should().Equal("C_Unconditional");
        TraceBuild.SchemeNames(results[2].Document).Should().Equal(TraceBuild.SchemeNames(results[0].Document));
    }

    // =========================================================================
    // A value chosen by a condition (M104)
    // =========================================================================

    public static TheoryData<string> ChosenValues => new()
    {
        "flag ? first : second",
        "flag switch { true => first, _ => second }",
        "maybe ?? first",
        "(InfoOf(maybe)?.Info)",
    };

    [Theory]
    [MemberData(nameof(ChosenValues))]
    public void RegistrationWithAChosenArgument_GivesNeitherValueAndOneWarning(string choice)
    {
        var program = ProgramHeader + $$"""
            var first = new OpenApiInfo { Title = "First", Version = "1" };
            var second = new OpenApiInfo { Title = "Second", Version = "1" };
            OpenApiInfo? maybe = flag ? null : first;
            builder.Services.AddSwaggerGen(c =>
            {
                c.SwaggerDoc("v1", {{choice}}); // choice
                c.AddSecurityDefinition("Kept", Scheme("X-Kept"));
            });
            builder.Build().Run();

            static Holder? InfoOf(OpenApiInfo? info) => info == null ? null : new Holder(info);
            sealed record Holder(OpenApiInfo Info);
            """;

        var (document, diagnostics) = TraceBuild.WithProgram(Dll, program);

        TraceBuild.Text(document, "/info/title").Should().NotBe("First").And.NotBe("Second");
        diagnostics.NotApplied().Should().ContainSingle().Which.SourceLocation.Should().Be(ProgramLine(program, "// choice"));
        TraceBuild.SchemeNames(document).Should().Contain("Kept");
    }

    [Fact]
    public void FieldChosenByACondition_IsNotStatic_TheRegistrationIsApplied()
    {
        var program = ProgramHeader + """
            builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo { Title = flag ? "A" : "B", Version = "1" }));
            builder.Build().Run();
            """;

        var (document, diagnostics) = TraceBuild.WithProgram(Dll, program);

        TraceBuild.Text(document, "/info/version").Should().Be("1");
        TraceBuild.Text(document, "/info/title").Should().NotBe("A").And.NotBe("B");
        diagnostics.Should().ContainSingle(d => d.Code == ExtractionDiagnosticCodes.DocumentMetadataNotStatic);
        diagnostics.NotApplied().Should().BeEmpty();
    }

    // =========================================================================
    // Conditional forms on the side of the consumers (M114)
    // =========================================================================

    [Fact]
    public void ConditionalForms_GiveNoValue_WithAndWithoutThePdb()
    {
        var withPdb = TraceBuild.Fixture("ConditionalFormsApi");
        var withoutPdb = TraceBuild.FixtureWithoutPdb("ConditionalFormsApi");

        foreach (var (document, _) in new[] { withPdb, withoutPdb })
        {
            // None of the schemes of the conditional forms, nor of ConfigureDevelopment / ConfigureProduction;
            // the unconditional one is there.
            TraceBuild.SchemeNames(document).Should().Equal("C_Unconditional");
            TraceBuild.Text(document, "/info/title").Should().NotBe("Development").And.NotBe("Production");
        }

        static IEnumerable<string> Keys(IEnumerable<ExtractionDiagnostic> diagnostics) =>
            diagnostics.NotApplied().Select(d => $"{d.SourceLocation}|{d.Feature}|{string.Join(",", d.Subjects)}");
        Keys(withoutPdb.Diagnostics).Should().BeEquivalentTo(Keys(withPdb.Diagnostics));
    }
}
