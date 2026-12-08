using System;
using System.Diagnostics.CodeAnalysis;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Win32BlazorWebViewAot;

namespace Win32BlazorWebViewAot.Blazor;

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

        // Native caption on purpose: this is the default BlazorWebViewWindow, so Windows draws the title bar with its
        // own min/max/close, snap layouts and system menu. The page therefore carries no chrome at all — for a window
        // whose HTML owns the whole surface and draws its own bar, see samples/Win32BlazorWebViewAot.BlazorBorderless.
        using var window = new BlazorWebViewWindow("Win32BlazorWebViewAot Sample")
        {
            Services = services,
            HostPage = "wwwroot/index.html",

            // The page's own background (wwwroot/css/app.css: --bg), so startup opens in it instead of flashing white before
            // the sheet runs.
            BackgroundColor = new WebViewColor(27, 29, 32),

            // Sizes are physical pixels — the unit of WindowRect. 1600 × 950 leaves desktop visible on all four sides of a
            // 1920 × 1080 display, and the minimum is where sizing at the border stops; a size set from code is not stopped.
            Width = 1600,
            Height = 950,
            MinWidth = 800,
            MinHeight = 520,
        };

        // Centred before the window first appears, so placement is never a visible jump. At this size the position Windows
        // picks by default can reach past an edge on a smaller display.
        window.Center();

        // The icon-toggle [JSInvokable] is static and needs the window, same as the logger above.
        DotNetBridge.Window = window;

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
