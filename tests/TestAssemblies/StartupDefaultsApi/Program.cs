namespace StartupDefaultsApi;

/// <summary>Entry point: the generic host takes its web host from <see cref="Startup"/>.</summary>
public static class Program
{
    /// <summary>Builds and runs the host.</summary>
    public static void Main(string[] args)
    {
        Host.CreateDefaultBuilder(args)
            .ConfigureWebHostDefaults(web => web.UseStartup<Startup>())
            .Build()
            .Run();
    }
}
