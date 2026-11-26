using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace ReplaceScopeApi;

/// <summary>Put in by Replace.</summary>
public sealed class ReplacingSwaggerOptions : IConfigureOptions<SwaggerGenOptions>
{
    /// <inheritdoc />
    public void Configure(SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("S_Replacing", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-S-Replacing",
        });
    }
}
