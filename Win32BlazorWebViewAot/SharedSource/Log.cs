using Microsoft.Extensions.Logging;

namespace Win32BlazorWebViewAot;

/// <summary>
/// The structured log messages this host emits. Source-generated so it stays trim and AOT safe.
/// </summary>
internal static partial class Log
{
    [LoggerMessage(
        1,
        LogLevel.Debug,
        "Creating a file provider for content root '{contentRoot}' serving host page '{hostPage}'",
        EventName = nameof(CreatingFileProvider)
    )]
    public static partial void CreatingFileProvider(
        this ILogger logger,
        string contentRoot,
        string hostPage
    );

    [LoggerMessage(
        2,
        LogLevel.Debug,
        "Adding root component '{componentType}' at selector '{selector}' with {parameterCount} parameters",
        EventName = nameof(AddingRootComponent)
    )]
    public static partial void AddingRootComponent(
        this ILogger logger,
        string componentType,
        string selector,
        int parameterCount
    );

    [LoggerMessage(
        3,
        LogLevel.Debug,
        "Starting initial navigation to '{startPath}'",
        EventName = nameof(StartingInitialNavigation)
    )]
    public static partial void StartingInitialNavigation(this ILogger logger, string startPath);

    [LoggerMessage(
        4,
        LogLevel.Debug,
        "Navigating WebView to '{uri}'",
        EventName = nameof(NavigatingToUri)
    )]
    public static partial void NavigatingToUri(this ILogger logger, Uri uri);

    [LoggerMessage(
        5,
        LogLevel.Trace,
        "Handling web request for '{uri}'",
        EventName = nameof(HandlingWebRequest)
    )]
    public static partial void HandlingWebRequest(this ILogger logger, string? uri);

    [LoggerMessage(
        6,
        LogLevel.Trace,
        "Sending response content for '{uri}' with status {statusCode}",
        EventName = nameof(ResponseContentBeingSent)
    )]
    public static partial void ResponseContentBeingSent(
        this ILogger logger,
        string? uri,
        int statusCode
    );

    // Not a warning: inside the application's own origin the content provider always answers, with its own 404 page where there is
    // no file, so the only requests that get this far are ones for somebody else's origin. Those are the browser's business.
    [LoggerMessage(
        7,
        LogLevel.Debug,
        "Request for '{uri}' is outside the application origin; leaving it to the browser",
        EventName = nameof(RequestOutsideAppOrigin)
    )]
    public static partial void RequestOutsideAppOrigin(this ILogger logger, string? uri);

    [LoggerMessage(
        8,
        LogLevel.Debug,
        "Navigation to '{uri}' will {strategy}",
        EventName = nameof(NavigationEvent)
    )]
    public static partial void NavigationEvent(
        this ILogger logger,
        Uri uri,
        UrlLoadingStrategy strategy
    );

    [LoggerMessage(
        9,
        LogLevel.Information,
        "Launching '{uri}' in an external browser",
        EventName = nameof(LaunchExternalBrowser)
    )]
    public static partial void LaunchExternalBrowser(this ILogger logger, Uri uri);

    [LoggerMessage(10, LogLevel.Debug, "Starting WebView2", EventName = nameof(StartingWebView2))]
    public static partial void StartingWebView2(this ILogger logger);

    [LoggerMessage(11, LogLevel.Debug, "WebView2 started", EventName = nameof(StartedWebView2))]
    public static partial void StartedWebView2(this ILogger logger);

    [LoggerMessage(
        12,
        LogLevel.Error,
        "Failed to create the WebView2 environment. Is the WebView2 Runtime installed?",
        EventName = nameof(FailedToCreateWebView2Environment)
    )]
    public static partial void FailedToCreateWebView2Environment(this ILogger logger);

    [LoggerMessage(
        13,
        LogLevel.Debug,
        "Not reporting a {exceptionType} from work that raced shutdown: {reason}",
        EventName = nameof(IgnoringShutdownRace)
    )]
    public static partial void IgnoringShutdownRace(
        this ILogger logger,
        Exception exception,
        string exceptionType,
        string reason
    );

    // Teardown failures are the ones an application cannot see any other way: nobody awaits them, so without this entry a
    // view that never finished releasing its browser leaves nothing behind but a window that closed.
    [LoggerMessage(
        14,
        LogLevel.Error,
        "The view failed to tear down; the window closes anyway",
        EventName = nameof(ViewTeardownFailed)
    )]
    public static partial void ViewTeardownFailed(this ILogger logger, Exception exception);

    [LoggerMessage(
        15,
        LogLevel.Debug,
        "Dropped the disposal of a view whose thread's queue had already completed",
        EventName = nameof(ViewDisposalDropped)
    )]
    public static partial void ViewDisposalDropped(this ILogger logger);

    [LoggerMessage(
        16,
        LogLevel.Debug,
        "Failed to tear down the partial start.",
        EventName = nameof(PartialStartTeardownFailed)
    )]
    public static partial void PartialStartTeardownFailed(this ILogger logger, Exception exception);

    [LoggerMessage(
        17,
        LogLevel.Debug,
        "Failed to disconnect the WebView2 IPC bridge.",
        EventName = nameof(IpcBridgeDisconnectFailed)
    )]
    public static partial void IpcBridgeDisconnectFailed(this ILogger logger, Exception exception);

    [LoggerMessage(
        18,
        LogLevel.Debug,
        "Ignoring an exception from work dispatched after the view was disposed.",
        EventName = nameof(DispatchAfterDisposalIgnored)
    )]
    public static partial void DispatchAfterDisposalIgnored(
        this ILogger logger,
        Exception exception
    );

    // Two entries because the level depends on whether a handler set Handled; the choice is made after the invocation returns.
    [LoggerMessage(
        19,
        LogLevel.Error,
        "Unhandled exception in work dispatched by the view",
        EventName = nameof(UnhandledExceptionRaised)
    )]
    public static partial void UnhandledExceptionRaised(this ILogger logger, Exception exception);

    [LoggerMessage(
        20,
        LogLevel.Debug,
        "An exception from work dispatched by the view was marked handled",
        EventName = nameof(UnhandledExceptionMarkedHandled)
    )]
    public static partial void UnhandledExceptionMarkedHandled(
        this ILogger logger,
        Exception exception
    );

    [LoggerMessage(
        21,
        LogLevel.Error,
        "Failed to answer a request for '{uri}'.",
        EventName = nameof(WebRequestAnswerFailed)
    )]
    public static partial void WebRequestAnswerFailed(
        this ILogger logger,
        Exception exception,
        string? uri
    );

    [LoggerMessage(
        22,
        LogLevel.Debug,
        "Ignoring a browser message that is not a string.",
        EventName = nameof(NonStringBrowserMessageIgnored)
    )]
    public static partial void NonStringBrowserMessageIgnored(
        this ILogger logger,
        Exception exception
    );

    [LoggerMessage(
        23,
        LogLevel.Error,
        "The WebView2 {processKind} process exited with code {exitCode}.{terminal}",
        EventName = nameof(BrowserProcessExited)
    )]
    public static partial void BrowserProcessExited(
        this ILogger logger,
        string processKind,
        int exitCode,
        string terminal
    );

    [LoggerMessage(
        24,
        LogLevel.Warning,
        "Refused to launch '{uri}' externally: no allow-listed scheme ({schemes}).",
        EventName = nameof(ExternalLaunchRefused)
    )]
    public static partial void ExternalLaunchRefused(this ILogger logger, Uri uri, string schemes);

    [LoggerMessage(
        25,
        LogLevel.Warning,
        "Failed to launch '{uri}' externally.",
        EventName = nameof(ExternalLaunchFailed)
    )]
    public static partial void ExternalLaunchFailed(
        this ILogger logger,
        Exception exception,
        Uri uri
    );

    [LoggerMessage(
        26,
        LogLevel.Debug,
        "Could not defer a response for '{uri}'.",
        EventName = nameof(ResponseDeferralFailed)
    )]
    public static partial void ResponseDeferralFailed(
        this ILogger logger,
        Exception exception,
        string? uri
    );

    [LoggerMessage(
        27,
        LogLevel.Debug,
        "No deferral was handed for '{uri}', so the response was dropped.",
        EventName = nameof(ResponseDeferralMissing)
    )]
    public static partial void ResponseDeferralMissing(this ILogger logger, string? uri);

    [LoggerMessage(
        28,
        LogLevel.Warning,
        "Reading '{uri}' off the UI thread failed.",
        EventName = nameof(OffUiThreadReadFailed)
    )]
    public static partial void OffUiThreadReadFailed(
        this ILogger logger,
        Exception exception,
        string? uri
    );

    [LoggerMessage(
        29,
        LogLevel.Debug,
        "Could not answer the deferred request for '{uri}'.",
        EventName = nameof(DeferredRequestAnswerFailed)
    )]
    public static partial void DeferredRequestAnswerFailed(
        this ILogger logger,
        Exception exception,
        string? uri
    );

    [LoggerMessage(
        30,
        LogLevel.Debug,
        "The UI thread went away before '{uri}' was answered.",
        EventName = nameof(UiThreadGoneBeforeAnswer)
    )]
    public static partial void UiThreadGoneBeforeAnswer(
        this ILogger logger,
        Exception exception,
        string? uri
    );

    // Dropping drag & drop is the one capability a view can lose without the application seeing it: registration happens
    // in the host's constructor, where throwing would have refused the whole view. Reported once, at start.
    [LoggerMessage(
        31,
        LogLevel.Warning,
        "Drag & drop is unavailable on this window; the page still works.",
        EventName = nameof(DropRegistrationSkipped)
    )]
    public static partial void DropRegistrationSkipped(this ILogger logger, Exception exception);

    // The browser hardening refusals: each is a page asking for something an app window has no UI to show,
    // so the log line is the only trace of it. Warning level, in line with the other refusals.
    [LoggerMessage(
        32,
        LogLevel.Warning,
        "Refused to launch '{uri}' externally: {limit} per minute is used up.",
        EventName = nameof(ExternalLaunchThrottled)
    )]
    public static partial void ExternalLaunchThrottled(this ILogger logger, Uri uri, int limit);

    [LoggerMessage(
        33,
        LogLevel.Warning,
        "Refused to load the frame '{uri}': its origin is not allow-listed.",
        EventName = nameof(FrameRefused)
    )]
    public static partial void FrameRefused(this ILogger logger, string? uri);

    [LoggerMessage(
        34,
        LogLevel.Warning,
        "Denied the request from '{uri}' for {permission}.",
        EventName = nameof(PermissionDenied)
    )]
    public static partial void PermissionDenied(
        this ILogger logger,
        string? uri,
        string permission
    );

    [LoggerMessage(
        35,
        LogLevel.Information,
        "Granted the request from '{uri}' for {permission}, without asking.",
        EventName = nameof(PermissionGranted)
    )]
    public static partial void PermissionGranted(
        this ILogger logger,
        string? uri,
        string permission
    );

    [LoggerMessage(
        36,
        LogLevel.Warning,
        "Cancelled the download started by '{uri}'.",
        EventName = nameof(DownloadCancelled)
    )]
    public static partial void DownloadCancelled(this ILogger logger, string? uri);

    // One of the two shutdown races is recognised only by reading a sentence from ASP.NET Core, so the first failure excused
    // that way states that this build depends on that wording. Later suppressions stay at Debug: the dependence is one fact
    // per process.
    [LoggerMessage(
        37,
        LogLevel.Warning,
        "Excused a shutdown race by matching framework wording '{wording}'.",
        EventName = nameof(ShutdownRaceWordingDependence)
    )]
    public static partial void ShutdownRaceWordingDependence(
        this ILogger logger,
        Exception exception,
        string wording
    );
}
