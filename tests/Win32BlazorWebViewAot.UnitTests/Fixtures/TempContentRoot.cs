namespace Win32BlazorWebViewAot.UnitTests.Fixtures;

/// <summary>
/// A scratch content root for the tests that resolve files from disk. Each instance owns a uniquely named directory under the
/// system temp folder and deletes it on dispose, which matters because test classes run in parallel and must not see — or delete —
/// each other's files.
/// </summary>
public sealed class TempContentRoot : IDisposable
{
    public string Path { get; }

    public TempContentRoot()
    {
        Path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "w32bza-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(Path);
    }

    /// <summary>Writes a text file under this root, creating parent directories, and returns its full path.</summary>
    public string WriteFile(string relativePath, string content = "<html></html>")
    {
        var fullPath = System.IO.Path.Combine(Path, relativePath);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, content);
        return fullPath;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
            // A scanner can still be holding a just-written file. Leaving one scratch directory behind must not
            // turn tests that passed into a failure.
        }
    }
}
