using AwesomeAssertions;
using DotNetOpenApiExtract.Core.Diagnostics;
using DotNetOpenApiExtract.Core.Tests.Harness;
using Xunit;
using static DotNetOpenApiExtract.Core.Tests.SourceAnalysis.Configuration.WalkHarness;

namespace DotNetOpenApiExtract.Core.Tests.SourceAnalysis.Configuration;

/// <summary>
/// Whether a registration reaches the options of the document (ПР-5) and when options are read during the
/// configuration (ПР-7): each registration that does not, or may not, gives one warning at its place.
/// </summary>
public class OptionsBindingTests
{
    private static readonly string RegistrationScopeDll = TestPaths.FixtureDll("RegistrationScopeApi");

    [Fact]
    public void RegistrationsThatDoNotReachTheDocument_GiveOneWarningEach()
    {
        var notApplied = Build(RegistrationScopeDll).NotApplied();

        notApplied.Select(d => (d.SourceLocation, d.Feature, d.Subjects[0])).Should().BeEquivalentTo(
        [
            ("Program.cs:13", "json", "foreign-name"),               // Configure<Mvc.JsonOptions>("internal", …)
            ("Program.cs:15", "json", "unknown-applicability"),      // a name that is not a constant
            ("Program.cs:31", "security", "removed"),                // RemoveAll removes the scheme registered before it
            ("Program.cs:52", "security", "try-add"),                // TryAddEnumerable applies only when nothing is registered
            ("Program.cs:55", "security", "foreign-collection"),     // new ServiceCollection()
            ("Program.cs:65", "security", "unknown-applicability"),  // a collection of untracked origin
            ("Program.cs:77", "json", "foreign-collection"),         // AddControllers().AddJsonOptions on a separate collection
            ("Program.cs:78", "security", "foreign-collection"),     // AddAuthentication().AddJwtBearer on a separate collection
        ]);
    }

    [Fact]
    public void Replace_RemovesTheRegistrationsBeforeItOnly()
    {
        var notApplied = Build(TestPaths.FixtureDll("ReplaceScopeApi")).NotApplied();

        notApplied.Select(d => (d.SourceLocation, d.Feature, d.Subjects[0])).Should().Equal([("Program.cs:23", "security", "removed")]);
    }

    [Fact]
    public void BuilderChainsOnTheHostCollection_WithoutPdb_GiveNoWarning()
    {
        var notApplied = Build(OutputWithoutPdb.Of(RegistrationScopeDll), BuildOutputVariants.ProjectDirectory(RegistrationScopeDll)).NotApplied();

        notApplied.Should().NotContain(d => d.SourceLocation == "Program.cs:12" || d.SourceLocation == "Program.cs:81");
    }

    [Fact]
    public void ServiceProviderBuiltDuringTheConfiguration_GivesOneWarningPerAreaAtTheRead()
    {
        var diagnostics = Build(TestPaths.FixtureDll("EarlyReadApi"));

        diagnostics.NotApplied().At("Program.cs:21").Select(d => d.Feature).Should().BeEquivalentTo(["info", "security", "json"]);
        diagnostics.Where(d => d.Code == ExtractionDiagnosticCodes.ApiVersionSettingNotStatic && d.SourceLocation == "Program.cs:21")
            .Select(d => d.Subjects.Single()).Should().BeEquivalentTo(["SubstituteApiVersionInUrl", "SubstitutionFormat"]);
    }

    [Fact]
    public void ServiceProviderBuiltBetweenJsonRegistrations_GivesOneJsonWarningAtTheRead()
    {
        Build(TestPaths.FixtureDll("EarlyJsonReadApi")).NotApplied().At("Program.cs:17")
            .Where(d => d.Feature == "json").Should().ContainSingle();
    }

    [Fact]
    public void SwaggerOptionsValueRead_AffectsSwaggerAreasOnly()
    {
        var diagnostics = Build(TestPaths.FixtureDll("EarlyOptionsValueApi"));

        diagnostics.NotApplied().At("Startup.cs:24").Select(d => d.Feature).Should().BeEquivalentTo(["info", "security"]);
        diagnostics.NotApplied().Should().NotContain(d => d.Feature == "json");
        diagnostics.Where(d => d.Code == ExtractionDiagnosticCodes.ApiVersionSettingNotStatic && d.SourceLocation == "Startup.cs:25")
            .Select(d => d.Subjects.Single()).Should().BeEquivalentTo(["SubstituteApiVersionInUrl", "SubstitutionFormat"]);
    }

    [Fact]
    public void JsonOptionsValueRead_AffectsJsonOnly()
    {
        var notApplied = Build(TestPaths.FixtureDll("EarlyJsonValueApi")).NotApplied();

        notApplied.Select(d => (d.SourceLocation, d.Feature)).Should().Equal([("Startup.cs:20", "json")]);
    }
}
