namespace StartupBranchApi;

/// <summary>Entry point: the Startup type depends on the environment variable.</summary>
public static class Program
{
    /// <summary>Builds and runs the web host.</summary>
    public static void Main(string[] args)
    {
        var host = Microsoft.AspNetCore.WebHost.CreateDefaultBuilder(args);
        if (Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") == "Development")
        {
            host.UseStartup<DevStartup>();
        }
        else
        {
            host.UseStartup<ProdStartup>();
        }

        host.Build().Run();
    }
}
