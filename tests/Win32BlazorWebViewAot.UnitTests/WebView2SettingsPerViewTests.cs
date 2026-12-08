using Win32BlazorWebViewAot;
using Xunit;

namespace Win32BlazorWebViewAot.UnitTests;

/// <summary>
/// D8: a view gets its OWN settings. Before this, one mutable instance was registered as a singleton and the manager wrote
/// developer tools into it (<c>AreDevToolsEnabled |= …</c>), so the first window that turned devtools on switched them on for every
/// later window in the process, and two windows could not differ at all. These tests pin the two halves of the fix: a copy carries
/// every value and shares nothing with its template, and turning developer tools on produces a new object instead of writing into the
/// one the application configured.
/// </summary>
public sealed class WebView2SettingsPerViewTests
{
    [Fact]
    public void WithDeveloperTools_LeavesTheConfiguredInstanceAlone()
    {
        var template = new WebView2Settings();

        var view = template.WithDeveloperTools(enabled: true);

        Assert.True(view.AreDevToolsEnabled);
        Assert.True(view.AreBrowserAcceleratorKeysEnabled);

        // The regression this exists for: the shared instance used to be written, so devtools stuck process-wide.
        Assert.False(template.AreDevToolsEnabled);
        Assert.False(template.AreBrowserAcceleratorKeysEnabled);
    }

    [Fact]
    public void WithDeveloperTools_Disabled_CopiesWithoutUnlockingAnything()
    {
        var template = new WebView2Settings
        {
            AreDefaultContextMenusEnabled = true,
            ZoomFactor = 1.25,
        };

        var view = template.WithDeveloperTools(enabled: false);

        Assert.NotSame(template, view);
        Assert.False(view.AreDevToolsEnabled);
        Assert.False(view.AreBrowserAcceleratorKeysEnabled);
        Assert.True(view.AreDefaultContextMenusEnabled);
        Assert.Equal(1.25, view.ZoomFactor);
    }

    [Fact]
    public void Defaults_CloseFramesPermissionsAndDownloads()
    {
        var settings = new WebView2Settings();

        // A desktop app has no browser chrome to show a frame's origin bar, a permission bubble or a download shelf, so all three
        // start closed and an application opens the ones its own content needs.
        Assert.Empty(settings.AllowedFrameOrigins);
        Assert.False(settings.AllowPermissions);
        Assert.False(settings.AllowDownloads);

        // Launching something outside the app is allowed but counted, so a page in a loop cannot fill the shell with handlers.
        Assert.Equal(10, settings.ExternalLaunchesPerMinute);
    }

    [Fact]
    public void Copy_CarriesEverySetting()
    {
        var template = new WebView2Settings
        {
            AreDevToolsEnabled = true,
            AreDefaultContextMenusEnabled = true,
            IsStatusBarEnabled = true,
            AreBrowserAcceleratorKeysEnabled = true,
            IsBuiltInErrorPageEnabled = false,
            ZoomFactor = 0.75,
            IsPasswordAutosaveEnabled = true,
            IsGeneralAutofillEnabled = true,
            IsSwipeNavigationEnabled = true,
            IsZoomControlEnabled = true,
            IsPinchZoomEnabled = true,
            AreDefaultScriptDialogsEnabled = false,
            AreHostObjectsAllowed = true,
            AllowPermissions = true,
            AllowDownloads = true,
            ExternalLaunchesPerMinute = 0,
        };
        template.AllowedFrameOrigins.Add("https://example.com");

        var copy = template.Copy();

        Assert.NotSame(template, copy);
        Assert.True(copy.AreDevToolsEnabled);
        Assert.True(copy.AreDefaultContextMenusEnabled);
        Assert.True(copy.IsStatusBarEnabled);
        Assert.True(copy.AreBrowserAcceleratorKeysEnabled);
        Assert.False(copy.IsBuiltInErrorPageEnabled);
        Assert.Equal(0.75, copy.ZoomFactor);
        Assert.True(copy.IsPasswordAutosaveEnabled);
        Assert.True(copy.IsGeneralAutofillEnabled);
        Assert.True(copy.IsSwipeNavigationEnabled);
        Assert.True(copy.IsZoomControlEnabled);
        Assert.True(copy.IsPinchZoomEnabled);
        Assert.False(copy.AreDefaultScriptDialogsEnabled);
        Assert.True(copy.AreHostObjectsAllowed);
        Assert.True(copy.AllowPermissions);
        Assert.True(copy.AllowDownloads);
        Assert.Equal(0, copy.ExternalLaunchesPerMinute);
        Assert.Equal(template.ExternalLaunchSchemes, copy.ExternalLaunchSchemes);
        Assert.Equal(new[] { "https://example.com" }, copy.AllowedFrameOrigins);
    }

    [Fact]
    public void Copy_SharesNoMutableState()
    {
        var template = new WebView2Settings();

        var copy = template.Copy();
        copy.IsStatusBarEnabled = true;
        copy.ExternalLaunchSchemes.Add("web+test");
        copy.AllowedFrameOrigins.Add("https://example.com");

        Assert.False(template.IsStatusBarEnabled);
        Assert.Equal(new[] { "http", "https", "mailto" }, template.ExternalLaunchSchemes);
        Assert.Empty(template.AllowedFrameOrigins);
    }
}
