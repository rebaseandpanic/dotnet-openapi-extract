using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace InfoInstanceMethodApi;

/// <summary>Swagger options of the application.</summary>
public class SwaggerSetup
{
    /// <summary>Declares the document.</summary>
    public void Configure(SwaggerGenOptions options)
    {
        options.SwaggerDoc("v1", new OpenApiInfo
        {
            Title = "Instance Method Info",
            Version = "1.0",
            License = new OpenApiLicense { Name = "Instance Method Info License", Url = new Uri("https://license.example.com/instance-method-info") },
        });
    }
}
