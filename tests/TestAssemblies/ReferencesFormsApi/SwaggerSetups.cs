using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace ReferencesFormsApi;

/// <summary>Swagger helper whose exact type is chosen at run time. Base body.</summary>
public class SwaggerSetupBase
{
    /// <summary>Declares A_Receiver with the base header.</summary>
    public virtual void Configure(SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("A_Receiver", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-Api-Key",
        });
    }
}

/// <summary>Swagger helper whose exact type is chosen at run time. Overriding body.</summary>
public class SwaggerSetup : SwaggerSetupBase
{
    /// <summary>Declares A_Receiver with the overriding header.</summary>
    public override void Configure(SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("A_Receiver", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-Override-Key",
        });
    }
}

/// <summary>Creates the Swagger helper.</summary>
public static class SwaggerSetupFactory
{
    /// <summary>Returns the overriding class in Development and the base class elsewhere.</summary>
    public static SwaggerSetupBase Create(IWebHostEnvironment environment) =>
        environment.IsDevelopment() ? new SwaggerSetup() : new SwaggerSetupBase();
}
