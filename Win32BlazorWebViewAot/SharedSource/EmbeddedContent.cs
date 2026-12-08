using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.Extensions.FileProviders;

namespace Win32BlazorWebViewAot;

/// <summary>
/// Serves the site's static content out of resources compiled into an assembly, which is what lets a published
/// executable carry its own HTML instead of depending on a folder beside it.
/// </summary>
/// <remarks>
/// <para>
/// The build targets (<c>build/Win32BlazorWebViewAot.targets</c>) turn the application's static web assets into
/// <c>EmbeddedResource</c> items whose name IS the site path — <c>wwwroot/index.html</c>,
/// <c>wwwroot/_framework/blazor.webview.js</c> — and <see cref="EmbeddedResourceFileProvider"/> answers requests by that name.
/// </para>
/// <para>
/// An assembly with nothing under the base folder gets <see langword="null"/> rather than an empty provider: that is the normal
/// case for a library, and for an application that keeps its content in a folder beside the executable, and it lets callers skip
/// composing a source that could never answer. Nothing here throws — a window must not fail to open because of how somebody
/// else's resources were named.
/// </para>
/// <para>
/// Enumerating an assembly's resource names is not free and every view on an app asks the same question, so the answer is kept
/// per assembly and base folder.
/// </para>
/// </remarks>
internal static class EmbeddedContent
{
    /// <summary>The resource folder the build embeds content under, and the name callers use by default.</summary>
    public const string DefaultBaseFolder = "wwwroot";

    private static readonly ConcurrentDictionary<
        (Assembly Assembly, string BaseFolder),
        IFileProvider?
    > Cache = new();

    /// <summary>
    /// Returns a provider for <paramref name="assembly"/>'s embedded content, or <see langword="null"/> when the
    /// assembly carries none — which is the normal case for an app that keeps its content on disk.
    /// </summary>
    /// <param name="assembly">Assembly to read, or <see langword="null"/> to use the entry assembly.</param>
    /// <param name="baseFolder">Resource folder the content was embedded under, e.g. <c>wwwroot</c>.</param>
    public static IFileProvider? Create(Assembly? assembly, string baseFolder)
    {
        if (string.IsNullOrWhiteSpace(baseFolder))
        {
            return null;
        }

        var target = assembly ?? Assembly.GetEntryAssembly();
        if (target is null)
        {
            return null;
        }

        return Cache.GetOrAdd((target, baseFolder), static key =>
            CreateProvider(key.Assembly, key.BaseFolder)
        );
    }

    private static IFileProvider? CreateProvider(Assembly assembly, string baseFolder)
    {
        var provider = new EmbeddedResourceFileProvider(assembly, baseFolder);
        return provider.IsEmpty ? null : provider;
    }
}
