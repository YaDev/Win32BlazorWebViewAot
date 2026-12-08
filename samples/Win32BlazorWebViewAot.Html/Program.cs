using System;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Win32BlazorWebViewAot;

namespace Win32BlazorWebViewAot.Html;

/// <summary>
/// A normal Windows window: the default <see cref="BlazorWebViewWindow"/> carries a native title bar, so Windows draws
/// the caption and its min/max/close buttons, snap layouts and system menu — and the page below it has no drag region
/// and no caption buttons of its own. Plain HTML + JS, like the borderless HTML sample, to keep the two easy to compare.
/// </summary>
internal static class Program
{
    // The page calls DotNetBridge through [JSInvokable] methods, which Blazor finds by reflection. Nothing here references
    // those methods directly, so this attribute is what keeps them out of the trimmer — without it a Release or AOT build
    // compiles cleanly and every JavaScript call answers "not found".
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, typeof(DotNetBridge))]
    [STAThread]
    private static int Main()
    {
        var services = new ServiceCollection();
        services.AddWin32BlazorWebViewAot();
        services.AddLogging(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Information);
            builder.AddSimpleConsole(options => options.SingleLine = true);
        });

#if DEBUG
        // Debug only: F12 opens DevTools and F5/Ctrl+R reloads after a JS edit. Release builds skip this, so the
        // console is unreachable and the browser keys stay off — the app owns its keyboard.
        services.AddBlazorWebViewDeveloperTools();
#endif

        var provider = services.BuildServiceProvider();

        // [JSInvokable] methods are static, so they get the logger the only way a static can: handed to it at startup. The
        // category is named by hand because a static class cannot be a generic type argument (CS0718).
        var bridgeLogger = provider
            .GetService<ILoggerFactory>()
            ?.CreateLogger(nameof(DotNetBridge));
        DotNetBridge.Log = bridgeLogger is null
            ? null
            : message => bridgeLogger.LogInformation("JS called .NET: {call}", message);

        using var window = new BlazorWebViewWindow("Win32BlazorWebViewAot Title Bar Sample")
        {
            Services = provider,
            HostPage = "wwwroot/index.html",

            // The color the page's own style sheet paints (wwwroot/css/app.css: #0d1524). A window appears before that style
            // sheet has run, and this is what fills it, so startup opens in one color instead of flashing white first. Left
            // unset it would follow Windows' light or dark app mode.
            BackgroundColor = new WebViewColor(13, 21, 36),
            // Sizes are physical pixels — the unit of WindowRect. 1600 × 950 leaves desktop visible on all four sides of a
            // 1920 × 1080 display, and the minimum is where sizing at the border stops; a size set from code is not stopped.
            Width = 1600,
            Height = 950,
            MinWidth = 800,
            MinHeight = 520,

            // The one sample that keeps the start under its own control instead of letting Run() begin it. This is how you delay
            // a page behind a splash screen or a sign-in; every other sample leaves this at its default of true.
            AutoStartWebView = false,
        };
        // Centred before the window first appears, so placement is never a visible jump. At this size the position Windows
        // picks by default can reach past an edge on a smaller display.
        window.Center();
        // Starting it yourself is the only case where you hold a task — and it must not be awaited before Run(), because those
        // COM callbacks are delivered by this pump. Holding it is also how the failure below reaches the console.
        var startup = window.StartWebViewAsync();
        startup.ContinueWith(
            t => Console.Error.WriteLine($"Startup failed: {t.Exception?.GetBaseException()}"),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default
        );

        return window.Run();
    }
}
