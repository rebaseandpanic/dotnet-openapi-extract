using AwesomeAssertions;
using DotNetOpenApiExtract.Core.Diagnostics;
using DotNetOpenApiExtract.Core.Tests.Harness;
using Xunit;

namespace DotNetOpenApiExtract.Core.Tests.SourceAnalysis.Configuration;

/// <summary>
/// The path of degradation (US-1, ПР-8): a link is proved by its symbol, else by the syntax, and only the
/// rest is not applied for binding; the inputs that are missing and the calls not applied because of them
/// are named in the one <c>source.references-incomplete</c> of the extraction (ПР-9).
/// </summary>
public class ReferencesIncompleteTests
{
    private static readonly string ReferencesFormsDll = TestPaths.FixtureDll("ReferencesFormsApi");

    private static string ProjectDirectory => BuildOutputVariants.ProjectDirectory(ReferencesFormsDll);

    [Fact]
    public void MissingOpenApiAssembly_NamesOnlyTheCallsTheBindingLeftUnproved()
    {
        using var output = BuildOutputVariants.CopyOf(ReferencesFormsDll).WithoutFile("Microsoft.AspNetCore.OpenApi.dll");

        var diagnostics = WalkHarness.Build(output.AssemblyPath, ProjectDirectory);

        // (1) the bound overload and (2) the one declaration of ConfigureDocs are proved: no warning, no
        // name. (3) Tune and Shape fit two declarations each, under the registration AddOpenApi that does
        // not bind: their bodies are named — the info of their built-in transformers and their Swagger calls. (4) the virtual call on an unknown receiver keeps its own reason.
        var aggregate = diagnostics.ReferencesIncomplete().Should().ContainSingle().Subject;
        aggregate.SourceLocation.Should().BeNull();
        aggregate.Feature.Should().BeNullOrEmpty();
        aggregate.Subjects.Should().Equal("Microsoft.AspNetCore.OpenApi", "AddDocumentTransformer", "AddSecurityDefinition", "SwaggerDoc");

        var notApplied = diagnostics.NotApplied().Should().ContainSingle().Subject;
        notApplied.SourceLocation.Should().Be("Program.cs:23");
        notApplied.Subjects[0].Should().Be("unknown-receiver");
    }

    [Fact]
    public void FullInput_GivesNoAggregate()
    {
        var diagnostics = WalkHarness.Build(ReferencesFormsDll);

        diagnostics.ReferencesIncomplete().Should().BeEmpty();
    }

    [Theory]
    [InlineData(new[] { "Swashbuckle.AspNetCore.SwaggerGen.dll" }, new[] { "Swashbuckle.AspNetCore.SwaggerGen" })]
    [InlineData(new[] { "Microsoft.OpenApi.dll" }, new[] { "Microsoft.OpenApi" })]
    [InlineData(new[] { "Microsoft.AspNetCore.OpenApi.dll" }, new[] { "Microsoft.AspNetCore.OpenApi" })]
    [InlineData(new[] { "Microsoft.AspNetCore.OpenApi.dll", "Swashbuckle.AspNetCore.SwaggerGen.dll" },
                new[] { "Swashbuckle.AspNetCore.SwaggerGen", "Microsoft.AspNetCore.OpenApi" })]
    public void MissingConfigurationAssemblies_GiveOneAggregateNamingThem(string[] files, string[] inputs)
    {
        foreach (var input in inputs)
            WalkHarness.References(ReferencesFormsDll, input).Should().BeTrue($"the fixture must reference {input}");
        using var output = BuildOutputVariants.CopyOf(ReferencesFormsDll);
        foreach (var file in files)
            output.WithoutFile(file);

        var diagnostics = WalkHarness.Build(output.AssemblyPath, ProjectDirectory);

        var aggregate = diagnostics.ReferencesIncomplete().Should().ContainSingle().Subject;
        aggregate.Subjects.Take(inputs.Length).Should().Equal(inputs);
        aggregate.Subjects.Should().NotContain("AddOpenApi", "the registration AddOpenApi is proved by its name on the host collection");
    }

    [Fact]
    public void UnreadableConfigurationAssembly_CountsAsAnInput()
    {
        using var output = BuildOutputVariants.CopyOf(ReferencesFormsDll).WithUnreadableFile("Swashbuckle.AspNetCore.SwaggerGen.dll");

        var diagnostics = WalkHarness.Build(output.AssemblyPath, ProjectDirectory);

        diagnostics.ReferencesIncomplete().Should().ContainSingle()
            .Which.Subjects[0].Should().Be("Swashbuckle.AspNetCore.SwaggerGen");
    }

    [Fact]
    public void MissingOtherPackageAssembly_GivesNoAggregate()
    {
        WalkHarness.References(ReferencesFormsDll, "Newtonsoft.Json").Should().BeTrue("the fixture must reference Newtonsoft.Json");
        using var output = BuildOutputVariants.CopyOf(ReferencesFormsDll).WithoutFile("Newtonsoft.Json.dll");

        var diagnostics = WalkHarness.Build(output.AssemblyPath, ProjectDirectory);

        diagnostics.ReferencesIncomplete().Should().BeEmpty();
    }

    [Fact]
    public void ImplicitUsingsFileMissing_GivesOneAggregate()
    {
        using var root = BuildOutputVariants.SourceRootCopy(ReferencesFormsDll, withObj: false);

        var diagnostics = WalkHarness.Build(ReferencesFormsDll, root.Path);

        diagnostics.ReferencesIncomplete().Should().ContainSingle()
            .Which.Subjects.Should().Contain("ReferencesFormsApi.GlobalUsings.g.cs");
    }

    [Fact]
    public void BindingErrorOnAConfigurationCall_IsTheInput_AndAnotherUnprovedCallKeepsItsReason()
    {
        using var root = BuildOutputVariants.SourceRootCopy(ReferencesFormsDll, withObj: true);
        var programPath = Path.Combine(root.Path, "Program.cs");
        var program = File.ReadAllText(programPath).Replace("var app = builder.Build();", """
            builder.Services.AddSwaggerGen(c =>
            {
                MissingHelper.Prepare(c).SwaggerDoc("broken", new OpenApiInfo { Title = "Broken", Version = "1.0" });
                c.TuneTwice();
            });

            var app = builder.Build();
            """);
        File.WriteAllText(programPath, program);
        var controllerPath = Path.Combine(root.Path, "Controllers", "ItemsController.cs");
        File.WriteAllText(controllerPath, File.ReadAllText(controllerPath).Replace("ItemId = id", "ItemId = MissingCounter.Next(id)"));

        var diagnostics = WalkHarness.Build(ReferencesFormsDll, root.Path);

        diagnostics.Where(d => d.Code == ExtractionDiagnosticCodes.SourceFileChangedSinceBuild)
            .Select(d => d.Subjects.Single())
            .Should().BeEquivalentTo(["Program.cs", "Controllers/ItemsController.cs"]);
        diagnostics.ReferencesIncomplete().Should().ContainSingle()
            .Which.Subjects.Should().Equal("MissingHelper", "SwaggerDoc");
        diagnostics.NotApplied().At(WalkHarness.ProgramLine(program, "c.TuneTwice()")).Should().ContainSingle()
            .Which.Subjects[0].Should().Be("ambiguous-declarations");
    }

    [Fact]
    public void ApiExplorerSettingUnderAnUnboundRegistration_IsNamedInTheAggregate()
    {
        // ПР-9: links not proved for binding are gathered in the one references-incomplete, for every area;
        // a field of ApiExplorerOptions does not also give api-version.setting-not-static.
        var program = """
            using Asp.Versioning.ApiExplorer;

            var builder = WebApplication.CreateBuilder(args);
            MissingVersioning.Start(builder.Services).AddApiExplorer(o => o.SubstitutionFormat = "VV");
            builder.Build().Run();
            """;

        var diagnostics = WalkHarness.BuildWithProgram(TestPaths.FixtureDll("EarlyReadApi"), program);

        diagnostics.Should().NotContain(d => d.Code == ExtractionDiagnosticCodes.ApiVersionSettingNotStatic);
        diagnostics.ReferencesIncomplete().Should().ContainSingle()
            .Which.Subjects.Should().Equal("MissingVersioning", "AddApiExplorer");
    }

    [Fact]
    public void BindingErrorInAnArgument_IsAttributedToTheCall()
    {
        // ПР-8: a call left unproved because an error of the binding class stands in its arguments is not
        // applied for binding, not for the reason of its kind.
        var program = WalkHarness.ProgramHeader + """
            builder.Services.AddSwaggerGen(c => c.Twice(MissingCounter.Next()));
            builder.Build().Run();

            static class TwiceFirst
            {
                public static void Twice(this SwaggerGenOptions c, int n) =>
                    c.AddSecurityDefinition("V_First", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-V1" });
            }

            static class TwiceSecond
            {
                public static void Twice(this SwaggerGenOptions c, int n) =>
                    c.AddSecurityDefinition("V_Second", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-V2" });
            }
            """;

        var diagnostics = WalkHarness.BuildWithProgram(ConditionalFormsFixture.Dll, program);

        diagnostics.NotApplied().Should().BeEmpty();
        diagnostics.ReferencesIncomplete().Should().ContainSingle()
            .Which.Subjects.Should().Equal("MissingCounter", "AddSecurityDefinition");
    }
}
