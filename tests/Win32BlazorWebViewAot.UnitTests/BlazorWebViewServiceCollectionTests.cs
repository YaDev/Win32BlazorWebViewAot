using Microsoft.Extensions.DependencyInjection;
using Win32BlazorWebViewAot;
using Xunit;

namespace Win32BlazorWebViewAot.UnitTests;

/// <summary>
/// Tests how <see cref="WebView2Settings"/> reaches a view through
/// <see cref="BlazorWebViewServiceCollectionExtensions.AddWin32BlazorWebViewAot"/>. Three properties matter: the registered
/// instance is a single app-wide <em>template</em> that views never see; an instance the application registers wins
/// over the built-in one; and a configure callback lands on each view's copy, whenever it was added.
/// </summary>
public sealed class BlazorWebViewServiceCollectionTests
{
    [Fact]
    public void AddWin32BlazorWebViewAot_RegistersOneTemplateInstance()
    {
        var services = new ServiceCollection();
        services.AddWin32BlazorWebViewAot();
        var provider = services.BuildServiceProvider();

        var first = provider.GetRequiredService<WebView2Settings>();
        var second = provider.GetRequiredService<WebView2Settings>();

        // One instance is fine now that it is only ever read: a view copies it (WebView2Settings.Copy) before touching it.
        Assert.True(ReferenceEquals(first, second));
    }

    [Fact]
    public void AnInstanceTheAppRegisters_WinsOverTheBuiltInOne()
    {
        var mine = new WebView2Settings { ZoomFactor = 1.5 };

        var services = new ServiceCollection();
        services.AddSingleton(mine);
        services.AddWin32BlazorWebViewAot();

        Assert.Same(mine, services.BuildServiceProvider().GetRequiredService<WebView2Settings>());
    }

    [Fact]
    public void ConfigureCallback_AppliesOnTopOfAnInstanceRegisteredLater()
    {
        var services = new ServiceCollection();
        services.AddWin32BlazorWebViewAot(s => s.IsStatusBarEnabled = true);

        // Registered after the call, so this is still the template a view starts from — the callback has to land on top of it
        // rather than on whatever happened to be registered when the callback was written.
        services.AddSingleton(new WebView2Settings { ZoomFactor = 1.5 });

        var view = WebView2Settings.ForView(services.BuildServiceProvider(), developerTools: false);

        Assert.Equal(1.5, view.ZoomFactor);
        Assert.True(view.IsStatusBarEnabled);
    }

    [Fact]
    public void ConfigureCallback_LeavesTheTemplateAlone()
    {
        var services = new ServiceCollection();
        services.AddWin32BlazorWebViewAot(s => s.IsStatusBarEnabled = true);
        var provider = services.BuildServiceProvider();

        _ = WebView2Settings.ForView(provider, developerTools: false);

        // A callback shapes each view's own copy. Writing through the shared instance is how one window used to change
        // every later window in the process.
        Assert.False(provider.GetRequiredService<WebView2Settings>().IsStatusBarEnabled);
    }

    [Fact]
    public void BuilderConfigureCallback_AppliesLikeTheOverload()
    {
        var services = new ServiceCollection();
        services
            .AddWin32BlazorWebViewAot()
            .ConfigureWebView2Settings(s => s.AreDevToolsEnabled = true);

        Assert.True(
            WebView2Settings
                .ForView(services.BuildServiceProvider(), developerTools: false)
                .AreDevToolsEnabled
        );
    }

    [Fact]
    public void ForView_UnlocksDeveloperToolsOnTheCopyOnly()
    {
        var services = new ServiceCollection();
        services.AddWin32BlazorWebViewAot();
        var provider = services.BuildServiceProvider();

        // F12 is a browser accelerator key, so unlocking the console means both flags or the console stays shut.
        var view = WebView2Settings.ForView(provider, developerTools: true);
        Assert.True(view.AreDevToolsEnabled);
        Assert.True(view.AreBrowserAcceleratorKeysEnabled);

        Assert.False(provider.GetRequiredService<WebView2Settings>().AreDevToolsEnabled);
    }
}
