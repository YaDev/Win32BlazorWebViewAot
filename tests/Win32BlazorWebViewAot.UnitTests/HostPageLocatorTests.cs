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

		var (appRootDir, hostPageFullPath) = HostPageLocator.Resolve(@"wwwroot\index.html", _root.Path);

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
		var ex = Assert.Throws<FileNotFoundException>(() => HostPageLocator.Resolve("wwwroot/missing.html", _root.Path));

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
			"wwwroot/index.html", _root.Path, new PhysicalFileProvider(embedded.Path));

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

		var ex = Assert.Throws<FileNotFoundException>(
			() => HostPageLocator.Resolve("admin/index.html", _root.Path, new PhysicalFileProvider(embedded.Path)));

		Assert.Contains("admin/index.html", ex.Message, StringComparison.Ordinal);
	}

	[Fact]
	public void Resolve_NestedHostPage_EmbeddedUnderTheSamePath_Resolves()
	{
		using var embedded = new TempContentRoot();
		embedded.WriteFile(Path.Combine("admin", "index.html"));

		var (_, hostPageFullPath) = HostPageLocator.Resolve(
			"admin/index.html", _root.Path, new PhysicalFileProvider(embedded.Path));

		Assert.EndsWith(Path.Combine("admin", "index.html"), hostPageFullPath, StringComparison.Ordinal);
	}

	[Theory]
	[InlineData("", "valid")]
	[InlineData("   ", "valid")]
	[InlineData("valid", "")]
	[InlineData("valid", "   ")]
	public void Resolve_BlankArguments_Throw(string hostPage, string appRootDir) =>
		Assert.Throws<ArgumentException>(() => HostPageLocator.Resolve(
			hostPage == "valid" ? _root.Path : hostPage,
			appRootDir == "valid" ? _root.Path : appRootDir));
}
