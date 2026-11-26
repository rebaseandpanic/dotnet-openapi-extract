using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace ReferencesFormsApi;

/// <summary>The only ConfigureDocs declaration.</summary>
public static class OpenApiDocsExtensions
{
    /// <summary>Adds the built-in transformer that sets the document info.</summary>
    public static OpenApiOptions ConfigureDocs(this OpenApiOptions options)
    {
        return options.AddDocumentTransformer((document, context, cancellationToken) =>
        {
            document.Info = new OpenApiInfo { Title = "Configured Docs", Version = "2.0" };
            return Task.CompletedTask;
        });
    }
}

/// <summary>Tune and Shape for OpenApiOptions.</summary>
public static class OpenApiTuning
{
    /// <summary>Adds a transformer that sets the document info.</summary>
    public static OpenApiOptions Tune(this OpenApiOptions options)
    {
        return options.AddDocumentTransformer((document, context, cancellationToken) =>
        {
            document.Info = new OpenApiInfo { Title = "Tuned", Version = "3.0" };
            return Task.CompletedTask;
        });
    }

    /// <summary>Adds a transformer that sets the document info.</summary>
    public static OpenApiOptions Shape(this OpenApiOptions options)
    {
        return options.AddDocumentTransformer((document, context, cancellationToken) =>
        {
            document.Info = new OpenApiInfo { Title = "Shaped", Version = "4.0" };
            return Task.CompletedTask;
        });
    }
}

/// <summary>Tune and Shape for SwaggerGenOptions.</summary>
public static class SwaggerTuning
{
    /// <summary>Declares A_Tuned.</summary>
    public static SwaggerGenOptions Tune(this SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("A_Tuned", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-A-Tuned",
        });
        return c;
    }

    /// <summary>Declares the shaped document.</summary>
    public static SwaggerGenOptions Shape(this SwaggerGenOptions c)
    {
        c.SwaggerDoc("shaped", new OpenApiInfo { Title = "Shaped Swagger", Version = "5.0" });
        return c;
    }
}

/// <summary>First TuneTwice declaration.</summary>
public static class TuneTwiceFirst
{
    /// <summary>Declares A_TuneTwiceFirst.</summary>
    public static void TuneTwice(this SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("A_TuneTwiceFirst", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-A-TuneTwiceFirst",
        });
    }
}

/// <summary>Second TuneTwice declaration, with the same signature in another class.</summary>
public static class TuneTwiceSecond
{
    /// <summary>Declares A_TuneTwiceSecond.</summary>
    public static void TuneTwice(this SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("A_TuneTwiceSecond", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-A-TuneTwiceSecond",
        });
    }
}
