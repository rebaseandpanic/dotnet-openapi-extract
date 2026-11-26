using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace TraversalFormsApi;

/// <summary>Registered with ConfigureOptions&lt;T&gt;().</summary>
public sealed class ConfigureSwaggerOptions : IConfigureOptions<SwaggerGenOptions>
{
    /// <inheritdoc />
    public void Configure(SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("F_ConfigureOptions", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-F-ConfigureOptions",
        });
        c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference("F_ConfigureOptions", document)] = [],
        });
    }
}

/// <summary>Registered with AddTransient as IConfigureOptions&lt;SwaggerGenOptions&gt;.</summary>
public sealed class TransientSwaggerOptions : IConfigureOptions<SwaggerGenOptions>
{
    /// <inheritdoc />
    public void Configure(SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("F_AddTransient", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-F-AddTransient",
        });
        c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference("F_AddTransient", document)] = [],
        });
    }
}

/// <summary>Registered with AddSingleton as IConfigureOptions&lt;SwaggerGenOptions&gt;.</summary>
public sealed class SingletonSwaggerOptions : IConfigureOptions<SwaggerGenOptions>
{
    /// <inheritdoc />
    public void Configure(SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("F_AddSingleton", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-F-AddSingleton",
        });
        c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference("F_AddSingleton", document)] = [],
        });
    }
}

/// <summary>Registered with AddScoped as IConfigureOptions&lt;SwaggerGenOptions&gt;.</summary>
public sealed class ScopedSwaggerOptions : IConfigureOptions<SwaggerGenOptions>
{
    /// <inheritdoc />
    public void Configure(SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("F_AddScoped", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-F-AddScoped",
        });
        c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference("F_AddScoped", document)] = [],
        });
    }
}

/// <summary>Registered with AddTransient as IPostConfigureOptions&lt;SwaggerGenOptions&gt;.</summary>
public sealed class PostConfigureSwaggerOptions : IPostConfigureOptions<SwaggerGenOptions>
{
    /// <inheritdoc />
    public void PostConfigure(string? name, SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("F_PostConfigureClass", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-F-PostConfigureClass",
        });
        c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference("F_PostConfigureClass", document)] = [],
        });
    }
}

/// <summary>Options class whose constructor holds an execution probe.</summary>
public sealed class ProbedSwaggerOptions : IConfigureOptions<SwaggerGenOptions>
{
    /// <summary>Leaves the constructor marker.</summary>
    public ProbedSwaggerOptions() => ProbeMarker.Touch(nameof(ProbedSwaggerOptions));

    /// <inheritdoc />
    public void Configure(SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("F_ProbedOptions", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-F-ProbedOptions",
        });
        c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference("F_ProbedOptions", document)] = [],
        });
    }
}
