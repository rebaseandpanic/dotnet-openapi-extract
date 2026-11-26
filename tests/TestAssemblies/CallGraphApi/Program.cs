using Microsoft.OpenApi;
using CallGraphApi;

var builder = WebApplication.CreateBuilder(args);
var isDevelopment = builder.Environment.IsDevelopment();

builder.Services.AddSwaggerGen(c =>
{
    c.AddSecurityDefinition("G_Root", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = "X-G-Root",
    });
});

// Every level calls the next one twice; the condition is in the last level only.
CallGraph.Level01(builder.Services, isDevelopment);

// One helper with the same arguments in both branches of an if/else.
if (isDevelopment)
{
    CallGraph.AddInEitherBranch(builder.Services);
}
else
{
    CallGraph.AddInEitherBranch(builder.Services);
}

// The same helper first under a condition, then unconditionally.
if (isDevelopment)
{
    CallGraph.AddShared(builder.Services);
}

CallGraph.AddShared(builder.Services);

// Mutual recursion entered from two places.
Recursion.Ping(builder.Services, isDevelopment);
Recursion.Pong(builder.Services, isDevelopment);

// Self-recursion under a condition, followed by one more conditional registration.
Recursion.SelfRecursive(builder.Services, isDevelopment);

var app = builder.Build();
app.Run();
