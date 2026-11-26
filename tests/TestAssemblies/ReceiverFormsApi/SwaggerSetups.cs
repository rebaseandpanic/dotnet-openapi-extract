using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace ReceiverFormsApi;

/// <summary>Called directly on a receiver of unknown exact type. Base body.</summary>
public class UnknownSetupBase
{
    /// <summary>Declares the scheme with the base header.</summary>
    public virtual void Configure(SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("R_UnknownDirect", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-Api-Key",
        });
    }
}

/// <summary>Called directly on a receiver of unknown exact type. Overriding body.</summary>
public class UnknownSetup : UnknownSetupBase
{
    /// <summary>Declares the scheme with the overriding header.</summary>
    public override void Configure(SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("R_UnknownDirect", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-R-UnknownDirect-Override",
        });
    }
}

/// <summary>Passed as a method group of a receiver of unknown exact type. Base body.</summary>
public class GroupSetupBase
{
    /// <summary>Declares the scheme with the base header.</summary>
    public virtual void Configure(SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("R_UnknownGroup", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-Api-Key",
        });
    }
}

/// <summary>Passed as a method group of a receiver of unknown exact type. Overriding body.</summary>
public class GroupSetup : GroupSetupBase
{
    /// <summary>Declares the scheme with the overriding header.</summary>
    public override void Configure(SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("R_UnknownGroup", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-R-UnknownGroup-Override",
        });
    }
}

/// <summary>Called on an object created with new. Base body.</summary>
public class CreatedSetupBase
{
    /// <summary>Declares the scheme with the base header.</summary>
    public virtual void Configure(SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("R_Created", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-Api-Key",
        });
    }
}

/// <summary>Called on an object created with new. Overriding body.</summary>
public class CreatedSetup : CreatedSetupBase
{
    /// <summary>Declares the scheme with the overriding header.</summary>
    public override void Configure(SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("R_Created", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-R-Created-Override",
        });
    }
}

/// <summary>Called directly on a receiver of a sealed type. Base body.</summary>
public class SealedSetupBase
{
    /// <summary>Declares the scheme with the base header.</summary>
    public virtual void Configure(SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("R_SealedDirect", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-Api-Key",
        });
    }
}

/// <summary>Called directly on a receiver of a sealed type. Overriding body.</summary>
public sealed class SealedSetup : SealedSetupBase
{
    /// <summary>Declares the scheme with the overriding header.</summary>
    public override void Configure(SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("R_SealedDirect", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-R-SealedDirect-Override",
        });
    }
}

/// <summary>Passed as a method group of a receiver of a sealed type. Base body.</summary>
public class SealedGroupSetupBase
{
    /// <summary>Declares the scheme with the base header.</summary>
    public virtual void Configure(SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("R_SealedGroup", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-Api-Key",
        });
    }
}

/// <summary>Passed as a method group of a receiver of a sealed type. Overriding body.</summary>
public sealed class SealedGroupSetup : SealedGroupSetupBase
{
    /// <summary>Declares the scheme with the overriding header.</summary>
    public override void Configure(SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("R_SealedGroup", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-R-SealedGroup-Override",
        });
    }
}

/// <summary>Passed to AddSwaggerGen as a static method group.</summary>
public static class StaticSetup
{
    /// <summary>Declares the scheme of the static group.</summary>
    public static void Configure(SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("R_StaticGroup", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-R-StaticGroup",
        });
    }
}

/// <summary>Creates the Swagger helpers; the class of the unknown receivers depends on the environment.</summary>
public static class SetupFactory
{
    /// <summary>Returns the overriding class in Development and the base class elsewhere.</summary>
    public static UnknownSetupBase CreateUnknown(IWebHostEnvironment environment) =>
        environment.IsDevelopment() ? new UnknownSetup() : new UnknownSetupBase();

    /// <summary>Returns the overriding class in Development and the base class elsewhere.</summary>
    public static GroupSetupBase CreateGroup(IWebHostEnvironment environment) =>
        environment.IsDevelopment() ? new GroupSetup() : new GroupSetupBase();

    /// <summary>Returns the sealed helper.</summary>
    public static SealedSetup CreateSealed() => new();

    /// <summary>Returns the sealed helper passed as a method group.</summary>
    public static SealedGroupSetup CreateSealedGroup() => new();
}
