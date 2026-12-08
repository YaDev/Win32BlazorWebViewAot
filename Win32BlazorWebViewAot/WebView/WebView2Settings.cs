using DirectN.Extensions.Com;
using Microsoft.Extensions.DependencyInjection;

namespace Win32BlazorWebViewAot;

/// <summary>
/// The browser chrome a desktop application usually wants off, applied to each view before its first navigation.
/// </summary>
/// <remarks>
/// The instance registered in dependency injection is the application-wide template: every view starts from it and applies a copy,
/// so nothing one window does reaches another. To change one window's values, edit
/// <see cref="BlazorWebViewInitializingEventArgs.Settings"/> from the
/// <see cref="BlazorWebView.BlazorWebViewInitializing"/> event — it already holds that view's own copy.
/// </remarks>
public sealed class WebView2Settings
{
    /// <summary>
    /// Whether the browser's developer tools are reachable (F12, context menu). Off unless something turns them on: nothing here
    /// consults the build configuration, so a Release build is not special — it is <see cref="BlazorWebViewServiceCollectionExtensions.AddBlazorWebViewDeveloperTools"/>
    /// that enables them, which the samples call under <c>#if DEBUG</c>.
    /// </summary>
    public bool AreDevToolsEnabled { get; set; }

    /// <summary>The browser's own right-click menu. Off: a desktop app draws its own.</summary>
    public bool AreDefaultContextMenusEnabled { get; set; }

    /// <summary>The URL preview in the status bar. Off.</summary>
    public bool IsStatusBarEnabled { get; set; }

    /// <summary>
    /// Whether browser accelerator keys work — Ctrl+R/F5 reload, Ctrl+F find, Ctrl+P print, and F12 itself.
    /// Off by default so an app owns its keyboard and never looks like a browser page; text-editing shortcuts
    /// (Ctrl+C/V/X/A/Z) are unaffected. A debug session unlocks them through
    /// <see cref="BlazorWebViewServiceCollectionExtensions.AddBlazorWebViewDeveloperTools"/>, because F12 is one of
    /// these keys and a developer cannot open the console without it.
    /// </summary>
    public bool AreBrowserAcceleratorKeysEnabled { get; set; }

    /// <summary>The browser's own error page for failed navigations.</summary>
    public bool IsBuiltInErrorPageEnabled { get; set; } = true;

    /// <summary>Zoom level, 1.0 being 100%.</summary>
    public double ZoomFactor { get; set; } = 1.0;

    /// <summary>
    /// Whether the browser may offer to save a password typed into the page. Off: a desktop application has no account
    /// landscape for it to be useful in, and a prompt asking to store credentials inside an app window is both confusing and a
    /// place where secrets end up in the browser profile rather than wherever the application keeps them.
    /// </summary>
    public bool IsPasswordAutosaveEnabled { get; set; }

    /// <summary>
    /// Whether form values may be autofilled from the browser profile. Off for the same reason as passwords, and because an
    /// application's own fields are not the addresses and phone numbers that profile was built to remember.
    /// </summary>
    public bool IsGeneralAutofillEnabled { get; set; }

    /// <summary>
    /// Whether swipe gestures navigate back and forward. Off: this is a single-page application, so a two-finger swipe has no
    /// history worth walking and the gesture belongs to the app's own content.
    /// </summary>
    public bool IsSwipeNavigationEnabled { get; set; }

    /// <summary>
    /// Whether keyboard zoom (Ctrl with <c>+</c>, <c>-</c> or <c>0</c>) works. Off, in line with owning the keyboard; user zoom is
    /// not affected by this and stays whatever <see cref="ZoomFactor"/> says.
    /// </summary>
    public bool IsZoomControlEnabled { get; set; }

    /// <summary>
    /// Whether a pinch gesture zooms the page. Off: pinching should scroll or manipulate content, not resize the whole UI behind
    /// the application's back — a layout that reflows under a stray pinch is unreadable and the application cannot prevent it.
    /// </summary>
    public bool IsPinchZoomEnabled { get; set; }

    /// <summary>
    /// Whether the page may raise the browser's own <c>alert</c>, <c>confirm</c> and <c>prompt</c>. On, unlike everything else here:
    /// these are how JavaScript reports a problem, and switching them off silently swallows whatever a library on the page wanted
    /// to say. An application that draws its own dialogs can turn this off.
    /// </summary>
    public bool AreDefaultScriptDialogsEnabled { get; set; } = true;

    /// <summary>
    /// URI schemes the host may hand to the operating system when a navigation or a new-window request leaves the app.
    /// Defaults to http, https and mailto. Everything else is refused with a warning and never reaches the shell:
    /// shell-executing an arbitrary page-supplied URI (<c>file:</c>, <c>search-ms:</c>, any registered custom protocol)
    /// is an attack surface, not a feature.
    /// </summary>
    public IList<string> ExternalLaunchSchemes { get; } = ["http", "https", "mailto"];

    /// <summary>
    /// Whether page script may reach objects the application registered as host objects. Off: such an object is a bridge from
    /// whatever the page loads straight into application code, so it is opened deliberately, per view, and never by default.
    /// </summary>
    public bool AreHostObjectsAllowed { get; set; }

    /// <summary>
    /// Origins an inline frame may load, written as scheme and host without a path (for example <c>https://example.com</c>).
    /// Empty by default, which lets this app's own frames through and refuses every other site: a frame
    /// inside an app window has no address bar, so nothing tells the user whose page they are looking at
    /// or letting them leave it.
    /// </summary>
    /// <remarks>
    /// Only frames that name an http or https origin are checked. An <c>about:blank</c> or <c>data:</c>
    /// frame is created by the application's own script and reaches nothing this list could protect, so
    /// refusing it would break content for nothing.
    /// </remarks>
    public IList<string> AllowedFrameOrigins { get; } = [];

    /// <summary>
    /// Whether a page may be given camera, microphone, location, clipboard and the like. Off: requests
    /// are denied without asking, because WebView2's own prompt is browser chrome that has no place in an
    /// application window — and an app that shows no prompt must not silently grant access either. On
    /// grants each request as it arrives, so this is the switch that hands a device to whatever page the
    /// view loads.
    /// </summary>
    public bool AllowPermissions { get; set; }

    /// <summary>
    /// Whether a page may start a download. Off: with no shelf an accepted file would arrive somewhere
    /// the user never chose and without any indication that it had, which is how a desktop app picks up
    /// someone else's executable.
    /// </summary>
    public bool AllowDownloads { get; set; }

    /// <summary>
    /// How many times a minute one view may hand a URI to the operating system, counted per scheme. Ten by default; zero means
    /// unlimited. A page that navigates in a loop can otherwise start an external handler as fast as it
    /// likes — each one a spawn outside anything this window controls.
    /// </summary>
    public int ExternalLaunchesPerMinute { get; set; } = 10;

    /// <summary>
    /// Returns a separate instance carrying the same values, including its own copies of <see cref="ExternalLaunchSchemes"/>
    /// and <see cref="AllowedFrameOrigins"/>.
    /// </summary>
    /// <remarks>
    /// A view applies settings through this rather than writing to the instance DI handed out: that instance is shared by every
    /// window in the process, so a per-window change used to leak into all of them — and one window could not differ from another
    /// at all. The registered instance stays what it is: the application's template.
    /// </remarks>
    internal WebView2Settings Copy()
    {
        var copy = new WebView2Settings
        {
            AreDevToolsEnabled = AreDevToolsEnabled,
            AreDefaultContextMenusEnabled = AreDefaultContextMenusEnabled,
            IsStatusBarEnabled = IsStatusBarEnabled,
            AreBrowserAcceleratorKeysEnabled = AreBrowserAcceleratorKeysEnabled,
            IsBuiltInErrorPageEnabled = IsBuiltInErrorPageEnabled,
            ZoomFactor = ZoomFactor,
            IsPasswordAutosaveEnabled = IsPasswordAutosaveEnabled,
            IsGeneralAutofillEnabled = IsGeneralAutofillEnabled,
            IsSwipeNavigationEnabled = IsSwipeNavigationEnabled,
            IsZoomControlEnabled = IsZoomControlEnabled,
            IsPinchZoomEnabled = IsPinchZoomEnabled,
            AreDefaultScriptDialogsEnabled = AreDefaultScriptDialogsEnabled,
            AreHostObjectsAllowed = AreHostObjectsAllowed,
            AllowPermissions = AllowPermissions,
            AllowDownloads = AllowDownloads,
            ExternalLaunchesPerMinute = ExternalLaunchesPerMinute,
        };

        // The two lists are the mutable members, so they are the ones that have to be rebuilt: a view adding an entry must not
        // edit what every other window will launch externally or let load in a frame.
        copy.ExternalLaunchSchemes.Clear();
        foreach (var scheme in ExternalLaunchSchemes)
        {
            copy.ExternalLaunchSchemes.Add(scheme);
        }

        copy.AllowedFrameOrigins.Clear();
        foreach (var origin in AllowedFrameOrigins)
        {
            copy.AllowedFrameOrigins.Add(origin);
        }

        return copy;
    }

    /// <summary>
    /// Returns the settings one view will apply: a copy of this template, with developer tools unlocked if asked.
    /// </summary>
    /// <remarks>
    /// Unlocking means two flags, not one — F12 is itself a browser accelerator key, so a console that can be opened but a page
    /// that cannot reload would be half a debug session. Both land on the copy: writing them into the shared instance is what made
    /// developer tools stick for the whole process once any view turned them on.
    /// </remarks>
    internal WebView2Settings WithDeveloperTools(bool enabled)
    {
        var view = Copy();

        if (enabled)
        {
            view.AreDevToolsEnabled = true;
            view.AreBrowserAcceleratorKeysEnabled = true;
        }

        return view;
    }

    /// <summary>
    /// The settings one view starts from: a copy of the registered template, unlocked for developer tools if asked, then
    /// shaped by every callback <c>ConfigureWebView2Settings</c> added.
    /// </summary>
    /// <remarks>
    /// Callbacks run on the copy rather than on the template, so they reach an instance the application registers after the
    /// call that added them — and still never write through the object every window shares. Last in the chain before the
    /// application's own <see cref="BlazorWebView.BlazorWebViewInitializing"/> handler, which has the final word.
    /// </remarks>
    internal static WebView2Settings ForView(IServiceProvider services, bool developerTools)
    {
        ArgumentNullException.ThrowIfNull(services);

        var view = services
            .GetRequiredService<WebView2Settings>()
            .WithDeveloperTools(developerTools);
        foreach (var callback in services.GetServices<WebView2SettingsCallback>())
        {
            callback.Configure(view);
        }

        return view;
    }

    internal void Apply(
        IComObject<ICoreWebView2Controller> controller,
        IComObject<ICoreWebView2> webView
    )
    {
        using var settings = webView.Settings
            ?? throw new InvalidOperationException("WebView2 returned no settings.");

        settings.AreDevToolsEnabled = AreDevToolsEnabled;
        settings.AreDefaultContextMenusEnabled = AreDefaultContextMenusEnabled;
        settings.IsStatusBarEnabled = IsStatusBarEnabled;
        settings.AreBrowserAcceleratorKeysEnabled = AreBrowserAcceleratorKeysEnabled;
        settings.IsBuiltInErrorPageEnabled = IsBuiltInErrorPageEnabled;
        settings.AreDefaultScriptDialogsEnabled = AreDefaultScriptDialogsEnabled;

        // Zoom is off in both shapes: keyboard zoom lives on the base settings, pinch zoom on a later interface. The wrappers
        // leave an older runtime alone rather than failing, so an app running against one simply keeps that runtime's behaviour.
        settings.IsZoomControlEnabled = IsZoomControlEnabled;
        settings.IsPinchZoomEnabled = IsPinchZoomEnabled;

        settings.IsPasswordAutosaveEnabled = IsPasswordAutosaveEnabled;
        settings.IsGeneralAutofillEnabled = IsGeneralAutofillEnabled;
        settings.IsSwipeNavigationEnabled = IsSwipeNavigationEnabled;

        // Host objects are a bridge into application code: they stay off unless an app opens one deliberately.
        // (ExternalLaunchSchemes is not a WebView2 setting; the navigation handler enforces it before any shell call.)
        settings.AreHostObjectsAllowed = AreHostObjectsAllowed;

        controller.ZoomFactor = ZoomFactor;
    }
}
