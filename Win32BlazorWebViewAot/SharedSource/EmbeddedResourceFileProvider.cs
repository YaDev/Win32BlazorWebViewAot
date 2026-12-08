using System.Reflection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;

namespace Win32BlazorWebViewAot;

/// <summary>
/// Serves the resources compiled into an assembly as a file tree, addressed by the path each one was embedded under —
/// <c>wwwroot/css/app.css</c>, <c>wwwroot/_framework/blazor.webview.js</c>.
/// </summary>
/// <remarks>
/// <para>
/// The names come from the build targets (<c>build/Win32BlazorWebViewAot.targets</c>), which embed an application's static web
/// assets with their site path as the resource name. That is all the information a provider needs: the request
/// <c>css/app.css</c> under base folder <c>wwwroot</c> is the resource <c>wwwroot/css/app.css</c>, so answering it is one lookup.
/// </para>
/// <para>
/// The framework's <c>ManifestEmbeddedFileProvider</c> does the same thing
/// through an XML manifest compiled into the assembly, and this library used to use it. It costs about 4 MB of every Native AOT
/// executable: reading that manifest pulls <c>System.Private.Xml</c> in, and trimming cannot give back what a reachable parser
/// might touch — a cost invisible in a JIT build, which is how it went unnoticed until the published samples were measured. The
/// resources are already named by path; nothing needs a second copy of that fact in XML.
/// </para>
/// <para>
/// One deliberate difference from the framework provider: listing works. Its scoped <c>GetDirectoryContents("")</c> returns
/// nothing, which is harmless until something asks — here the name set is built once and every directory answers from it.
/// </para>
/// </remarks>
internal sealed class EmbeddedResourceFileProvider : IFileProvider
{
    private readonly Assembly _assembly;

    // The folder the site was embedded under, written with '/': every resource name this provider serves starts with it.
    private readonly string _prefix;

    // Resource names under that prefix, canonical-cased, looked up ignoring case because a URL's spelling is not ours to dictate.
    private readonly Lazy<Dictionary<string, string>> _names;

    // Every file carries this one timestamp: an embedded resource keeps no date of its own, and the assembly's own write time is
    // unavailable in a single-file publish, where there is no file to have been written.
    private readonly DateTimeOffset _lastModified = ResolveLastModified();

    public EmbeddedResourceFileProvider(Assembly assembly, string baseFolder)
    {
        _assembly = assembly ?? throw new ArgumentNullException(nameof(assembly));
        _prefix = Normalize(baseFolder).TrimEnd('/') + "/";
        _names = new Lazy<Dictionary<string, string>>(BuildNameIndex, isThreadSafe: true);
    }

    /// <summary>
    /// Whether the assembly carries nothing under this provider's folder — an application whose content stayed on disk, or a
    /// library that was never meant to carry a site.
    /// </summary>
    public bool IsEmpty => _names.Value.Count == 0;

    /// <inheritdoc />
    public IFileInfo GetFileInfo(string subpath)
    {
        var path = Combine(subpath);
        if (path is null)
        {
            return new NotFoundFileInfo(subpath);
        }

        if (!_names.Value.TryGetValue(path, out var resourceName))
        {
            return new NotFoundFileInfo(subpath);
        }

        return new EmbeddedFileInfo(resourceName, _assembly, _lastModified);
    }

    /// <inheritdoc />
    public IDirectoryContents GetDirectoryContents(string subpath)
    {
        var directory = Combine(subpath);
        if (directory is null)
        {
            return NotFoundDirectoryContents.Singleton;
        }

        // The root has no name of its own; every other directory's ends with one separator, so a child's remainder after it is
        // exactly one segment long for files and longer for things nested below. Both this scope and the index keys are site paths,
        // relative to the base folder — prefixing either one here would match nothing and list an empty site.
        var scope = directory.Length == 0 ? string.Empty : directory + "/";
        if (
            scope.Length > 0
            && !_names.Value.Keys.Any(n => n.StartsWith(scope, StringComparison.Ordinal))
        )
        {
            return NotFoundDirectoryContents.Singleton;
        }

        var children = new Dictionary<string, IFileInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in _names.Value.Keys)
        {
            if (!name.StartsWith(scope, StringComparison.Ordinal))
            {
                continue;
            }

            var remainder = name.Substring(scope.Length);
            if (remainder.Length == 0)
            {
                continue;
            }

            var separator = remainder.IndexOf('/');
            if (separator < 0)
            {
                // The index's value is the resource name; `name` is only where it sits in the site. Handing out the latter would
                // list a file that reads as missing.
                children[remainder] = new EmbeddedFileInfo(
                    _names.Value[name],
                    _assembly,
                    _lastModified
                );
            }
            else if (!children.ContainsKey(remainder.Substring(0, separator)))
            {
                children[remainder.Substring(0, separator)] = new DirectoryInformation(
                    remainder.Substring(0, separator)
                );
            }
        }

        return new DirectoryContents(
            children
                .Values.OrderBy(f => f.IsDirectory ? 0 : 1)
                .ThenBy(f => f.Name, StringComparer.Ordinal)
        );
    }

    /// <inheritdoc />
    /// <remarks>Content inside an assembly cannot change while the process runs, so there is nothing to be told about.</remarks>
    public IChangeToken Watch(string filter) => NullChangeToken.Singleton;

    /// <summary>The site path of a resource name this provider serves, or <see langword="null"/> if it carries no prefix.</summary>
    private string? ToSitePath(string resourceName) =>
        resourceName.StartsWith(_prefix, StringComparison.OrdinalIgnoreCase)
            ? resourceName.Substring(_prefix.Length)
            : null;

    private Dictionary<string, string> BuildNameIndex()
    {
        var index = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in _assembly.GetManifestResourceNames())
        {
            var path = ToSitePath(name);
            if (path is not null && path.Length > 0)
            {
                index[path] = name;
            }
        }

        return index;
    }

    /// <summary>
    /// Turns whatever a caller wrote into the path this provider keys on, or <see langword="null"/> when it does not describe a
    /// location inside the site.
    /// </summary>
    /// <remarks>
    /// A request arrives as <c>/index.html</c>, as <c>./index.html</c> from a page resolving a relative URL, or as a host page
    /// candidate assembled with backslashes, and all three mean the same file, so those spellings are normalised away.
    /// <c>..</c> is refused rather than collapsed: content that was not embedded under this folder is not this provider's to serve,
    /// whatever spelling reaches it — and a name that walked out and back in would be served under a path that does not describe it.
    /// </remarks>
    private static string? Combine(string subpath)
    {
        var segments = Normalize(subpath).Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return string.Empty;
        }

        foreach (var segment in segments)
        {
            if (segment == "..")
            {
                return null;
            }
        }

        // Rebuilt rather than returned as given, so "/css//app.css" and "css/.\app.css" land on the same index entry.
        return string.Join('/', segments.Where(s => s != "."));
    }

    private static string Normalize(string path) => path.Replace('\\', '/');

    /// <remarks>
    /// An embedded resource has no date of its own, so the closest honest answer is when the thing carrying it was written: the
    /// assembly beside the executable where one sits, otherwise the running file — which in a single-file publish is the exe this
    /// content was packed into, so its write time is the build's. <see cref="Assembly.Location"/> is deliberately not used: it is
    /// empty exactly when the answer matters most.
    /// </remarks>
    private static DateTimeOffset ResolveLastModified()
    {
        foreach (var candidate in CandidateTimestamps())
        {
            try
            {
                if (!string.IsNullOrEmpty(candidate) && File.Exists(candidate))
                {
                    return new DateTimeOffset(File.GetLastWriteTimeUtc(candidate), TimeSpan.Zero);
                }
            }
            catch (Exception exception)
                when (exception is ArgumentException or NotSupportedException or IOException)
            {
                // A timestamp nobody can read is worth less than a page that fails to load.
            }
        }

        return DateTimeOffset.UtcNow;
    }

    private static IEnumerable<string?> CandidateTimestamps()
    {
        var directory = AppContext.BaseDirectory;
        if (!string.IsNullOrEmpty(directory))
        {
            yield return Path.Combine(
                directory,
                typeof(EmbeddedResourceFileProvider).Assembly.GetName().Name + ".dll"
            );
        }

        yield return Environment.ProcessPath;
    }

    /// <summary>A listing of one directory in the site, materialised once so it can be enumerated more than once.</summary>
    private sealed class DirectoryContents : IDirectoryContents
    {
        private readonly IReadOnlyList<IFileInfo> _entries;

        public DirectoryContents(IEnumerable<IFileInfo> entries) => _entries = entries.ToList();

        public bool Exists => true;

        public IEnumerator<IFileInfo> GetEnumerator() => _entries.GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() =>
            GetEnumerator();
    }

    private sealed class EmbeddedFileInfo : IFileInfo
    {
        private readonly Assembly _assembly;
        private readonly string _resourceName;

        public EmbeddedFileInfo(string resourceName, Assembly assembly, DateTimeOffset lastModified)
        {
            _resourceName = resourceName;
            _assembly = assembly;
            LastModified = lastModified;
        }

        public string Name => System.IO.Path.GetFileName(_resourceName.Replace('/', '\\'));

        public string? PhysicalPath => null;

        public bool Exists => true;

        public bool IsDirectory => false;

        public DateTimeOffset LastModified { get; }

        public long Length
        {
            get
            {
                using var stream = Open();
                return stream.Length;
            }
        }

        public Stream CreateReadStream() => Open();

        private Stream Open() =>
            _assembly.GetManifestResourceStream(_resourceName)
            ?? throw new FileNotFoundException(
                $"The resource '{_resourceName}' is no longer readable from '{_assembly.GetName().Name}'."
            );
    }

    private sealed class DirectoryInformation : IFileInfo
    {
        public DirectoryInformation(string name) => Name = name;

        public string Name { get; }

        public string? PhysicalPath => null;

        public bool Exists => true;

        public bool IsDirectory => true;

        public DateTimeOffset LastModified => DateTimeOffset.UtcNow;

        public long Length => -1L;

        public Stream CreateReadStream() =>
            throw new InvalidOperationException("A directory has no content to read.");
    }
}
