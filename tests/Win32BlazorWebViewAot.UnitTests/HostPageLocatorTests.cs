using Microsoft.Extensions.FileProviders;
using Win32BlazorWebViewAot;
using Win32BlazorWebViewAot.UnitTests.Fixtures;
using Xunit;

namespace Win32BlazorWebViewAot.UnitTests;

/// <summary>
/// Tests how the host page is located (<see cref="HostPageLocator"/>). An application can point at its HTML on disk next to the
/// executable, or carry it inside the assembly — a single-file publish has no content folder beside it — and both have to resolve.
/// When neither has it, the message is the developer's only lead, so it must name what was asked for, where it looked, and how to
/// make the build embed the page.
/// </summary>
public sealed class HostPageLocatorTests : IClassFixture<TempContentRoot>
{
    private readonly TempContentRoot _root;

    public HostPageLocatorTests(TempContentRoot root) => _root = root;

    [Fact]
    public void Resolve_FindsHostPageOnDisk()
    {
        var written = _root.WriteFile(Path.Combine("wwwroot", "index.html"));

        var (appRootDir, hostPageFullPath) = HostPageLocator.Resolve(
            @"wwwroot\index.html",
            _root.Path
        );

        Assert.Equal(written, hostPageFullPath);
        Assert.Equal(_root.Path, appRootDir);
    }

    [Fact]
    public void Resolve_AbsoluteHostPagePath_IsUsedAsGiven()
    {
        var written = _root.WriteFile("absolute.html");

        var (_, hostPageFullPath) = HostPageLocator.Resolve(written, _root.Path);

        Assert.Equal(written, hostPageFullPath);
    }

    [Fact]
    public void Resolve_MissingHostPage_ThrowsNamingThePathSearched()
    {
        var ex = Assert.Throws<FileNotFoundException>(() =>
            HostPageLocator.Resolve("wwwroot/missing.html", _root.Path)
        );

        Assert.Contains("wwwroot/missing.html", ex.Message, StringComparison.Ordinal);
        Assert.Contains("Win32BlazorWebViewAotEmbedContent", ex.Message, StringComparison.Ordinal);
        Assert.NotNull(ex.FileName);
        Assert.Contains(ex.FileName!, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    // An executable may carry its own HTML, and then no file sits next to it at all.
    public void Resolve_EmbeddedOnlyHostPage_ResolvesThroughProvider()
    {
        using var embedded = new TempContentRoot();
        embedded.WriteFile("index.html");

        var (_, hostPageFullPath) = HostPageLocator.Resolve(
            "wwwroot/index.html",
            _root.Path,
            new PhysicalFileProvider(embedded.Path)
        );

        Assert.EndsWith("index.html", hostPageFullPath, StringComparison.Ordinal);
    }

    /// <summary>
    /// A host page named under a folder resolves inside that folder. Trying the bare file name first let any embedded root-level
    /// <c>index.html</c> satisfy a request for <c>admin/index.html</c>, and the view then took its content root from a directory
    /// nothing was ever published to.
    /// </summary>
    [Fact]
    public void Resolve_NestedHostPage_ExistsOnlyAsARootFile_Fails()
    {
        using var embedded = new TempContentRoot();
        embedded.WriteFile("index.html");

        var ex = Assert.Throws<FileNotFoundException>(() =>
            HostPageLocator.Resolve(
                "admin/index.html",
                _root.Path,
                new PhysicalFileProvider(embedded.Path)
            )
        );

        Assert.Contains("admin/index.html", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_NestedHostPage_EmbeddedUnderTheSamePath_Resolves()
    {
        using var embedded = new TempContentRoot();
        embedded.WriteFile(Path.Combine("admin", "index.html"));

        var (_, hostPageFullPath) = HostPageLocator.Resolve(
            "admin/index.html",
            _root.Path,
            new PhysicalFileProvider(embedded.Path)
        );

        Assert.EndsWith(
            Path.Combine("admin", "index.html"),
            hostPageFullPath,
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData("", "valid")]
    [InlineData("   ", "valid")]
    [InlineData("valid", "")]
    [InlineData("valid", "   ")]
    public void Resolve_BlankArguments_Throw(string hostPage, string appRootDir) =>
        Assert.Throws<ArgumentException>(() =>
            HostPageLocator.Resolve(
                hostPage == "valid" ? _root.Path : hostPage,
                appRootDir == "valid" ? _root.Path : appRootDir
            )
        );

    /// <summary>
    /// A page inside the site root uses that root as its content root and is named by its path inside it — the same
    /// naming the embedded content and the development static-web-assets manifest use. Rooting at the page's own
    /// folder instead returned the file at the site root for the first document request.
    /// </summary>
    [Theory]
    [InlineData("wwwroot", @"admin\index.html", "admin/index.html")]
    [InlineData("wwwroot", @"a\b\page.html", "a/b/page.html")]
    [InlineData("wwwroot", "index.html", "index.html")]
    [InlineData("assets", @"admin\index.html", "admin/index.html")]
    public void ResolveContentRoot_PageBelowTheSiteRoot_KeepsThatRoot(
        string baseFolder,
        string pageBelowRoot,
        string expectedRelative
    )
    {
        var full = Path.Combine(_root.Path, baseFolder, pageBelowRoot);

        var (contentRootDir, hostPageRelativePath) = HostPageLocator.ResolveContentRoot(
            full,
            _root.Path,
            baseFolder
        );

        Assert.Equal(Path.GetFullPath(Path.Combine(_root.Path, baseFolder)), contentRootDir);
        Assert.Equal(expectedRelative, hostPageRelativePath);
    }

    /// <summary>The folder name is matched the way Windows matches paths: without regard to case.</summary>
    [Fact]
    public void ResolveContentRoot_SiteRootComparedCaseInsensitively()
    {
        var full = Path.Combine(_root.Path, "WWWROOT", "admin", "index.html");

        var (contentRootDir, hostPageRelativePath) = HostPageLocator.ResolveContentRoot(
            full,
            _root.Path
        );

        Assert.Equal(Path.GetFullPath(Path.Combine(_root.Path, "wwwroot")), contentRootDir);
        Assert.Equal("admin/index.html", hostPageRelativePath);
    }

    /// <summary>A page outside the site root, such as one beside the executable, uses its own folder.</summary>
    [Fact]
    public void ResolveContentRoot_PageOutsideTheSiteRoot_TakesItsOwnFolder()
    {
        var full = Path.Combine(_root.Path, "index.html");

        var (contentRootDir, hostPageRelativePath) = HostPageLocator.ResolveContentRoot(
            full,
            _root.Path
        );

        Assert.Equal(Path.GetFullPath(_root.Path), contentRootDir);
        Assert.Equal("index.html", hostPageRelativePath);
    }

    /// <summary>A page outside the application root likewise uses its own folder.</summary>
    [Fact]
    public void ResolveContentRoot_PageOutsideTheApplicationRoot_TakesItsOwnFolder()
    {
        var outside = Path.Combine(
            Path.GetTempPath(),
            "w32bza-outside-" + Guid.NewGuid().ToString("N"),
            "index.html"
        );

        var (contentRootDir, hostPageRelativePath) = HostPageLocator.ResolveContentRoot(
            outside,
            _root.Path
        );

        Assert.Equal(Path.GetFullPath(Path.GetDirectoryName(outside)!), contentRootDir);
        Assert.Equal("index.html", hostPageRelativePath);
    }

    /// <summary>With no base folder there is no site root, so the page's own folder is used.</summary>
    [Fact]
    public void ResolveContentRoot_NoBaseFolder_UsesTheFolderHoldingThePage()
    {
        var full = Path.Combine(_root.Path, "wwwroot", "admin", "index.html");

        var (contentRootDir, hostPageRelativePath) = HostPageLocator.ResolveContentRoot(
            full,
            _root.Path,
            string.Empty
        );

        Assert.Equal(
            Path.GetFullPath(Path.Combine(_root.Path, "wwwroot", "admin")),
            contentRootDir
        );
        Assert.Equal("index.html", hostPageRelativePath);
    }

    [Theory]
    [InlineData("", "valid")]
    [InlineData("   ", "valid")]
    [InlineData("valid", "")]
    [InlineData("valid", "   ")]
    public void ResolveContentRoot_BlankArguments_Throw(
        string hostPageFullPath,
        string appRootDir
    ) =>
        Assert.Throws<ArgumentException>(() =>
            HostPageLocator.ResolveContentRoot(
                hostPageFullPath == "valid" ? _root.Path : hostPageFullPath,
                appRootDir == "valid" ? _root.Path : appRootDir
            )
        );
}
