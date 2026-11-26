using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace TraversalFormsApi;

public static partial class PartialSetup
{
    public static partial void Apply(SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("F_Partial", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-F-Partial",
        });
        c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference("F_Partial", document)] = [],
        });
    }
}
