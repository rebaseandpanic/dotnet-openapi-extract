namespace StartupByNameApi;

/// <summary>Entry point: the Startup type is looked up by assembly name.</summary>
public static class Program
{
    /// <summary>Builds and runs the web host.</summary>
    public static void Main(string[] args)
    {
        Microsoft.AspNetCore.WebHost.CreateDefaultBuilder(args)
            .UseStartup("StartupByNameApi")
            .Build()
            .Run();
    }
}
