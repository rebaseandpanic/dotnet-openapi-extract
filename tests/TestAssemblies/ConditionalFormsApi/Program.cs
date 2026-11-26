using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;
using ConditionalFormsApi;

var builder = WebApplication.CreateBuilder(args);
var isDevelopment = builder.Environment.IsDevelopment();
var mode = builder.Configuration["Mode"];

// Registered in every start.
builder.Services.AddSwaggerGen(c =>
{
    c.AddSecurityDefinition("C_Unconditional", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = "X-C-Unconditional",
    });
});

// Both branches of if/else inside one registration.
builder.Services.AddSwaggerGen(c =>
{
    if (isDevelopment)
    {
        c.AddSecurityDefinition("C_IfBranch", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-C-IfBranch",
        });
    }
    else
    {
        c.AddSecurityDefinition("C_ElseBranch", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-C-ElseBranch",
        });
    }
});

// Case label.
switch (mode)
{
    case "switch":
        builder.Services.AddSwaggerGen(c =>
        {
            c.AddSecurityDefinition("C_SwitchCase", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = "X-C-SwitchCase",
            });
        });
        break;
}

// Arm of a switch expression.
_ = mode switch
{
    "arm" => builder.Services.AddSwaggerGen(c =>
    {
        c.AddSecurityDefinition("C_SwitchArm", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-C-SwitchArm",
        });
    }),
    _ => builder.Services,
};

// Arm of the conditional operator.
_ = isDevelopment
    ? builder.Services.AddSwaggerGen(c =>
    {
        c.AddSecurityDefinition("C_ConditionalArm", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-C-ConditionalArm",
        });
    })
    : builder.Services;

// Loop body.
foreach (var documentName in new[] { "loop" })
{
    builder.Services.AddSwaggerGen(c =>
    {
        c.AddSecurityDefinition("C_Loop", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-C-Loop",
        });
    });
}

// Catch block.
try
{
    _ = int.Parse(mode ?? string.Empty);
}
catch (FormatException)
{
    builder.Services.AddSwaggerGen(c =>
    {
        c.AddSecurityDefinition("C_Catch", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-C-Catch",
        });
    });
}

// Right side of &&, || and ??.
_ = isDevelopment && builder.Services.AddSwaggerGen(c =>
{
    c.AddSecurityDefinition("C_LogicalAnd", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = "X-C-LogicalAnd",
    });
}) != null;
_ = isDevelopment || builder.Services.AddSwaggerGen(c =>
{
    c.AddSecurityDefinition("C_LogicalOr", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = "X-C-LogicalOr",
    });
}) != null;
IServiceCollection? spareServices = SpareServices.Find();
_ = spareServices ?? builder.Services.AddSwaggerGen(c =>
{
    c.AddSecurityDefinition("C_Coalesce", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = "X-C-Coalesce",
    });
});

// Conditional access.
IServiceCollection? hostServices = builder.Services;
hostServices?.AddSwaggerGen(c =>
{
    c.AddSecurityDefinition("C_ConditionalAccess", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = "X-C-ConditionalAccess",
    });
});

// Code after a conditional return and a conditional throw (in helpers), break, continue and goto.
ConditionalSetup.AddAfterReturn(builder.Services, isDevelopment);
ConditionalSetup.AddAfterThrow(builder.Services, isDevelopment);

do
{
    if (isDevelopment)
    {
        break;
    }

    builder.Services.AddSwaggerGen(c =>
    {
        c.AddSecurityDefinition("C_AfterBreak", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-C-AfterBreak",
        });
    });
}
while (false);

do
{
    if (isDevelopment)
    {
        continue;
    }

    builder.Services.AddSwaggerGen(c =>
    {
        c.AddSecurityDefinition("C_AfterContinue", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-C-AfterContinue",
        });
    });
}
while (false);

if (isDevelopment)
{
    goto AfterGoto;
}

builder.Services.AddSwaggerGen(c =>
{
    c.AddSecurityDefinition("C_AfterGoto", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = "X-C-AfterGoto",
    });
});
AfterGoto:

// Delegate chosen by the conditional operator.
builder.Services.Configure<SwaggerGenOptions>(isDevelopment ? ConditionalSetup.ConfigureDevelopment : ConditionalSetup.ConfigureProduction);

// Arguments chosen by the conditional operator.
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", isDevelopment
        ? new OpenApiInfo { Title = "Development", Version = "1.0" }
        : new OpenApiInfo { Title = "Production", Version = "1.0" });
    c.AddSecurityDefinition("C_ArgumentChoice", isDevelopment
        ? new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-Development" }
        : new OpenApiSecurityScheme { Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-Production" });
});

var app = builder.Build();
app.Run();
