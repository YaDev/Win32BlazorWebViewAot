using Win32BlazorWebViewAot;
using Xunit;

namespace Win32BlazorWebViewAot.UnitTests;

/// <summary>
/// Tests the out-of-the-box values of <see cref="WebView2Settings"/>. These defaults are a contract with whoever embeds the
/// library: an application that says nothing gets a browser with no password autosave, no autofill, no swipe navigation,
/// no user zoom and no route from page script into its own objects, but able to show script dialogs and the error page.
/// Changing one silently changes every app built on
/// this package, so each default is pinned here and the two directions are asserted separately — a flipped initializer must break
/// exactly the property it touched.
/// </summary>
public sealed class WebView2SettingsTests
{
    [Fact]
    public void Defaults_DisablePasswordAutosave() =>
        Assert.False(new WebView2Settings().IsPasswordAutosaveEnabled);

    [Fact]
    public void Defaults_DisableGeneralAutofill() =>
        Assert.False(new WebView2Settings().IsGeneralAutofillEnabled);

    [Fact]
    public void Defaults_DisableSwipeNavigation() =>
        Assert.False(new WebView2Settings().IsSwipeNavigationEnabled);

    [Fact]
    public void Defaults_DisableZoomControl() =>
        Assert.False(new WebView2Settings().IsZoomControlEnabled);

    [Fact]
    public void Defaults_DisablePinchZoom() =>
        Assert.False(new WebView2Settings().IsPinchZoomEnabled);

    [Fact]
    public void Defaults_KeepScriptDialogsEnabled() =>
        Assert.True(new WebView2Settings().AreDefaultScriptDialogsEnabled);

    [Fact]
    public void Defaults_KeepBuiltInErrorPageEnabled() =>
        Assert.True(new WebView2Settings().IsBuiltInErrorPageEnabled);

    [Fact]
    public void Defaults_ZoomFactorIsOne() => Assert.Equal(1.0, new WebView2Settings().ZoomFactor);

    [Fact]
    public void ExternalLaunchSchemes_DefaultToHttpHttpsMailto() =>
        // Order-sensitive on purpose: this is the list the documentation gives.
        Assert.Equal(
            new[] { "http", "https", "mailto" },
            new WebView2Settings().ExternalLaunchSchemes
        );

    [Fact]
    public void Defaults_DisallowHostObjects() =>
        // A host object is a bridge from page script into application code, so nothing opens one by accident.
        Assert.False(new WebView2Settings().AreHostObjectsAllowed);

    [Fact]
    public void Copy_PreservesAreHostObjectsAllowed()
    {
        var template = new WebView2Settings { AreHostObjectsAllowed = true };

        // A view that was given this bridge must keep it: the flag travels through the copy every view makes for itself.
        Assert.True(template.Copy().AreHostObjectsAllowed);
    }
}
