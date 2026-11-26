using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace PreprocessorSymbolApi;

/// <summary>Registered with ConfigureOptions&lt;T&gt;() under #if SYMBOL.</summary>
public sealed class BranchSwaggerOptions : IConfigureOptions<SwaggerGenOptions>
{
    /// <inheritdoc />
    public void Configure(SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("P_OptionsClass", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-P-OptionsClass",
        });
    }
}

/// <summary>Registered with AddTransient under #if SYMBOL.</summary>
public sealed class BranchTransientSwaggerOptions : IConfigureOptions<SwaggerGenOptions>
{
    /// <inheritdoc />
    public void Configure(SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("P_TransientClass", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-P-TransientClass",
        });
    }
}
