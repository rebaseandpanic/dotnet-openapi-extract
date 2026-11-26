using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace InfoTransformerApi;

/// <summary>OpenAPI document options of the application.</summary>
public static class OpenApiSetup
{
    /// <summary>Adds the transformer that sets the document info.</summary>
    public static void Configure(OpenApiOptions options)
    {
        options.AddDocumentTransformer((document, context, cancellationToken) =>
        {
            document.Info = new OpenApiInfo
            {
                Title = "Transformer Info",
                Version = "1.0",
                License = new OpenApiLicense { Name = "Transformer Info License", Url = new Uri("https://license.example.com/transformer-info") },
            };
            return Task.CompletedTask;
        });
    }
}
