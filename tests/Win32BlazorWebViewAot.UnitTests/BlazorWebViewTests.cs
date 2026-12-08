using Microsoft.Extensions.FileProviders;
using Win32BlazorWebViewAot;
using Win32BlazorWebViewAot.UnitTests.Fixtures;
using Xunit;

namespace Win32BlazorWebViewAot.UnitTests;

/// <summary>
/// Tests how the two content sources are combined into the provider that serves browser requests
/// (<see cref="BlazorWebView.ComposeContentProvider"/>). Both are rooted at the site root, so one path returns
/// one file — which a published executable needs, because its content is stored only inside the assembly.
/// </summary>
public sealed class BlazorWebViewTests : IDisposable
{
    private readonly TempContentRoot _appRoot;
    private readonly TempContentRoot _embeddedSite;

    public BlazorWebViewTests()
    {
        // The app root stands in for the folder beside the executable; its wwwroot stays empty here, which
        // matches a published app.
        _appRoot = new TempContentRoot();

        // This provider stands in for content compiled into the assembly: rooted at the base folder and named
        // by site path, as the build does.
        _embeddedSite = new TempContentRoot();
        _embeddedSite.WriteFile("index.html", "<html>ROOT</html>");
        _embeddedSite.WriteFile(Path.Combine("admin", "index.html"), "<html>ADMIN</html>");
        _embeddedSite.WriteFile(Path.Combine("admin", "css", "app.css"), "/* ADMIN */");
    }

    public void Dispose()
    {
        _appRoot.Dispose();
        _embeddedSite.Dispose();
    }

    /// <summary>A disk folder used as embedded content: same naming, no assembly needed.</summary>
    private IFileProvider Embedded() => new PhysicalFileProvider(_embeddedSite.Path);

    private static string Read(IFileInfo file)
    {
        using var reader = new StreamReader(file.CreateReadStream());
        return reader.ReadToEnd();
    }

    /// <summary>
    /// A host page inside the site root resolves to a path inside that root, and the provider must return that
    /// path — here out of embedded content only, which is all a published executable has. This pairing returned
    /// the site root's page while the locator and the provider used different folders.
    /// </summary>
    [Fact]
    public void ComposeContentProvider_NestedHostPage_ServesThePathTheLocatorNames()
    {
        var (_, hostPageFullPath) = HostPageLocator.Resolve(
            @"wwwroot\admin\index.html",
            _appRoot.Path,
            Embedded()
        );
        var (contentRootDir, hostPageRelativePath) = HostPageLocator.ResolveContentRoot(
            hostPageFullPath,
            _appRoot.Path
        );

        Assert.Equal(Path.GetFullPath(Path.Combine(_appRoot.Path, "wwwroot")), contentRootDir);

        var provider = BlazorWebView.ComposeContentProvider(Embedded(), new NullFileProvider());

        Assert.Equal("<html>ADMIN</html>", Read(provider.GetFileInfo(hostPageRelativePath)));
    }

    /// <summary>The same pairing for a host page at the site root itself, which is the usual layout.</summary>
    [Fact]
    public void ComposeContentProvider_RootHostPage_ServesTheRootDocument()
    {
        var (_, hostPageFullPath) = HostPageLocator.Resolve(
            "wwwroot/index.html",
            _appRoot.Path,
            Embedded()
        );
        var (contentRootDir, hostPageRelativePath) = HostPageLocator.ResolveContentRoot(
            hostPageFullPath,
            _appRoot.Path
        );

        Assert.Equal(Path.GetFullPath(Path.Combine(_appRoot.Path, "wwwroot")), contentRootDir);

        var provider = BlazorWebView.ComposeContentProvider(Embedded(), new NullFileProvider());

        Assert.Equal("<html>ROOT</html>", Read(provider.GetFileInfo(hostPageRelativePath)));
    }

    /// <summary>Embedded content serves every site path: files in a nested folder and the file at the root.</summary>
    [Fact]
    public void ComposeContentProvider_EmbeddedOnly_ServesEverySitePath()
    {
        var provider = BlazorWebView.ComposeContentProvider(Embedded(), new NullFileProvider());

        Assert.Equal("<html>ROOT</html>", Read(provider.GetFileInfo("index.html")));
        Assert.Equal("<html>ADMIN</html>", Read(provider.GetFileInfo("admin/index.html")));
        Assert.Equal("/* ADMIN */", Read(provider.GetFileInfo("admin/css/app.css")));
    }

    [Fact]
    public void ComposeContentProvider_NoEmbeddedContent_ServesTheDiskFiles()
    {
        using var disk = new TempContentRoot();
        disk.WriteFile("index.html", "<html>DISK</html>");

        var provider = BlazorWebView.ComposeContentProvider(
            null,
            new PhysicalFileProvider(disk.Path)
        );

        Assert.Equal("<html>DISK</html>", Read(provider.GetFileInfo("index.html")));
    }

    /// <summary>
    /// With both sources present, embedded content is returned first, and a file that exists only on disk is
    /// still served.
    /// </summary>
    [Fact]
    public void ComposeContentProvider_DiskAndEmbedded_EmbeddedFirstDiskFillsGaps()
    {
        using var disk = new TempContentRoot();
        disk.WriteFile("index.html", "<html>DISK</html>");
        disk.WriteFile(Path.Combine("admin", "sibling.js"), "// DISK ONLY");

        var provider = BlazorWebView.ComposeContentProvider(
            Embedded(),
            new PhysicalFileProvider(disk.Path)
        );

        Assert.Equal("<html>ROOT</html>", Read(provider.GetFileInfo("index.html")));
        Assert.Equal("// DISK ONLY", Read(provider.GetFileInfo("admin/sibling.js")));
    }
}
