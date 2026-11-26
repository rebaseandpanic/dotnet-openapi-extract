using Microsoft.OpenApi;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSwaggerGen(c =>
{
    c.AddSecurityDefinition("OAuth", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.OAuth2,
        Flows = new OpenApiOAuthFlows
        {
            Implicit = new OpenApiOAuthFlow
            {
                AuthorizationUrl = new Uri("https://first.example.com/authorize"),
                Scopes = new Dictionary<string, string> { ["read"] = "Read access" },
            },
        },
    });
    c.AddSecurityDefinition("OAuth", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.OAuth2,
        Flows = new OpenApiOAuthFlows
        {
            AuthorizationCode = new OpenApiOAuthFlow
            {
                AuthorizationUrl = new Uri("https://second.example.com/authorize"),
                TokenUrl = new Uri("https://second.example.com/token"),
                Scopes = new Dictionary<string, string> { ["write"] = "Write access" },
            },
        },
    });
});

var app = builder.Build();
app.Run();
