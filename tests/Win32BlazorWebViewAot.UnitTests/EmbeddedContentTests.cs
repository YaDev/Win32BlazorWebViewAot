using System.Reflection;
using Microsoft.Extensions.FileProviders;
using Win32BlazorWebViewAot;
using Xunit;

namespace Win32BlazorWebViewAot.UnitTests;

/// <summary>
/// Tests how content compiled into an assembly is found (<see cref="EmbeddedContent"/>).
/// </summary>
/// <remarks>
/// <para>
/// The provider this returns answers every request a published window makes for its own HTML, CSS and JavaScript, so the ways it can
/// go wrong are all worth pinning: serving nothing (the resource name is the only thing that ties the request <c>css/app.css</c> to
/// the resource <c>testsite/css/app.css</c>), serving something outside the site folder, and throwing at start-up over an assembly
/// that simply carries no site — a library, or an application whose content stayed on disk.
/// </para>
/// <para>
/// The site here is embedded in this test assembly by its own project file under <c>testsite/</c>, named exactly the way
/// <c>build/Win32BlazorWebViewAot.targets</c> names an application's content, so these tests exercise the real provider over what a
/// real publish produces.
/// </para>
/// </remarks>
public sealed class EmbeddedContentTests
{
    private const string SiteFolder = "testsite";

    private static IFileProvider Provider() =>
        EmbeddedContent.Create(typeof(EmbeddedContentTests).Assembly, SiteFolder)
        ?? throw new InvalidOperationException("The test assembly's embedded site was not found.");

    [Fact]
    public void Create_FindsContentCompiledIntoTheAssembly()
    {
        var file = Provider().GetFileInfo("index.html");

        Assert.True(file.Exists);
        Assert.False(file.IsDirectory);
        Assert.Equal("index.html", file.Name);
        Assert.Null(file.PhysicalPath);
        Assert.Contains("unit-test site", Read(file), StringComparison.Ordinal);
    }

    [Fact]
    public void Create_FindsContentInASubfolder()
    {
        var file = Provider().GetFileInfo("css/app.css");

        Assert.True(file.Exists);
        Assert.Equal("app.css", file.Name);
        Assert.Contains("#123456", Read(file), StringComparison.Ordinal);
    }

    [Fact]
    // The value a content-length header is built from. Counting the bytes the read path delivers keeps the expectation independent of
    // the line endings a checkout happens to write into the fixture file; a fixed number would fail on an autocrlf checkout.
    public void Create_KnowsTheLengthOfAFile()
    {
        var file = Provider().GetFileInfo("index.html");

        Assert.True(file.Length > 0);
        Assert.Equal(CountDeliveredBytes(file), file.Length);
    }

    [Fact]
    // A WebView asks for "/index.html" and a host page candidate may be assembled with backslashes; both are the same file.
    public void Create_AcceptsTheShapesARequestArrivesIn()
    {
        foreach (var path in new[] { "/index.html", "./index.html", @"css\app.css" })
        {
            Assert.True(Provider().GetFileInfo(path).Exists, path);
        }
    }

    [Fact]
    // Nothing dictates the spelling of a URL, and the build embeds whatever case the file had on disk.
    public void Create_LooksUpPathsIgnoringCase()
    {
        Assert.True(Provider().GetFileInfo("INDEX.HTML").Exists);
        Assert.True(Provider().GetFileInfo("CSS/App.CSS").Exists);
    }

    [Fact]
    // The base folder is already applied, so a path that repeats it addresses nothing — the site has no testsite/ inside itself.
    public void Create_DoesNotLookForTheBaseFolderInsideItself()
    {
        Assert.False(Provider().GetFileInfo(SiteFolder + "/index.html").Exists);
    }

    [Fact]
    public void Create_UnknownPath_ReportsMissingWithoutThrowing()
    {
        var file = Provider().GetFileInfo("missing.txt");

        Assert.False(file.Exists);
        Assert.IsType<NotFoundFileInfo>(file);
    }

    [Theory]
    // Content that was not embedded under the site folder is not this provider's to serve, whatever spelling reaches it: a request
    // that walks out and back in would read as a different file than the one the name says.
    [InlineData("../testsite/index.html")]
    [InlineData("/../index.html")]
    [InlineData("css/../../testsite/index.html")]
    [InlineData("./../index.html")]
    public void Create_RefusesPathsThatWalkOutOfTheSite(string path)
    {
        Assert.False(Provider().GetFileInfo(path).Exists);
        Assert.False(Provider().GetDirectoryContents(path).Exists);
    }

    [Fact]
    // The framework's own embedded provider answers this with an empty listing; ours has the names, so it answers. A caller that
    // enumerates the site — a diagnostic page, a host page search — must not be told the folder is empty.
    public void ListsTheRootOfTheSite()
    {
        var entries = Provider().GetDirectoryContents(string.Empty).ToList();

        Assert.True(Provider().GetDirectoryContents(string.Empty).Exists);
        Assert.Equal(new[] { "css", "index.html" }, entries.Select(e => e.Name));
        Assert.True(entries[0].IsDirectory);
        Assert.False(entries[1].IsDirectory);
    }

    [Fact]
    public void ListsASubfolder()
    {
        var entries = Provider().GetDirectoryContents("css").ToList();

        Assert.Single(entries);
        Assert.Equal("app.css", entries[0].Name);
        Assert.Contains("#123456", Read(entries[0]), StringComparison.Ordinal);
    }

    [Fact]
    public void ListsTheRootForTheShapesADirectoryRequestArrivesIn()
    {
        foreach (var path in new[] { "/", ".", @"." })
        {
            Assert.True(Provider().GetDirectoryContents(path).Count() == 2, path);
        }
    }

    [Fact]
    public void ListsNothing_ForAFolderThatWasNotEmbedded()
    {
        var contents = Provider().GetDirectoryContents("nosuchfolder");

        Assert.False(contents.Exists);
        Assert.Empty(contents);
    }

    [Fact]
    // A directory is a name in the tree, not bytes: reading it has to fail loudly rather than hand back something empty.
    public void DirectoryEntries_AreNotFiles()
    {
        var directory = Provider().GetDirectoryContents(string.Empty).Single(e => e.IsDirectory);

        Assert.Equal("css", directory.Name);
        Assert.True(directory.Exists);
        Assert.Null(directory.PhysicalPath);
        Assert.Equal(-1L, directory.Length);
        Assert.Throws<InvalidOperationException>(() => directory.CreateReadStream());
    }

    [Fact]
    // Ordinary for a library, and for an application that keeps its content in a folder beside the executable: there is nothing under
    // the site folder to serve, and a window must still open, on disk content.
    public void Create_AssemblyWithoutASite_ReturnsNull()
    {
        Assert.Null(
            EmbeddedContent.Create(typeof(string).Assembly, EmbeddedContent.DefaultBaseFolder)
        );
    }

    [Fact]
    // This assembly carries one folder only, and asking for another is the same absence as carrying nothing.
    public void Create_FolderThatWasNotEmbedded_ReturnsNull()
    {
        Assert.Null(
            EmbeddedContent.Create(
                typeof(EmbeddedContentTests).Assembly,
                EmbeddedContent.DefaultBaseFolder
            )
        );
    }

    [Fact]
    public void Create_BlankBaseFolder_ReturnsNull()
    {
        Assert.Null(EmbeddedContent.Create(typeof(EmbeddedContentTests).Assembly, "  "));
        Assert.Null(EmbeddedContent.Create(typeof(EmbeddedContentTests).Assembly, string.Empty));
    }

    [Fact]
    public void Create_NullAssembly_ReturnsNull()
    {
        Assert.Null(EmbeddedContent.Create(null, SiteFolder));
    }

    [Fact]
    // Enumerating an assembly's resources is not free and every view of an app asks the same question.
    public void Create_ReturnsTheSameProviderForTheSameAssemblyAndFolder()
    {
        var first = EmbeddedContent.Create(typeof(EmbeddedContentTests).Assembly, SiteFolder);
        var second = EmbeddedContent.Create(typeof(EmbeddedContentTests).Assembly, SiteFolder);

        Assert.Same(first, second);
    }

    [Fact]
    // Content inside an assembly cannot change while the process runs, so nothing is ever told about it — and a watcher handed a
    // token that fires would have callers re-resolving content that is identical.
    public void Watch_NeverFires()
    {
        Assert.False(Provider().Watch("*").ActiveChangeCallbacks);
    }

    private static long CountDeliveredBytes(IFileInfo file)
    {
        using var stream = file.CreateReadStream();
        var buffer = new byte[4096];
        long count = 0;

        for (int read; (read = stream.Read(buffer, 0, buffer.Length)) > 0; )
        {
            count += read;
        }

        return count;
    }

    private static string Read(IFileInfo file)
    {
        using var stream = file.CreateReadStream();
        using var reader = new StreamReader(stream);

        return reader.ReadToEnd();
    }
}
