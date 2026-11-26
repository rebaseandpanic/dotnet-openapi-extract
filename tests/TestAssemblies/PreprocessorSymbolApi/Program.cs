using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;
using PreprocessorSymbolApi;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSwaggerGen(c =>
{
#if SYMBOL
    c.AddSecurityDefinition("P_If", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = "X-P-If",
    });
#elif OTHER
    c.AddSecurityDefinition("P_Elif", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = "X-P-Elif",
    });
#else
    c.AddSecurityDefinition("P_Else", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = "X-P-Else",
    });
#endif
});

#if SYMBOL
builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new OpenApiInfo { Title = "Symbol", Version = "1.0" }));
builder.Services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
builder.Services.AddApiVersioning().AddMvc().AddApiExplorer(o => o.SubstituteApiVersionInUrl = true);
builder.Services.ConfigureOptions<BranchSwaggerOptions>();
builder.Services.AddTransient<IConfigureOptions<SwaggerGenOptions>, BranchTransientSwaggerOptions>();
#endif

#if OTHER
// c.AddSecurityDefinition("P_InComment", …) is a comment, not a call.
_ = "c.SwaggerDoc(\"in a string\")";
#endif

#if SYMBOL || OTHER
_ = "plain code under a directive";
#endif

var app = builder.Build();
app.Run();
