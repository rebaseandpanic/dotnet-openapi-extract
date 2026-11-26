using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;

namespace TransformerFormsApi;

/// <summary>Document transformer that sets the document info.</summary>
public sealed class InfoTransformer : IOpenApiDocumentTransformer
{
    /// <inheritdoc />
    public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        document.Info = new OpenApiInfo { Title = "Transformer Type", Version = "1.0" };
        return Task.CompletedTask;
    }
}

/// <summary>IConfigureOptions&lt;OpenApiOptions&gt; class.</summary>
public sealed class ConfigureOpenApiOptions : IConfigureOptions<OpenApiOptions>
{
    /// <inheritdoc />
    public void Configure(OpenApiOptions o)
    {
        o.AddDocumentTransformer((document, context, cancellationToken) =>
        {
            document.Info = new OpenApiInfo { Title = "Options Class", Version = "1.0" };
            return Task.CompletedTask;
        });
    }
}

/// <summary>IPostConfigureOptions&lt;OpenApiOptions&gt; class.</summary>
public sealed class PostConfigureOpenApiOptions : IPostConfigureOptions<OpenApiOptions>
{
    /// <inheritdoc />
    public void PostConfigure(string? name, OpenApiOptions o)
    {
        o.AddDocumentTransformer((document, context, cancellationToken) =>
        {
            document.Info = new OpenApiInfo { Title = "Post Options Class", Version = "1.0" };
            return Task.CompletedTask;
        });
    }
}
