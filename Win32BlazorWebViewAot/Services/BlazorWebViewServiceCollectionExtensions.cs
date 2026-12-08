using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Win32BlazorWebViewAot;

/// <summary>
/// Registers the services a Win32 Blazor Hybrid application needs.
/// </summary>
public static class BlazorWebViewServiceCollectionExtensions
{
    /// <summary>
    /// Adds Microsoft's Blazor Hybrid infrastructure plus this host's WebView2 support.
    /// </summary>
    /// <example>
    /// <code>
    /// var services = new ServiceCollection();
    /// services.AddSingleton(new WebView2Settings { AreDefaultScriptDialogsEnabled = false });   // optional
    /// services.AddWin32BlazorWebViewAot(settings => settings.IsStatusBarEnabled = true);
    /// #if DEBUG
    /// services.AddBlazorWebViewDeveloperTools();
    /// #endif
    /// </code>
    /// </example>
    /// <remarks>
    /// Every registration here uses <c>TryAdd</c>, so anything you register yourself wins — that is how you replace
    /// <see cref="WebView2Settings"/> wholesale. To change a value without building an instance, use the overload that takes
    /// a callback. The returned builder adds two more options: configuring those settings and sharing one WebView2
    /// environment across windows.
    /// </remarks>
    public static IWin32BlazorWebViewAotBuilder AddWin32BlazorWebViewAot(
        this IServiceCollection services
    )
    {
        ArgumentNullException.ThrowIfNull(services);

        // Microsoft's registration owns the renderer, IPC and JS component services. Duplicating them here would
        // create two sources of truth that drift apart.
        services.AddBlazorWebView();

        services.TryAddSingleton<Win32BlazorWebViewAotMarkerService>();
        services.TryAddSingleton(new BlazorWebViewDeveloperTools { Enabled = false });
        services.TryAddSingleton<WebView2Settings>();

        // Share one browser across windows with: .UseSharedCoreWebView2Environment(environment)
        return new Win32BlazorWebViewAotBuilder(services);
    }

    /// <summary>
    /// Adds the services a Win32 Blazor Hybrid application needs and shapes their browser settings in the same call.
    /// </summary>
    /// <param name="services">The collection to register into.</param>
    /// <param name="configure">Applied to every view's own copy of the settings; see
    /// <see cref="IWin32BlazorWebViewAotBuilder.ConfigureWebView2Settings"/>.</param>
    /// <remarks>
    /// The callback lands on top of whichever <see cref="WebView2Settings"/> these services resolve, so it does not matter
    /// whether the application registered one before this call or afterwards.
    /// </remarks>
    public static IWin32BlazorWebViewAotBuilder AddWin32BlazorWebViewAot(
        this IServiceCollection services,
        Action<WebView2Settings> configure
    )
    {
        ArgumentNullException.ThrowIfNull(configure);

        return AddWin32BlazorWebViewAot(services).ConfigureWebView2Settings(configure);
    }

    /// <summary>
    /// Enables browser developer tools: the console (F12) plus the browser accelerator keys, which include F12 and
    /// F5/Ctrl+R reload — a debugging session needs both to open DevTools and to refresh after a JS edit. Call it
    /// from a <c>#if DEBUG</c> block so release builds stay closed: without this call the console is unreachable and
    /// the browser keys (reload, find, print, zoom) are off, leaving text-editing shortcuts like Ctrl+C/V untouched.
    /// </summary>
    public static IServiceCollection AddBlazorWebViewDeveloperTools(
        this IServiceCollection services
    )
    {
        ArgumentNullException.ThrowIfNull(services);

        services.Replace(
            ServiceDescriptor.Singleton(new BlazorWebViewDeveloperTools { Enabled = true })
        );
        return services;
    }
}
