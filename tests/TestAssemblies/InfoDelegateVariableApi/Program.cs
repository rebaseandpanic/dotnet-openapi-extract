using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

var builder = WebApplication.CreateBuilder(args);
Action<SwaggerGenOptions> configure = c => c.SwaggerDoc("v1", new OpenApiInfo
{
    Title = "Delegate Variable Info",
    Version = "1.0",
    License = new OpenApiLicense { Name = "Delegate Variable Info License", Url = new Uri("https://license.example.com/delegate-variable-info") },
});
builder.Services.AddSwaggerGen(configure);

var app = builder.Build();
app.Run();
