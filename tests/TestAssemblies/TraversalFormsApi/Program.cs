using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;
using TraversalFormsApi;
using TraversalFormsApi.Controllers;

var builder = WebApplication.CreateBuilder(args);

// JSON: one helper for the nested serializer options of MVC and of minimal APIs, and for an object
// that does not come from the options.
builder.Services.AddControllers().AddJsonOptions(o => JsonSetup.Apply(o.JsonSerializerOptions, JsonNamingPolicy.SnakeCaseLower));
builder.Services.ConfigureHttpJsonOptions(o => JsonSetup.Apply(o.SerializerOptions, JsonNamingPolicy.KebabCaseLower));
JsonSetup.Apply(new JsonSerializerOptions(), JsonNamingPolicy.SnakeCaseUpper);

// Document info, written in the entry point.
builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo
{
    Title = "Traversal Forms",
    Version = "1.0",
    License = new OpenApiLicense { Name = "Traversal Forms License", Url = new Uri("https://license.example.com/traversal-forms") },
}));

// Extension method in another file.
builder.Services.AddExtensionSwagger();

// Static method group, and a lambda passing the options to a static helper.
builder.Services.AddSwaggerGen(SwaggerSetup.ConfigureStaticGroup);
builder.Services.AddSwaggerGen(o => SwaggerSetup.ConfigureHelperLambda(o));

// Instance method on an object created in a straight line.
var instanceSetup = new InstanceSetup();
builder.Services.AddSwaggerGen(c => instanceSetup.Configure(c));

// Delegate variables with one value: lambda, anonymous method, method group.
Action<SwaggerGenOptions> lambdaDelegate = c =>
{
    c.AddSecurityDefinition("F_DelegateLambda", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = "X-F-DelegateLambda",
    });
    c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("F_DelegateLambda", document)] = [],
    });
};
builder.Services.AddSwaggerGen(lambdaDelegate);

Action<SwaggerGenOptions> anonymousDelegate = delegate (SwaggerGenOptions c)
{
    c.AddSecurityDefinition("F_DelegateAnonymous", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = "X-F-DelegateAnonymous",
    });
    c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("F_DelegateAnonymous", document)] = [],
    });
};
builder.Services.AddSwaggerGen(anonymousDelegate);

Action<SwaggerGenOptions> groupDelegate = SwaggerSetup.ConfigureDelegateGroup;
builder.Services.AddSwaggerGen(groupDelegate);

// A chain of ten delegate variables in one body.
Action<SwaggerGenOptions> chain1 = c =>
{
    c.AddSecurityDefinition("F_DelegateChain", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = "X-F-DelegateChain",
    });
    c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("F_DelegateChain", document)] = [],
    });
};
var chain2 = chain1;
var chain3 = chain2;
var chain4 = chain3;
var chain5 = chain4;
var chain6 = chain5;
var chain7 = chain6;
var chain8 = chain7;
var chain9 = chain8;
var chain10 = chain9;
builder.Services.AddSwaggerGen(chain10);

// Delegate variable declared in a helper.
SwaggerSetup.AddDelegateHelper(builder.Services);

// Called local function.
AddLocalFunctionSwagger(builder.Services);

// Options classes.
builder.Services.ConfigureOptions<ConfigureSwaggerOptions>();
builder.Services.AddTransient<IConfigureOptions<SwaggerGenOptions>, TransientSwaggerOptions>();
builder.Services.AddSingleton<IConfigureOptions<SwaggerGenOptions>, SingletonSwaggerOptions>();
builder.Services.AddScoped<IConfigureOptions<SwaggerGenOptions>, ScopedSwaggerOptions>();
builder.Services.AddTransient<IPostConfigureOptions<SwaggerGenOptions>, PostConfigureSwaggerOptions>();

// Configure<T> and its relatives.
builder.Services.Configure<SwaggerGenOptions>(c =>
{
    c.AddSecurityDefinition("F_Configure", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = "X-F-Configure",
    });
    c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("F_Configure", document)] = [],
    });
});
builder.Services.ConfigureAll<SwaggerGenOptions>(c =>
{
    c.AddSecurityDefinition("F_ConfigureAll", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = "X-F-ConfigureAll",
    });
    c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("F_ConfigureAll", document)] = [],
    });
});
builder.Services.PostConfigure<SwaggerGenOptions>(c =>
{
    c.AddSecurityDefinition("F_PostConfigure", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = "X-F-PostConfigure",
    });
    c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("F_PostConfigure", document)] = [],
    });
});
builder.Services.PostConfigureAll<SwaggerGenOptions>(c =>
{
    c.AddSecurityDefinition("F_PostConfigureAll", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = "X-F-PostConfigureAll",
    });
    c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("F_PostConfigureAll", document)] = [],
    });
});
builder.Services.AddOptions<SwaggerGenOptions>().Configure(c =>
{
    c.AddSecurityDefinition("F_AddOptionsConfigure", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = "X-F-AddOptionsConfigure",
    });
    c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("F_AddOptionsConfigure", document)] = [],
    });
});
builder.Services.AddOptions<SwaggerGenOptions>().PostConfigure(c =>
{
    c.AddSecurityDefinition("F_AddOptionsPostConfigure", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = "X-F-AddOptionsPostConfigure",
    });
    c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("F_AddOptionsPostConfigure", document)] = [],
    });
});

// The service collection of the host reached in other ways.
builder.Host.ConfigureServices(hostServices => hostServices.AddSwaggerGen(c =>
{
    c.AddSecurityDefinition("F_HostConfigureServices", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = "X-F-HostConfigureServices",
    });
    c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("F_HostConfigureServices", document)] = [],
    });
}));

var services = builder.Services;
services.AddSwaggerGen(c =>
{
    c.AddSecurityDefinition("F_ServicesAlias", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = "X-F-ServicesAlias",
    });
    c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("F_ServicesAlias", document)] = [],
    });
});

builder.AddBuilderSwagger();
SwaggerSetup.AddToCollection(builder.Services);

// Partial method: the declaration and the implementation are two files of the assembly.
builder.Services.AddSwaggerGen(c => PartialSetup.Apply(c));

// JWT bearer authentication scheme.
builder.Services.AddAuthentication().AddJwtBearer("F_JwtBearer", o => o.Authority = "https://login.example.com");

// Static helper whose body and AddSwaggerGen callback hold execution probes, and an options class
// whose constructor holds one.
ProbedSetup.AddProbedSwagger(builder.Services);
builder.Services.ConfigureOptions<ProbedSwaggerOptions>();

var app = builder.Build();
app.MapControllers();
app.MapGet("/api/minimal-items/{id}", (int id) => TypedResults.Ok(new MinimalItemDto { ItemId = id }));
app.Run();

static void AddLocalFunctionSwagger(IServiceCollection collection)
{
    collection.AddSwaggerGen(c =>
    {
        c.AddSecurityDefinition("F_LocalFunction", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-F-LocalFunction",
        });
        c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference("F_LocalFunction", document)] = [],
        });
    });
}
