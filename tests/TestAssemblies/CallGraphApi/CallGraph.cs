using Microsoft.OpenApi;

namespace CallGraphApi;

/// <summary>Helpers of the call graph.</summary>
public static class CallGraph
{
    /// <summary>Calls level 2 twice.</summary>
    public static void Level01(IServiceCollection services, bool condition)
    {
        Level02(services, condition);
        Level02(services, condition);
    }

    /// <summary>Calls level 3 twice.</summary>
    public static void Level02(IServiceCollection services, bool condition)
    {
        Level03(services, condition);
        Level03(services, condition);
    }

    /// <summary>Calls level 4 twice.</summary>
    public static void Level03(IServiceCollection services, bool condition)
    {
        Level04(services, condition);
        Level04(services, condition);
    }

    /// <summary>Calls level 5 twice.</summary>
    public static void Level04(IServiceCollection services, bool condition)
    {
        Level05(services, condition);
        Level05(services, condition);
    }

    /// <summary>Calls level 6 twice.</summary>
    public static void Level05(IServiceCollection services, bool condition)
    {
        Level06(services, condition);
        Level06(services, condition);
    }

    /// <summary>Calls level 7 twice.</summary>
    public static void Level06(IServiceCollection services, bool condition)
    {
        Level07(services, condition);
        Level07(services, condition);
    }

    /// <summary>Calls level 8 twice.</summary>
    public static void Level07(IServiceCollection services, bool condition)
    {
        Level08(services, condition);
        Level08(services, condition);
    }

    /// <summary>Calls level 9 twice.</summary>
    public static void Level08(IServiceCollection services, bool condition)
    {
        Level09(services, condition);
        Level09(services, condition);
    }

    /// <summary>Calls level 10 twice.</summary>
    public static void Level09(IServiceCollection services, bool condition)
    {
        Level10(services, condition);
        Level10(services, condition);
    }

    /// <summary>Calls level 11 twice.</summary>
    public static void Level10(IServiceCollection services, bool condition)
    {
        Level11(services, condition);
        Level11(services, condition);
    }

    /// <summary>Calls level 12 twice.</summary>
    public static void Level11(IServiceCollection services, bool condition)
    {
        Level12(services, condition);
        Level12(services, condition);
    }

    /// <summary>Calls level 13 twice.</summary>
    public static void Level12(IServiceCollection services, bool condition)
    {
        Level13(services, condition);
        Level13(services, condition);
    }

    /// <summary>Calls level 14 twice.</summary>
    public static void Level13(IServiceCollection services, bool condition)
    {
        Level14(services, condition);
        Level14(services, condition);
    }

    /// <summary>Calls level 15 twice.</summary>
    public static void Level14(IServiceCollection services, bool condition)
    {
        Level15(services, condition);
        Level15(services, condition);
    }

    /// <summary>Calls level 16 twice.</summary>
    public static void Level15(IServiceCollection services, bool condition)
    {
        Level16(services, condition);
        Level16(services, condition);
    }

    /// <summary>Calls level 17 twice.</summary>
    public static void Level16(IServiceCollection services, bool condition)
    {
        Level17(services, condition);
        Level17(services, condition);
    }

    /// <summary>Calls level 18 twice.</summary>
    public static void Level17(IServiceCollection services, bool condition)
    {
        Level18(services, condition);
        Level18(services, condition);
    }

    /// <summary>Calls level 19 twice.</summary>
    public static void Level18(IServiceCollection services, bool condition)
    {
        Level19(services, condition);
        Level19(services, condition);
    }

    /// <summary>Calls level 20 twice.</summary>
    public static void Level19(IServiceCollection services, bool condition)
    {
        Level20(services, condition);
        Level20(services, condition);
    }

    /// <summary>Calls level 21 twice.</summary>
    public static void Level20(IServiceCollection services, bool condition)
    {
        Level21(services, condition);
        Level21(services, condition);
    }

    /// <summary>Calls level 22 twice.</summary>
    public static void Level21(IServiceCollection services, bool condition)
    {
        Level22(services, condition);
        Level22(services, condition);
    }

    /// <summary>Calls level 23 twice.</summary>
    public static void Level22(IServiceCollection services, bool condition)
    {
        Level23(services, condition);
        Level23(services, condition);
    }

    /// <summary>Calls level 24 twice.</summary>
    public static void Level23(IServiceCollection services, bool condition)
    {
        Level24(services, condition);
        Level24(services, condition);
    }

    /// <summary>Calls level 25 twice.</summary>
    public static void Level24(IServiceCollection services, bool condition)
    {
        Level25(services, condition);
        Level25(services, condition);
    }

    /// <summary>Calls level 26 twice.</summary>
    public static void Level25(IServiceCollection services, bool condition)
    {
        Level26(services, condition);
        Level26(services, condition);
    }

    /// <summary>Calls level 27 twice.</summary>
    public static void Level26(IServiceCollection services, bool condition)
    {
        Level27(services, condition);
        Level27(services, condition);
    }

    /// <summary>Calls level 28 twice.</summary>
    public static void Level27(IServiceCollection services, bool condition)
    {
        Level28(services, condition);
        Level28(services, condition);
    }

    /// <summary>Calls level 29 twice.</summary>
    public static void Level28(IServiceCollection services, bool condition)
    {
        Level29(services, condition);
        Level29(services, condition);
    }

    /// <summary>Calls level 30 twice.</summary>
    public static void Level29(IServiceCollection services, bool condition)
    {
        Level30(services, condition);
        Level30(services, condition);
    }

    /// <summary>The last level: the only condition of the graph.</summary>
    public static void Level30(IServiceCollection services, bool condition)
    {
        if (condition)
        {
            services.AddSwaggerGen(c =>
            {
                c.AddSecurityDefinition("G_DeepCondition", new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.ApiKey,
                    In = ParameterLocation.Header,
                    Name = "X-G-DeepCondition",
                });
            });
        }
    }

    /// <summary>Registers one scheme in each branch of an if/else.</summary>
    public static void AddInBothBranches(IServiceCollection services, bool condition)
    {
        if (condition)
        {
            services.AddSwaggerGen(c =>
            {
                c.AddSecurityDefinition("G_BranchIf", new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.ApiKey,
                    In = ParameterLocation.Header,
                    Name = "X-G-BranchIf",
                });
            });
        }
        else
        {
            services.AddSwaggerGen(c =>
            {
                c.AddSecurityDefinition("G_BranchElse", new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.ApiKey,
                    In = ParameterLocation.Header,
                    Name = "X-G-BranchElse",
                });
            });
        }
    }

    /// <summary>Registers the shared scheme.</summary>
    public static void AddShared(IServiceCollection services)
    {
        services.AddSwaggerGen(c =>
        {
            c.AddSecurityDefinition("G_Shared", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = "X-G-Shared",
            });
        });
    }
}
