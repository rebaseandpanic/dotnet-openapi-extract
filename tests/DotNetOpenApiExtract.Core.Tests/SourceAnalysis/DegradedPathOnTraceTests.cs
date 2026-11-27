using AwesomeAssertions;
using DotNetOpenApiExtract.Core.Tests.Harness;
using Xunit;

namespace DotNetOpenApiExtract.Core.Tests.SourceAnalysis;

/// <summary>
/// The path of degradation once the security is read from the trace (ОСТ-3-1): a link without a symbol that
/// the syntax proves stands, whatever the status of binding.
/// </summary>
public class DegradedPathOnTraceTests
{
    [Fact]
    public void StrayEntryWithoutPdb_FromTheRootOfTheFixture_GivesTheSchemeOfTheSyntax()
    {
        // M070: without the PDB the implicit usings are unknown and nothing of the framework binds; the
        // registration on the host collection is proved by its name, and the scheme Real is written.
        var dll = TestPaths.StrayEntryApiDll;

        var (document, _) = ConfigFormsBuild.Build(OutputWithoutPdb.Of(dll), BuildOutputVariants.ProjectDirectory(dll));

        TraceBuild.SchemeNames(document).Should().Contain("Real");
    }
}
