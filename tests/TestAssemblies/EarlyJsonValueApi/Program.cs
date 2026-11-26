using System.Text.Json;
using Microsoft.OpenApi;

namespace EarlyJsonValueApi;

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
                services.AddSwaggerGen(c =>
                {
                    c.AddSecurityDefinition("JV_Swagger", new OpenApiSecurityScheme
                    {
                        Type = SecuritySchemeType.ApiKey,
                        In = ParameterLocation.Header,
                        Name = "X-JV-Swagger",
                    });
                });
            })
            .UseStartup<Startup>()
            .Build()
            .Run();
    }
}
