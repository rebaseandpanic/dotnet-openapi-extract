namespace StartupTypeofApi;

/// <summary>Entry point: the host is built from the Startup type given by <c>typeof</c>.</summary>
public static class Program
{
    /// <summary>Builds and runs the web host.</summary>
    public static void Main(string[] args)
    {
        Microsoft.AspNetCore.WebHost.CreateDefaultBuilder(args)
            .UseStartup(typeof(Startup))
            .Build()
            .Run();
    }
}
