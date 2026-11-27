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

    /// <summary>
    /// The file that wins an identity is found by its assembly name, not its file name: a renamed copy of
    /// the application's System.Text.Json is still the one reflection loads.
    /// </summary>
    [Fact]
    public void RenamedApplicationCopyOfAnAssembly_IsTheOneLoaded()
    {
        using var output = BuildOutputVariants.CopyOf(TestPaths.PackageJsonApiDll)
            .WithRenamedFile("System.Text.Json.dll", "Renamed.Json.dll");
        var renamed = Path.Combine(Path.GetDirectoryName(output.AssemblyPath)!, "Renamed.Json.dll");

        using var loader = new AssemblyLoader(output.AssemblyPath);

        loader.FindType("System.Text.Json.JsonSerializer")!.Assembly.Location.Should().Be(renamed);
    }
}
