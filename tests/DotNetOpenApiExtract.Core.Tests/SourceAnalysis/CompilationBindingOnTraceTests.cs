using AwesomeAssertions;
using DotNetOpenApiExtract.Core.Diagnostics;
using DotNetOpenApiExtract.Core.Tests.Harness;
using Xunit;

namespace DotNetOpenApiExtract.Core.Tests.SourceAnalysis;

/// <summary>
/// The compilation binds what the build bound, seen through the values the trace gives (US-1, ИНВ-3,
/// ИНВ-4): the overload the build called, a constant of a package, a target-typed creation, and no
/// <c>source.references-incomplete</c> on a full input; on an input without one package, the links the
/// syntax proves keep their values (ПР-8).
/// </summary>
public class CompilationBindingOnTraceTests
{
    [Fact]
    public void OverloadOfTheServiceCollection_IsTheOneApplied()
    {
        // M021 (а): with the target assembly in the references CS0121 would remove the symbol and the syntax
        // would see two declarations — no scheme; with the folder of the build the overload binds.
        var (document, _) = TraceBuild.Fixture("ReferencesFormsApi");

        TraceBuild.SchemeNames(document).Should().Contain("A_ServiceCollection").And.NotContain("A_MvcBuilder");
    }

    [Fact]
    public void ConstantOfAPackageInAnotherFile_GivesItsValue()
    {
        // M021 (б): JwtBearerDefaults.AuthenticationScheme in the extension of another file is "Bearer".
        var (document, _) = TraceBuild.Fixture("ReferencesFormsApi");

        TraceBuild.Text(document, "/components/securitySchemes/Bearer/scheme").Should().Be("bearer");
    }

    [Fact]
    public void TargetTypedCreationInAHelper_GivesTheFieldsOfTheInfo()
    {
        // M021 (в)
        var (document, _) = TraceBuild.Fixture("TargetTypedInfoApi");

        TraceBuild.Text(document, "/info/title").Should().Be("Target Typed Info");
        TraceBuild.Text(document, "/info/license/name").Should().Be("Target Typed Info License");
    }

    [Theory]
    [InlineData("ConfigFormsApi")]
    [InlineData("SwaggerSetupApi")]
    [InlineData("VersionedApi")]
    [InlineData("NoImplicitUsingsApi")]
    public void FullInput_GivesNoAggregateOfBinding(string fixture)
    {
        // M021 (г)
        var (_, diagnostics) = TraceBuild.Fixture(fixture);

        diagnostics.Should().NotContain(d => d.Code == ExtractionDiagnosticCodes.SourceReferencesIncomplete);
    }

    [Fact]
    public void MissingOpenApiAssembly_KeepsWhatTheSyntaxProves()
    {
        // M112, the input of M015: (1) the bound overload applies, (2) the one declaration of ConfigureDocs gives
        // its field of the info, (3) and (4) give nothing.
        var dll = TestPaths.FixtureDll("ReferencesFormsApi");
        using var output = BuildOutputVariants.CopyOf(dll).WithoutFile("Microsoft.AspNetCore.OpenApi.dll");

        var (document, _) = ConfigFormsBuild.Build(output.AssemblyPath, BuildOutputVariants.ProjectDirectory(dll));

        TraceBuild.SchemeNames(document).Should().Contain("A_ServiceCollection").And.NotContain(["A_MvcBuilder", "A_Tuned", "A_TuneTwiceFirst", "A_TuneTwiceSecond"]);
        TraceBuild.Text(document, "/info/title").Should().Be("Configured Docs");
    }
}
