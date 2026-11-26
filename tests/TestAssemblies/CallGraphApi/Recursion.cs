using Microsoft.OpenApi;

namespace CallGraphApi;

/// <summary>Recursive helpers.</summary>
public static class Recursion
{
    /// <summary>Calls <see cref="Pong"/> under the condition; registers its own scheme under it too.</summary>
    public static void Ping(IServiceCollection services, bool condition)
    {
        if (condition)
        {
            Pong(services, condition);
            services.AddSwaggerGen(c =>
            {
                c.AddSecurityDefinition("G_Ping", new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.ApiKey,
                    In = ParameterLocation.Header,
                    Name = "X-G-Ping",
                });
            });
        }
    }

    /// <summary>Calls <see cref="Ping"/> under the condition; registers its own scheme under it too.</summary>
    public static void Pong(IServiceCollection services, bool condition)
    {
        if (condition)
        {
            Ping(services, condition);
            services.AddSwaggerGen(c =>
            {
                c.AddSecurityDefinition("G_Pong", new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.ApiKey,
                    In = ParameterLocation.Header,
                    Name = "X-G-Pong",
                });
            });
        }
    }

    /// <summary>Calls itself under the condition, then registers a scheme under the condition.</summary>
    public static void SelfRecursive(IServiceCollection services, bool condition)
    {
        if (condition)
        {
            SelfRecursive(services, !condition);
        }

        if (condition)
        {
            services.AddSwaggerGen(c =>
            {
                c.AddSecurityDefinition("G_AfterRecursion", new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.ApiKey,
                    In = ParameterLocation.Header,
                    Name = "X-G-AfterRecursion",
                });
            });
        }
    }
}
