using AwesomeAssertions;
using DotNetOpenApiExtract.Core.Tests.SourceAnalysis;
using Xunit;

namespace DotNetOpenApiExtract.Core.Tests.Metadata;

/// <summary>
/// The root <c>externalDocs</c> of the document built, from two declarations of that document: each field
/// comes from the first declaration that takes part and sets it, the fields chosen independently; a
/// declaration whose external docs have no <c>url</c> does not take part.
/// </summary>
public class RootExternalDocsSelectionTests
{
    public static TheoryData<string, string, string> Declarations => new()
    {
        // (a) the first gives a url without a description, the second another url and a description:
        // the url from the first, the description from the second.
        { """
          builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo
          {
              Title = "First", Version = "1",
              ExternalDocs = new OpenApiExternalDocs { Url = new Uri("https://first.example.com/docs") },
          }));
          builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo
          {
              ExternalDocs = new OpenApiExternalDocs { Url = new Uri("https://second.example.com/docs"), Description = "Second docs" },
          }));
          """, "https://first.example.com/docs", "Second docs" },
        // (b) the first gives a description without a url, the second a url and another description:
        // both from the second.
        { """
          builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo
          {
              Title = "First", Version = "1",
              ExternalDocs = new OpenApiExternalDocs { Description = "First docs" },
          }));
          builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo
          {
              ExternalDocs = new OpenApiExternalDocs { Url = new Uri("https://second.example.com/docs"), Description = "Second docs" },
          }));
          """, "https://second.example.com/docs", "Second docs" },
    };

    [Theory]
    [MemberData(nameof(Declarations))]
    public void EachField_ComesFromTheFirstDeclarationWithAUrlThatSetsIt(string program, string url, string description)
    {
        var (document, _) = ConfigFormsBuild.BuildWithSources(("Program.cs", program));

        ConfigFormsBuild.At(document, "/externalDocs/url").Should().NotBeNull();
        ConfigFormsBuild.At(document, "/externalDocs/url")!.GetValue<string>().Should().Be(url);
        ConfigFormsBuild.At(document, "/externalDocs/description").Should().NotBeNull();
        ConfigFormsBuild.At(document, "/externalDocs/description")!.GetValue<string>().Should().Be(description);
    }
}
