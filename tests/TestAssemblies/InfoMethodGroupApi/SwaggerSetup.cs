using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace InfoMethodGroupApi;

/// <summary>Swagger options of the application.</summary>
public static class SwaggerSetup
{
    /// <summary>Declares the document.</summary>
    public static void Configure(SwaggerGenOptions options)
    {
        options.SwaggerDoc("v1", new OpenApiInfo
        {
            Title = "Method Group Info",
            Version = "1.0",
            License = new OpenApiLicense { Name = "Method Group Info License", Url = new Uri("https://license.example.com/method-group-info") },
        });
    }
}
