using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace TraversalFormsApi;

/// <summary>Static Swagger helpers of the application.</summary>
public static class SwaggerSetup
{
    /// <summary>Passed to AddSwaggerGen as a method group.</summary>
    public static void ConfigureStaticGroup(SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("F_StaticGroup", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-F-StaticGroup",
        });
        c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference("F_StaticGroup", document)] = [],
        });
    }

    /// <summary>Called from a lambda passed to AddSwaggerGen.</summary>
    public static void ConfigureHelperLambda(SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("F_HelperLambda", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-F-HelperLambda",
        });
        c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference("F_HelperLambda", document)] = [],
        });
    }

    /// <summary>Assigned to a delegate variable as a method group.</summary>
    public static void ConfigureDelegateGroup(SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("F_DelegateGroup", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-F-DelegateGroup",
        });
        c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference("F_DelegateGroup", document)] = [],
        });
    }

    /// <summary>
    /// Registers SwaggerGen through delegate variables declared here: a lambda, an anonymous method
    /// and a method group.
    /// </summary>
    public static void AddDelegateHelper(IServiceCollection services)
    {
        Action<SwaggerGenOptions> configure = c =>
        {
            c.AddSecurityDefinition("F_DelegateHelper", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = "X-F-DelegateHelper",
            });
            c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference("F_DelegateHelper", document)] = [],
            });
        };
        services.AddSwaggerGen(configure);

        Action<SwaggerGenOptions> anonymous = delegate (SwaggerGenOptions c)
        {
            c.AddSecurityDefinition("F_DelegateHelperAnonymous", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = "X-F-DelegateHelperAnonymous",
            });
            c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference("F_DelegateHelperAnonymous", document)] = [],
            });
        };
        services.AddSwaggerGen(anonymous);

        Action<SwaggerGenOptions> group = ConfigureHelperGroup;
        services.AddSwaggerGen(group);
    }

    /// <summary>Assigned to a delegate variable as a method group inside <see cref="AddDelegateHelper"/>.</summary>
    public static void ConfigureHelperGroup(SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("F_DelegateHelperGroup", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-F-DelegateHelperGroup",
        });
        c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference("F_DelegateHelperGroup", document)] = [],
        });
    }

    /// <summary>Registers SwaggerGen on the collection it receives.</summary>
    public static void AddToCollection(IServiceCollection services)
    {
        services.AddSwaggerGen(c =>
        {
            c.AddSecurityDefinition("F_CollectionParameter", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = "X-F-CollectionParameter",
            });
            c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference("F_CollectionParameter", document)] = [],
            });
        });
    }
}

/// <summary>Swagger helper called on an object created in a straight line.</summary>
public class InstanceSetup
{
    /// <summary>Declares the scheme of the instance method form.</summary>
    public void Configure(SwaggerGenOptions c)
    {
        c.AddSecurityDefinition("F_InstanceMethod", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = "X-F-InstanceMethod",
        });
        c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference("F_InstanceMethod", document)] = [],
        });
    }
}
