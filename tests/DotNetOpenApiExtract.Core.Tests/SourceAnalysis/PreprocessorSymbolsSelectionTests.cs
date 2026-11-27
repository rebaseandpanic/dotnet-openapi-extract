using System.Text.Json.Nodes;
using AwesomeAssertions;
using Microsoft.OpenApi;
using Xunit;

namespace DotNetOpenApiExtract.Core.Tests.SourceAnalysis;

/// <summary>
/// The sources are parsed with the preprocessor symbols the assembly was built with, as its PDB records
/// them. The three fixtures share one Program.cs with <c>#if SYMBOL</c> (scheme <c>P_If</c>),
/// <c>#elif OTHER</c> (<c>P_Elif</c>) and <c>#else</c> (<c>P_Else</c>) and differ only in their symbols.
/// </summary>
public sealed class PreprocessorSymbolsSelectionTests
{
    private static readonly string[] BranchSchemes = ["P_If", "P_Elif", "P_Else"];

    public static TheoryData<string, string> Fixtures => new()
    {
        { "SYMBOL", "P_If" },
        { "OTHER", "P_Elif" },
        { "none", "P_Else" },
    };

    private static string AssemblyOf(string symbols) => symbols switch
    {
        "SYMBOL" => TestPaths.PreprocessorSymbolApiDll,
        "OTHER"  => TestPaths.PreprocessorOtherApiDll,
        _        => TestPaths.PreprocessorNoneApiDll,
    };

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void TheBranchActiveUnderTheBuildSymbols_GivesItsScheme_AndNoOtherBranchDoes(string symbols, string expected)
    {
        var document = OpenApiDocumentBuilder.Build(new OpenApiDocumentOptions
        {
            AssemblyPath   = AssemblyOf(symbols),
            OpenApiVersion = OpenApiSpecVersion.OpenApi3_1,
            OnDiagnostic   = _ => { },
        });
        var json = JsonNode.Parse(document.SerializeAsJsonAsync(OpenApiSpecVersion.OpenApi3_1, CancellationToken.None).GetAwaiter().GetResult())!;
        var schemes = json["components"]?["securitySchemes"]?.AsObject().Select(p => p.Key).ToList() ?? [];

        schemes.Should().Contain(expected);
        schemes.Should().NotContain(BranchSchemes.Where(s => s != expected));
    }
}
