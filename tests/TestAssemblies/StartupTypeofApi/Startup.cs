using System.Text.Json;
using Microsoft.OpenApi;

namespace StartupTypeofApi;

/// <summary>Startup whose ConfigureServices holds the whole document configuration.</summary>
public sealed class Startup
{
    /// <summary>Registers controllers, JSON options and the Swagger document.</summary>
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddControllers().AddJsonOptions(o =>
            o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);

        services.AddSwaggerGen(c =>
        {
            c.SwaggerDoc("v1", new OpenApiInfo
            {
                Title = "Startup Typeof",
                Version = "1.0",
                License = new OpenApiLicense { Name = "Startup Typeof License", Url = new Uri("https://license.example.com/f_startuptypeof") },
            });
            c.AddSecurityDefinition("F_StartupTypeof", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = "X-Startup-Typeof",
            });
            c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference("F_StartupTypeof", document)] = [],
            });
        });
    }

    /// <summary>Maps the controllers.</summary>
    public void Configure(IApplicationBuilder app)
    {
        app.UseRouting();
        app.UseEndpoints(endpoints => endpoints.MapControllers());
    }
}
