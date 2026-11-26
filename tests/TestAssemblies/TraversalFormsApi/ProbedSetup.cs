using Microsoft.OpenApi;

namespace TraversalFormsApi;

/// <summary>Static helper called from Program.cs; its body and its AddSwaggerGen callback hold probes.</summary>
public static class ProbedSetup
{
    /// <summary>Registers SwaggerGen with the scheme of the probed helper.</summary>
    public static void AddProbedSwagger(IServiceCollection services)
    {
        ProbeMarker.Touch("ProbedSetupStaticMethod");
        services.AddSwaggerGen(c =>
        {
            ProbeMarker.Touch("ProbedSetupCallback");
            c.AddSecurityDefinition("F_ProbedHelper", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = "X-F-ProbedHelper",
            });
            c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference("F_ProbedHelper", document)] = [],
            });
        });
    }
}
