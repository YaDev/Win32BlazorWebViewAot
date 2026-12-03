using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Win32BlazorWebViewAot;

/// <summary>
/// Keeps the browser on the application's own origin and hands everything else to the OS.
/// </summary>
internal sealed class WebView2NavigationHandler(Uri appOrigin, ILogger logger, Action<UrlLoadingEventArgs>? urlLoading, IList<string> externalLaunchSchemes)
{
	private readonly Uri _appOrigin = appOrigin;
	private readonly ILogger _logger = logger;
	private readonly Action<UrlLoadingEventArgs>? _urlLoading = urlLoading;
	private readonly IList<string> _externalLaunchSchemes = externalLaunchSchemes;

	public void OnNavigationStarting(ICoreWebView2NavigationStartingEventArgs args)
	{
		if (!Uri.TryCreate(args.Uri, UriKind.RelativeOrAbsolute, out var uri))
		{
			return;
		}

		var args2 = UrlLoadingEventArgs.CreateWithDefaultLoadingStrategy(uri, _appOrigin);
		_urlLoading?.Invoke(args2);

		_logger.NavigationEvent(uri, args2.UrlLoadingStrategy);

		if (args2.UrlLoadingStrategy == UrlLoadingStrategy.OpenExternally)
		{
			TryLaunchExternalBrowser(uri);
		}

		args.Cancel = args2.UrlLoadingStrategy != UrlLoadingStrategy.OpenInWebView;
	}

	/// <summary>
	/// Handles target="_blank" and <c>window.open</c>. The request goes through the same <see cref="BlazorWebView.UrlLoading"/> decision
	/// as an ordinary navigation — defaulting to OpenExternally, because a second window is by definition outside this
	/// app — so the application can veto or reroute it. A second WebView is never created: OpenInWebView on such a
	/// request means "block". Launches are restricted to <see cref="WebView2Settings.ExternalLaunchSchemes"/>.
	/// </summary>
	public void OnNewWindowRequested(ICoreWebView2NewWindowRequestedEventArgs args)
	{
		if (!Uri.TryCreate(args.Uri, UriKind.RelativeOrAbsolute, out var uri))
		{
			return;
		}

		var args2 = new UrlLoadingEventArgs(uri) { UrlLoadingStrategy = UrlLoadingStrategy.OpenExternally };
		_urlLoading?.Invoke(args2);

		_logger.NavigationEvent(uri, args2.UrlLoadingStrategy);

		if (args2.UrlLoadingStrategy == UrlLoadingStrategy.OpenExternally)
		{
			TryLaunchExternalBrowser(uri);
		}

		// Handled either way: the popup WebView2 would otherwise create is never shown.
		args.Handled = true;
	}

	/// <summary>
	/// Shell-executes a navigation only when its scheme is on the allow-list. Everything else — <c>file:</c>,
	/// <c>search-ms:</c>, custom protocol handlers — blocked here rather than reaching the OS loader.
	/// </summary>
	private void TryLaunchExternalBrowser(Uri uri)
	{
		if (!TryGetExternalLaunchTarget(uri, _externalLaunchSchemes, out var target))
		{
			_logger.ExternalLaunchRefused(uri, string.Join(", ", _externalLaunchSchemes));
			return;
		}

		LaunchInExternalBrowser(uri, target);
	}

	/// <summary>
	/// The URL to hand the shell, or false when there is none. A relative URI has no scheme — reading one throws — and nothing to
	/// resolve against; <see cref="Uri.AbsoluteUri"/> rather than <see cref="object.ToString"/> because the shell parses the string a
	/// second time, and the display form has <c>%20</c> and <c>%25</c> already decoded, which names a different target.
	/// </summary>
	internal static bool TryGetExternalLaunchTarget(Uri uri, IList<string> externalLaunchSchemes, [NotNullWhen(true)] out string? target)
	{
		if (!uri.IsAbsoluteUri || !externalLaunchSchemes.Contains(uri.Scheme, StringComparer.OrdinalIgnoreCase))
		{
			target = null;
			return false;
		}

		target = uri.AbsoluteUri;
		return true;
	}

	private void LaunchInExternalBrowser(Uri uri, string target)
	{
		_logger.LaunchExternalBrowser(uri);

		try
		{
			using var process = new Process();
			process.StartInfo.UseShellExecute = true;
			process.StartInfo.FileName = target;
			process.Start();
		}
		catch (Exception exception)
		{
			// No handler for the scheme, or the shell refused. The navigation is already cancelled either way.
			_logger.ExternalLaunchFailed(exception, uri);
		}
	}
}
