using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;
using UnreachedFormsApi;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddControllers();
builder.Services.AddSwaggerGen();

// Assembly scanning: the options class is found through reflection.
var scannedType = typeof(ScannedSwaggerOptions).Assembly.GetType("UnreachedFormsApi.ScannedSwaggerOptions")!;
builder.Services.AddTransient(typeof(IConfigureOptions<SwaggerGenOptions>), scannedType);

// A delegate handed to a method of another assembly.
var deferred = new Lazy<IServiceCollection>(() => builder.Services.AddSwaggerGen(c =>
{
    c.AddSecurityDefinition("U_LazyDelegate", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = "X-U-LazyDelegate",
    });
}));

// A registration form outside the supported ones.
builder.Services.Add(ServiceDescriptor.Transient<IConfigureOptions<SwaggerGenOptions>, DescriptorSwaggerOptions>());

// IConfigureNamedOptions<T> classes.
builder.Services.ConfigureOptions<NamedSwaggerOptions>();
builder.Services.ConfigureOptions<NamedMvcJsonOptions>();
builder.Services.ConfigureOptions<NamedHttpJsonOptions>();
builder.Services.ConfigureOptions<NamedApiExplorerOptions>();

var app = builder.Build();
app.MapControllers();
app.Run();

static void AddUncalledLocal(IServiceCollection services)
{
    services.AddSwaggerGen(c =>
    {
        c.SwaggerDoc("v1", new OpenApiInfo { Title = "Uncalled", Version = "1.0" });
        c.AddSecurityDefinition("U_UncalledLocal", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-U-UncalledLocal",
        });
    });
}
