using System;
using System.Diagnostics.CodeAnalysis;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Win32BlazorWebViewAot;

namespace Win32BlazorWebViewAot.BlazorSplash;

internal static class Program
{
    // The host page calls DotNetBridge through a [JSInvokable] method, which Blazor finds by reflection. Nothing here
    // references it directly, so this attribute is what keeps it out of the trimmer — without it a Release or AOT build
    // compiles cleanly and every JavaScript call answers "not found".
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, typeof(DotNetBridge))]
    [STAThread]
    private static int Main()
    {
        var services = CreateServices();

        // [JSInvokable] methods are static, so the logger is handed to them at startup. The category is named by hand because
        // a static class cannot be a generic type argument (CS0718). That log line is also how this interop path is verified.
        var bridgeLogger = services
            .GetService<ILoggerFactory>()
            ?.CreateLogger(nameof(DotNetBridge));
        DotNetBridge.Log = bridgeLogger is null
            ? null
            : message => bridgeLogger.LogInformation("JS called .NET: {call}", message);

        // The splash screen: a plain window with no web view, so its pixels come from GDI and exist as soon as Windows has
        // created the window — long before the browser process does. See SplashWindow.cs for what it draws.
        using var splash = new SplashWindow("Win32BlazorWebViewAot")
        {
            // Sized in device-independent pixels, so the splash is the same size on screen at every display scale —
            // 460 × 250 physical pixels was a small card on a display set to 175 %.
            SizeDip = (380, 210),

            // Closing the splash must not end the message loop. QuitOnDestroy only counts when this is the last live window of the
            // thread, and it is false here so the rule cannot be tripped by a close that lands early.
            QuitOnDestroy = false,
        };

        splash.Center();

        // Shown before anything else, because there is no loop yet to do it later: Run() is not entered until the setup below is
        // finished, and Show() paints the window once on the spot.
        splash.Show();

        // Borderless on purpose: this sample's Razor UI draws its own title bar (the AppWindow holder below exists to
        // drive it), which only makes sense when Windows is not drawing one. For the native caption see
        // samples/Win32BlazorWebViewAot.Html.
        using var window = new MainWindow("Win32BlazorWebViewAot Sample")
        {
            Services = services,
            HostPage = "wwwroot/index.html",

            // The page's own background (wwwroot/css/app.css: --bg), so startup opens in it instead of flashing white before
            // the sheet runs. The splash uses the same color, so the handoff between the two changes nothing but content.
            BackgroundColor = new WebViewColor(27, 29, 32),

            // Sizes are physical pixels — the unit of WindowRect. 1600 × 950 leaves desktop visible on all four sides of a
            // 1920 × 1080 display, and the minimum is where sizing at the border stops; a size set from code is not stopped.
            Width = 1600,
            Height = 950,
            MinWidth = 800,
            MinHeight = 520,

            // What this sample is about: Run() does not show this window. It comes on screen when the page reports its load
            // finished — or after ReadyTimeoutMs, 5 000 by default, which is the backstop for a page that never answers. The reveal
            // is an ordinary Show(), and MainWindow closes the splash inside it.
            HideUntilReady = true,

            Splash = splash,
        };

        // Centred before the window first appears, so placement is never a visible jump. At this size the position Windows
        // picks by default can reach past an edge on a smaller display.
        window.Center();

        // The title bar drives the window through this holder; components inject it.
        services.GetRequiredService<AppWindow>().Attach(window);

        window.RootComponents.Add<App>("#app");

        window.UnhandledException += (_, eventArgs) =>
        {
            // A page that Run() starts for you has no task to hold, so this is where a failed startup arrives as well.
            var logger = services.GetService<ILogger<BlazorWebView>>();
            logger?.LogCritical(eventArgs.Exception, "Unhandled exception in dispatched work.");

            // Keep the window alive so a component bug is readable instead of closing the app.
            eventArgs.Handled = true;
        };

        // Run() starts the page at its first pass through the message loop — every await in startup is delivered by that pump,
        // which is why starting it must never be awaited before the loop exists — then returns once this window is gone.
        return window.Run();
    }

    private static IServiceProvider CreateServices()
    {
        var services = new ServiceCollection();

        services.AddSingleton<AppWindow>();
        services.AddWin32BlazorWebViewAot();
        services.AddLogging(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Debug);
            builder.AddDebug();
            builder.AddSimpleConsole(options => options.SingleLine = true);
        });

#if DEBUG
        services.AddBlazorWebViewDeveloperTools();
#endif

        return services.BuildServiceProvider();
    }
}
