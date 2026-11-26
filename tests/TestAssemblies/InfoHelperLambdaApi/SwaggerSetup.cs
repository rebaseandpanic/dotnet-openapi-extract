using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace InfoHelperLambdaApi;

/// <summary>Swagger options of the application.</summary>
public static class SwaggerSetup
{
    /// <summary>Declares the document.</summary>
    public static void Configure(SwaggerGenOptions options)
    {
        options.SwaggerDoc("v1", new OpenApiInfo
        {
            Title = "Helper Lambda Info",
            Version = "1.0",
            License = new OpenApiLicense { Name = "Helper Lambda Info License", Url = new Uri("https://license.example.com/helper-lambda-info") },
        });
    }
}
