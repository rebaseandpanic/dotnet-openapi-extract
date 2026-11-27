using AwesomeAssertions;
using DotNetOpenApiExtract.Core.Loading;
using DotNetOpenApiExtract.Core.Tests.Harness;
using Xunit;

namespace DotNetOpenApiExtract.Core.Tests.Loading;

/// <summary>
/// One resolution of assemblies: when the application ships an assembly the shared framework also has,
/// the application's copy is the one loaded, and the choice does not change between loads.
/// PackageJsonApi ships its own System.Text.Json.dll next to it.
/// </summary>
public sealed class AssemblyResolutionTests
{
    [Fact]
    public void ApplicationCopyOfAnAssembly_WinsOverTheSharedFramework_OnEveryLoad()
    {
        using var output = BuildOutputVariants.CopyOf(TestPaths.PackageJsonApiDll);
        var outputDirectory = Path.GetDirectoryName(output.AssemblyPath)!;

        string first;
        using (var loader = new AssemblyLoader(output.AssemblyPath))
            first = loader.FindType("System.Text.Json.JsonSerializer")!.Assembly.Location;
        string second;
        using (var loader = new AssemblyLoader(output.AssemblyPath))
            second = loader.FindType("System.Text.Json.JsonSerializer")!.Assembly.Location;

        Path.GetDirectoryName(first).Should().Be(outputDirectory);
        second.Should().Be(first);
    }
}
