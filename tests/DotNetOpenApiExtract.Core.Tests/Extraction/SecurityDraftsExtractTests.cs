using AwesomeAssertions;
using DotNetOpenApiExtract.Core.Diagnostics;
using DotNetOpenApiExtract.Core.Extraction;
using DotNetOpenApiExtract.Core.SourceAnalysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.OpenApi;
using Xunit;

namespace DotNetOpenApiExtract.Core.Tests.Extraction;

/// <summary>
/// The public <see cref="SecuritySchemeExtractor.Extract(SourceAnalysisContext, Action{ExtractionDiagnostic})"/>
/// decides the schemes without flags as before the drafts (US-6, ИНВ-1): a name whose first definition is not
/// computed takes the second, literal one; OAuth 2 without flows is an error; an error of a later definition of a
/// name stops the extraction although the name is written.
/// </summary>
public class SecurityDraftsExtractTests
{
    private static SourceAnalysisContext Context(string definitions)
    {
        var source = "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddSwaggerGen(c =>\n{\n" + definitions + "\n});\n";
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest));
        var compilation = CSharpCompilation.Create("InMemory", [tree], options: new CSharpCompilationOptions(OutputKind.ConsoleApplication));
        return new SourceAnalysisContext(new SourceCompilationResult(string.Empty, compilation, [tree]), tree.GetCompilationUnitRoot());
    }

    [Fact]
    public void FirstDefinitionNotComputed_TheSecondLiteralOneIsTheScheme()
    {
        var context = Context("""
            c.AddSecurityDefinition("S", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = Load() });
            c.AddSecurityDefinition("S", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-Second" });
            """);
        var diagnostics = new List<ExtractionDiagnostic>();

        var result = SecuritySchemeExtractor.Extract(context, diagnostics.Add);

        result.Schemes["S"].Name.Should().Be("X-Second");
        result.OmittedSchemes.Should().BeEmpty();
        diagnostics.Should().NotContain(d => d.Code == ExtractionDiagnosticCodes.SecurityDuplicateScheme);
    }

    [Fact]
    public void OAuth2WithoutFlows_IsAnExtractionError()
    {
        var context = Context("""c.AddSecurityDefinition("S", new OpenApiSecurityScheme { Type = SecuritySchemeType.OAuth2 });""");

        var extract = () => SecuritySchemeExtractor.Extract(context, _ => { });

        extract.Should().Throw<OpenApiExtractionException>().Which.MemberName.Should().Be("Flows");
    }

    [Fact]
    public void FatalLaterDefinition_StopsTheExtraction_ThoughTheNameIsWritten()
    {
        var context = Context("""
            c.AddSecurityDefinition("S", new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-First" });
            c.AddSecurityDefinition("S", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.OAuth2,
                Flows = new OpenApiOAuthFlows { ClientCredentials = new OpenApiOAuthFlow { Scopes = new Dictionary<string, string>() } },
            });
            """);

        var extract = () => SecuritySchemeExtractor.Extract(context, _ => { });

        extract.Should().Throw<OpenApiExtractionException>().Which.MemberName.Should().Be("TokenUrl");
    }
}
