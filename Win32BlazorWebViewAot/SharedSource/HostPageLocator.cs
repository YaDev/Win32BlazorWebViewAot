using Microsoft.Extensions.FileProviders;

namespace Win32BlazorWebViewAot;

/// <summary>
/// Resolves the host page path against the application's content root.
/// </summary>
internal static class HostPageLocator
{
	/// <summary>
	/// Finds the host page and derives the application root from it.
	/// </summary>
	/// <param name="hostPage">An absolute path, or one relative to <paramref name="appRootDir"/>.</param>
	/// <param name="appRootDir">The directory content was published next to (<see cref="AppContext.BaseDirectory"/>).</param>
	/// <param name="embeddedContent">
	/// The provider for content compiled into the assembly, or <see langword="null"/>. A host page that exists only
	/// there still resolves: an executable is allowed to carry its own HTML, and then no file sits next to it.
	/// </param>
	/// <param name="embeddedBaseFolder">
	/// The resource folder <paramref name="embeddedContent"/> is rooted at, which sets how a page path maps into it.
	/// </param>
	/// <returns>The application root and the host page's full path — the latter virtual when only the provider has it.</returns>
	/// <exception cref="FileNotFoundException">Neither disk nor <paramref name="embeddedContent"/> has the host page.</exception>
	public static (string AppRootDir, string HostPageFullPath) Resolve(
		string hostPage,
		string appRootDir,
		IFileProvider? embeddedContent = null,
		string embeddedBaseFolder = EmbeddedContent.DefaultBaseFolder)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(hostPage);
		ArgumentException.ThrowIfNullOrWhiteSpace(appRootDir);

		var hostPageFullPath = Path.IsPathRooted(hostPage)
			? hostPage
			: Path.GetFullPath(Path.Combine(appRootDir, hostPage));

		if (File.Exists(hostPageFullPath) || HasEmbeddedHostPage(embeddedContent, hostPage, hostPageFullPath, appRootDir, embeddedBaseFolder))
		{
			return (appRootDir, hostPageFullPath);
		}

		throw new FileNotFoundException(
			$"The host page '{hostPage}' was not found. Looked for it at '{hostPageFullPath}' and under the embedded folder " +
			$"'{embeddedBaseFolder}', and the application assembly " +
			"carries no embedded copy of it. Either publish with the content folder beside the executable, or let the " +
			$"build embed it (Win32BlazorWebViewAotEmbedContent, on by default) so '{EmbeddedContent.DefaultBaseFolder}' is found inside the assembly.",
			hostPageFullPath);
	}

	/// <summary>
	/// Looks for the host page in embedded content. The provider is rooted at <paramref name="embeddedBaseFolder"/>, so a page at
	/// <c>wwwroot/index.html</c> on disk is <c>index.html</c> inside it. Candidates run from the most specific path to that mapped
	/// one, so a page named under a folder is not matched by a same-named file at the provider's root — a match there would set the
	/// view's content root to a directory no publish step ever wrote.
	/// </summary>
	private static bool HasEmbeddedHostPage(
		IFileProvider? embeddedContent,
		string hostPage,
		string hostPageFullPath,
		string appRootDir,
		string embeddedBaseFolder)
	{
		if (embeddedContent is null)
		{
			return false;
		}

		var given = hostPage.Replace('\\', '/').TrimStart('/');
		var relativeToAppRoot = Path.GetRelativePath(appRootDir, hostPageFullPath).Replace(Path.DirectorySeparatorChar, '/');

		// Below the base folder: "wwwroot/admin/index.html" is "admin/index.html" in a provider rooted at "wwwroot".
		var belowBaseFolder = given.StartsWith(embeddedBaseFolder + "/", StringComparison.OrdinalIgnoreCase)
			? given[(embeddedBaseFolder.Length + 1)..]
			: null;

		foreach (var candidate in new[] { relativeToAppRoot, given, belowBaseFolder })
		{
			if (candidate is { Length: > 0 } && !candidate.StartsWith("../", StringComparison.Ordinal)
				&& embeddedContent.GetFileInfo(candidate).Exists)
			{
				return true;
			}
		}

		return false;
	}
}
