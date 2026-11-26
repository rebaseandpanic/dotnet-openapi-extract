using System.Text.Json;
using Microsoft.OpenApi;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
builder.Services.AddSwaggerGen(c =>
{
    c.AddSecurityDefinition("J_Swagger", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = "X-J-Swagger",
    });
});

// A service provider built from the host collection while the configuration is still running.
_ = builder.Services.BuildServiceProvider();

builder.Services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.KebabCaseLower);

var app = builder.Build();
app.MapControllers();
app.Run();
