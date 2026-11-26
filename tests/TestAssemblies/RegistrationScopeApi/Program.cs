using System.Text.Json;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;
using RegistrationScopeApi;
using RegistrationScopeApi.Controllers;

var builder = WebApplication.CreateBuilder(args);

// JSON of the controllers: the unnamed instance, then two named registrations.
builder.Services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);
builder.Services.Configure<Microsoft.AspNetCore.Mvc.JsonOptions>("internal", o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
var optionsName = builder.Configuration["OptionsName"];
builder.Services.Configure<Microsoft.AspNetCore.Mvc.JsonOptions>(optionsName, o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.KebabCaseLower);

// JSON of the minimal APIs: every name.
builder.Services.ConfigureAll<Microsoft.AspNetCore.Http.Json.JsonOptions>(o => o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.KebabCaseLower);
builder.Services.PostConfigureAll<Microsoft.AspNetCore.Http.Json.JsonOptions>(o => o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseUpper);

// RemoveAll drops what was registered before it; later registrations count.
builder.Services.AddSwaggerGen(c =>
{
    c.AddSecurityDefinition("S_BeforeRemoveAll", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = "X-S-BeforeRemoveAll",
    });
});
builder.Services.RemoveAll<IConfigureOptions<SwaggerGenOptions>>();
builder.Services.AddSwaggerGen(c =>
{
    c.AddSecurityDefinition("S_AfterRemoveAll", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = "X-S-AfterRemoveAll",
    });
});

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

// TryAddEnumerable leaves what was registered before it.
builder.Services.AddSwaggerGen(c =>
{
    c.AddSecurityDefinition("S_BeforeTryAdd", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = "X-S-BeforeTryAdd",
    });
});
builder.Services.TryAddEnumerable(ServiceDescriptor.Transient<IConfigureOptions<SwaggerGenOptions>, TryAddedSwaggerOptions>());

// A collection that is not the host's, and one of untracked origin.
new ServiceCollection().AddSwaggerGen(c =>
{
    c.AddSecurityDefinition("S_NewServiceCollection", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = "X-S-NewServiceCollection",
    });
});
IServiceCollection untracked = ServiceCollectionSource.Get(builder);
untracked.AddSwaggerGen(c =>
{
    c.AddSecurityDefinition("S_UntrackedCollection", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = "X-S-UntrackedCollection",
    });
});

// Builder chains on a separate collection.
var separate = new ServiceCollection();
separate.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseUpper);
separate.AddAuthentication().AddJwtBearer("S_SeparateJwt", o => o.Authority = "https://separate.example.com");

// The same chain on the host collection.
builder.Services.AddAuthentication().AddJwtBearer("S_HostJwt", o => o.Authority = "https://host.example.com");

var app = builder.Build();
app.MapControllers();
app.MapGet("/api/minimal-items/{id}", (int id) => TypedResults.Ok(new MinimalItemDto { ItemId = id }));
app.Run();
