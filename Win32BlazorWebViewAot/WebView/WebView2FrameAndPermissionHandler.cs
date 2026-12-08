using Microsoft.Extensions.Logging;

namespace Win32BlazorWebViewAot;

/// <summary>
/// Answers the three requests a page can make that a browser would answer with its own user
/// interface: load another site in a frame, hand over a device, save a file. An application window has
/// no address bar to show whose page a frame is, no bubble to ask about a camera and no shelf to say a
/// download arrived — so all three are refused unless the view's settings open them.
/// </summary>
/// <remarks>
/// One instance per view, holding that view's own settings copy: what one window allows must not decide what another
/// refuses.
/// </remarks>
internal sealed class WebView2FrameAndPermissionHandler(
    Uri appOrigin,
    WebView2Settings settings,
    ILogger logger
)
{
    private readonly Uri _appOrigin = appOrigin;
    private readonly WebView2Settings _settings = settings;
    private readonly ILogger _logger = logger;

    /// <summary>
    /// Refuses a frame whose origin this application did not open. The check is on the origin rather than the whole URL,
    /// because that is what decides which cookies and which local storage the document gets.
    /// </summary>
    /// <remarks>
    /// A frame naming no http(s) origin — <c>about:blank</c>, <c>data:</c>, a relative source — is left
    /// alone: it is created by this app's own script and reads nothing the allow-list protects. Refusing
    /// those would break content rather than defend it.
    /// </remarks>
    public void OnFrameNavigationStarting(ICoreWebView2NavigationStartingEventArgs args)
    {
        var uri = args.Uri;
        if (!TryGetOrigin(uri, out var origin))
        {
            return;
        }

        if (
            string.Equals(
                origin,
                _appOrigin.GetLeftPart(UriPartial.Authority),
                StringComparison.OrdinalIgnoreCase
            ) || _settings.AllowedFrameOrigins.Any(allowed => OriginsMatch(allowed, origin))
        )
        {
            return;
        }

        args.Cancel = true;
        _logger.FrameRefused(uri);
    }

    /// <summary>
    /// Denies a device request, or grants it as it arrives when the view was opened for permissions.
    /// WebView2's own prompt is not an option here: it belongs to browser chrome this window does not
    /// have, and leaving the request unanswered would hand the device to the page in silence — which is
    /// why granting has to be a decision made beforehand.
    /// </summary>
    public void OnPermissionRequested(ICoreWebView2PermissionRequestedEventArgs args)
    {
        var permission = args.PermissionKind.ToString();

        args.State = _settings.AllowPermissions
            ? COREWEBVIEW2_PERMISSION_STATE.COREWEBVIEW2_PERMISSION_STATE_ALLOW
            : COREWEBVIEW2_PERMISSION_STATE.COREWEBVIEW2_PERMISSION_STATE_DENY;

        if (_settings.AllowPermissions)
        {
            _logger.PermissionGranted(args.Uri, permission);
        }
        else
        {
            _logger.PermissionDenied(args.Uri, permission);
        }
    }

    /// <summary>
    /// Cancels a download the page started. With no shelf and no dialog an accepted file would land in a folder nobody chose.
    /// </summary>
    public void OnDownloadStarting(ICoreWebView2DownloadStartingEventArgs args)
    {
        if (_settings.AllowDownloads)
        {
            return;
        }

        args.Cancel = true;
        _logger.DownloadCancelled(args.DownloadOperation?.Uri);
    }

    /// <summary>
    /// The origin a frame URL would load under, or false when it names none — relative, <c>about:</c>, <c>data:</c>.
    /// </summary>
    private static bool TryGetOrigin(string? uri, out string origin)
    {
        origin = string.Empty;
        if (
            string.IsNullOrEmpty(uri)
            || !Uri.TryCreate(uri, UriKind.Absolute, out var parsed)
            || !(parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps)
        )
        {
            return false;
        }

        origin = parsed.GetLeftPart(UriPartial.Authority);
        return true;
    }

    /// <summary>
    /// Whether an allow-list entry names the same origin, with or without a trailing slash and in any letter case. An entry
    /// that is not an absolute http(s) URL matches nothing: it cannot name an origin.
    /// </summary>
    private static bool OriginsMatch(string allowed, string origin)
    {
        if (
            !Uri.TryCreate(allowed.Trim(), UriKind.Absolute, out var parsed)
            || !(parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps)
        )
        {
            return false;
        }

        return string.Equals(
            parsed.GetLeftPart(UriPartial.Authority),
            origin,
            StringComparison.OrdinalIgnoreCase
        );
    }
}
