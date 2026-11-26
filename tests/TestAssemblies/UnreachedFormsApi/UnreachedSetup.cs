using System.Text.Json;
using Asp.Versioning.ApiExplorer;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace UnreachedFormsApi;

/// <summary>Registered through reflection only.</summary>
public sealed class ScannedSwaggerOptions : IConfigureOptions<SwaggerGenOptions>
{
    /// <inheritdoc />
    public void Configure(SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("U_Scanned", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-U-Scanned",
        });
    }
}

/// <summary>Registered with services.Add(ServiceDescriptor).</summary>
public sealed class DescriptorSwaggerOptions : IConfigureOptions<SwaggerGenOptions>
{
    /// <inheritdoc />
    public void Configure(SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("U_Descriptor", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-U-Descriptor",
        });
    }
}

/// <summary>Declared here and registered only by <see cref="UncalledSetup.RegisterHidden"/>.</summary>
public sealed class HiddenSwaggerOptions : IConfigureOptions<SwaggerGenOptions>
{
    /// <inheritdoc />
    public void Configure(SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("U_Hidden", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-U-Hidden",
        });
    }
}

/// <summary>Methods nothing calls.</summary>
public static class UncalledSetup
{
    /// <summary>Registers <see cref="HiddenSwaggerOptions"/>.</summary>
    public static void RegisterHidden(IServiceCollection services)
    {
        services.ConfigureOptions<HiddenSwaggerOptions>();
    }

    /// <summary>Registers SwaggerGen with XML comments only.</summary>
    public static void AddXmlComments(IServiceCollection services)
    {
        services.AddSwaggerGen(c => c.IncludeXmlComments("UnreachedFormsApi.xml"));
    }
}

/// <summary>Named options class for SwaggerGenOptions.</summary>
public sealed class NamedSwaggerOptions : IConfigureNamedOptions<SwaggerGenOptions>
{
    /// <inheritdoc />
    public void Configure(SwaggerGenOptions c) => Configure(Options.DefaultName, c);

    /// <inheritdoc />
    public void Configure(string? name, SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("U_NamedOptions", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-U-NamedOptions",
        });
    }
}

/// <summary>Named options class for the controllers' JSON options.</summary>
public sealed class NamedMvcJsonOptions : IConfigureNamedOptions<Microsoft.AspNetCore.Mvc.JsonOptions>
{
    /// <inheritdoc />
    public void Configure(Microsoft.AspNetCore.Mvc.JsonOptions options) => Configure(Options.DefaultName, options);

    /// <inheritdoc />
    public void Configure(string? name, Microsoft.AspNetCore.Mvc.JsonOptions options)
    {
        options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
    }
}

/// <summary>Named options class for the minimal APIs' JSON options.</summary>
public sealed class NamedHttpJsonOptions : IConfigureNamedOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>
{
    /// <inheritdoc />
    public void Configure(Microsoft.AspNetCore.Http.Json.JsonOptions options) => Configure(Options.DefaultName, options);

    /// <inheritdoc />
    public void Configure(string? name, Microsoft.AspNetCore.Http.Json.JsonOptions options)
    {
        options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.KebabCaseLower;
    }
}

/// <summary>Named options class for ApiExplorerOptions.</summary>
public sealed class NamedApiExplorerOptions : IConfigureNamedOptions<ApiExplorerOptions>
{
    /// <inheritdoc />
    public void Configure(ApiExplorerOptions options) => Configure(Options.DefaultName, options);

    /// <inheritdoc />
    public void Configure(string? name, ApiExplorerOptions options)
    {
        options.SubstituteApiVersionInUrl = true;
    }
}
