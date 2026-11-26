namespace TraversalFormsApi;

// Probes for "user code is never executed": each one leaves a marker file when its code runs.
// Extraction reads sources and metadata only, so building a document must leave no marker.

/// <summary>Writes the marker files of the execution probes.</summary>
public static class ProbeMarker
{
    /// <summary>Directory under the temp path that holds the marker files.</summary>
    public const string DirectoryName = "openapi-extract-execution-probe";

    /// <summary>Creates the marker named <paramref name="probe"/>.</summary>
    public static void Touch(string probe)
    {
        var directory = Path.Combine(Path.GetTempPath(), DirectoryName);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, probe), probe);
    }
}
