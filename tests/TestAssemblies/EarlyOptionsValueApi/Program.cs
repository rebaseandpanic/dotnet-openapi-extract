using System.Text.Json;
using Microsoft.OpenApi;

namespace EarlyOptionsValueApi;

/// <summary>Entry point: the old WebHost with registrations before <see cref="Startup"/>.</summary>
public static class Program
{
    /// <summary>Builds and runs the web host.</summary>
    public static void Main(string[] args)
    {
        Microsoft.AspNetCore.WebHost.CreateDefaultBuilder(args)
            .ConfigureServices(services =>
            {
                services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
                services.AddApiVersioning().AddMvc().AddApiExplorer(o => o.SubstituteApiVersionInUrl = true);
                services.AddSwaggerGen(c =>
                {
                    c.SwaggerDoc("v1", new OpenApiInfo { Title = "Early Options Value", Version = "1.0" });
                    c.AddSecurityDefinition("V_BeforeRead", new OpenApiSecurityScheme
                    {
                        Type = SecuritySchemeType.ApiKey,
                        In = ParameterLocation.Header,
                        Name = "X-V-BeforeRead",
                    });
                });
            })
            .UseStartup<Startup>()
            .Build()
            .Run();
    }
}
