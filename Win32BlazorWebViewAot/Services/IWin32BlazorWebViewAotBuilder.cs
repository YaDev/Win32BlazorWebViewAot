using DirectN.Extensions.Com;
using Microsoft.Extensions.DependencyInjection;

namespace Win32BlazorWebViewAot;

/// <summary>
/// Configures Win32 Blazor WebViews. Returned by
/// <see cref="BlazorWebViewServiceCollectionExtensions.AddWin32BlazorWebViewAot(IServiceCollection)"/>.
/// </summary>
public interface IWin32BlazorWebViewAotBuilder
{
    /// <summary>The service collection being configured.</summary>
    IServiceCollection Services { get; }

    /// <summary>
    /// Shapes the settings every view starts from, on top of whatever <see cref="WebView2Settings"/> these services resolve.
    /// </summary>
    /// <remarks>
    /// <paramref name="configure"/> runs once per view, against that view's own copy, after developer tools have been
    /// settled and before the application's <see cref="BlazorWebView.BlazorWebViewInitializing"/> handler. It therefore cannot
    /// change what another window sees, and it applies whether the settings instance was registered before or after this call.
    /// </remarks>
    IWin32BlazorWebViewAotBuilder ConfigureWebView2Settings(Action<WebView2Settings> configure);

    /// <summary>
    /// Shares one WebView2 environment (and therefore one browser process) across every view resolved from these
    /// services, which removes most of the per-window startup cost.
    /// </summary>
    /// <remarks>
    /// The caller owns the environment: no view disposes it. WebView2 objects are thread-affine, so share only across
    /// windows that live on the same UI thread.
    /// </remarks>
    IWin32BlazorWebViewAotBuilder UseSharedCoreWebView2Environment(
        IComObject<ICoreWebView2Environment> environment
    );

    /// <summary>
    /// Shares one WebView2 environment across every view resolved from these services, created on demand by
    /// <paramref name="factory"/> instead of handed over ready.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Nothing enforces the thread rule, so it is worth stating where creation actually happens: the factory runs once, on whichever
    /// view asks first — not on a thread this package picks. That is why sharing belongs to windows on one UI thread, and why the token
    /// passed to <see cref="ICoreWebView2EnvironmentProvider.GetEnvironmentAsync"/> does not reach the factory: forwarding it would let one
    /// view's cancelled wait fail the creation every other view is waiting on. A creation that fails is retried by the next view rather
    /// than kept.
    /// </para>
    /// <para>
    /// Ownership matches the overload above: an environment this factory returns is not disposed by any view, so releasing it belongs to
    /// the application — alongside the service provider that holds the factory.
    /// </para>
    /// </remarks>
    IWin32BlazorWebViewAotBuilder UseSharedCoreWebView2Environment(
        Func<
            IServiceProvider,
            CancellationToken,
            ValueTask<IComObject<ICoreWebView2Environment>>
        > factory
    );
}
