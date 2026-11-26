namespace StartupWebHostApi;

/// <summary>Entry point: the generic host configures its web host with <see cref="Startup"/>.</summary>
public static class Program
{
    /// <summary>Builds and runs the host.</summary>
    public static void Main(string[] args)
    {
        Host.CreateDefaultBuilder(args)
            .ConfigureWebHost(web => web.UseKestrel().UseStartup<Startup>())
            .Build()
            .Run();
    }
}
