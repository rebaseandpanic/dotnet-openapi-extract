using System.Text.Json;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;
using ReplaceScopeApi;

var builder = WebApplication.CreateBuilder(args);

// Another options type, set before the command.
builder.Services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);

// Replace drops what was registered before it, then registers its own options class.
builder.Services.AddSwaggerGen(c =>
{
    c.AddSecurityDefinition("S_BeforeReplace", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = "X-S-BeforeReplace",
    });
});
builder.Services.Replace(ServiceDescriptor.Transient<IConfigureOptions<SwaggerGenOptions>, ReplacingSwaggerOptions>());
builder.Services.AddSwaggerGen(c =>
{
    c.AddSecurityDefinition("S_AfterReplace", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = "X-S-AfterReplace",
    });
});

var app = builder.Build();
app.MapControllers();
app.Run();
