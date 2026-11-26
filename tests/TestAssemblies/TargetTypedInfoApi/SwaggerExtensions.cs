namespace TargetTypedInfoApi;

/// <summary>Swagger registration of the application.</summary>
public static class SwaggerExtensions
{
    /// <summary>Registers SwaggerGen with the document info written with target-typed new().</summary>
    public static IServiceCollection AddTargetTypedSwagger(this IServiceCollection services)
    {
        return services.AddSwaggerGen(c => c.SwaggerDoc("v1", new()
        {
            Title = "Target Typed Info",
            Version = "1.0",
            License = new() { Name = "Target Typed Info License", Url = new Uri("https://license.example.com/target-typed-info") },
        }));
    }
}
