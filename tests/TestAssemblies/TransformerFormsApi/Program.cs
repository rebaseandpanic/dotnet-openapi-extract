using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using TransformerFormsApi;

var builder = WebApplication.CreateBuilder(args);

// Transformers whose info is not read.
builder.Services.AddOpenApi("field", o => o.AddDocumentTransformer((document, context, cancellationToken) =>
{
    document.Info.Title = "Field Title";
    return Task.CompletedTask;
}));
builder.Services.AddOpenApi("typed", o => o.AddDocumentTransformer<InfoTransformer>());
builder.Services.AddOpenApi("instance", o => o.AddDocumentTransformer(new InfoTransformer()));

// OpenApiOptions forms left for later.
builder.Services.Configure<OpenApiOptions>(o => o.AddDocumentTransformer((document, context, cancellationToken) =>
{
    document.Info = new OpenApiInfo { Title = "Configured", Version = "1.0" };
    return Task.CompletedTask;
}));
builder.Services.PostConfigure<OpenApiOptions>(o => o.AddDocumentTransformer((document, context, cancellationToken) =>
{
    document.Info = new OpenApiInfo { Title = "Post Configured", Version = "1.0" };
    return Task.CompletedTask;
}));
builder.Services.ConfigureAll<OpenApiOptions>(o => o.AddDocumentTransformer((document, context, cancellationToken) =>
{
    document.Info = new OpenApiInfo { Title = "Configured All", Version = "1.0" };
    return Task.CompletedTask;
}));
builder.Services.PostConfigureAll<OpenApiOptions>(o => o.AddDocumentTransformer((document, context, cancellationToken) =>
{
    document.Info = new OpenApiInfo { Title = "Post Configured All", Version = "1.0" };
    return Task.CompletedTask;
}));
builder.Services.ConfigureOptions<ConfigureOpenApiOptions>();
builder.Services.AddTransient<IPostConfigureOptions<OpenApiOptions>, PostConfigureOpenApiOptions>();

var app = builder.Build();
app.MapOpenApi();
app.Run();
