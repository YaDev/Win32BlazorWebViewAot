using System;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WebView2.Utilities;
using Win32BlazorWebViewAot;

namespace Win32BlazorWebViewAot.Vue;

/// <summary>
/// The same borderless composition window as the HTML sample, but holding a Vue app: Vite builds WebApp/ into wwwroot/,
/// and this host serves that bundle with no server, no Razor and no components. This is the recipe for a front end that
/// already exists as a JavaScript build — see WebApp/src/TitleBar.vue for the page side of the protocol.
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

        // Borderless on purpose: this sample's page draws its own title bar (WebApp/src/TitleBar.vue), which only makes
        // sense when Windows is not drawing one. The default BlazorWebViewWindow has a native caption — see
        // samples/Win32BlazorWebViewAot.Html for that.
        using var window = new BorderlessBlazorWebViewWindow("Win32BlazorWebViewAot Vue Sample")
        {
            Services = provider,
            HostPage = "wwwroot/index.html",

            // The window appears before the page has drawn anything, and this is the color that fills it. Matching what the
            // style sheet will paint means startup never shows a color the app does not use; left unset it follows Windows'
            // light or dark app mode.
            BackgroundColor = new WebViewColor(13, 21, 36),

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

        // [JSInvokable] methods are static, so anything they need from the app is handed to them here. The logger category is
        // named by hand because a static class cannot be a generic type argument (CS0718).
        var bridgeLogger = provider
            .GetService<ILoggerFactory>()
            ?.CreateLogger(nameof(DotNetBridge));
        DotNetBridge.Log = bridgeLogger is null
            ? null
            : message => bridgeLogger.LogInformation("JS called .NET: {call}", message);
        DotNetBridge.Window = window;

        // The page's top bar is the title bar: mousedown asks for a native move loop, and the caption buttons ask
        // for minimize / maximize-toggle / close. Messages arrive as plain strings on chrome.webview.postMessage, the same
        // channel blazor.webview.js uses for its own IPC frames — so anything that is not one of these four strings falls
        // through untouched. Typed calls with return values go to DotNetBridge instead of here.
        window.BlazorWebViewInitialized += (_, e) =>
        {
            var events = new CoreWebView2Events(e.WebView);
            events.WebMessageReceived += (_, messageArgs) =>
            {
                switch (messageArgs.TryGetWebMessageAsString())
                {
                    case "win:drag":
                        // The move loop is modal, so running it here would hold this callback and the browser's message
                        // delivery inside a drag. Posting queues it on this thread after the callback has returned.
                        if (!window.TryPostBeginDrag())
                        {
                            window.BeginDrag();
                        }

                        break;

                    case "win:minimize":
                        window.Minimize();
                        break;

                    case "win:maximize":
                        // Read the state from Windows, never a cached flag: the caption's double-click toggles it inside
                        // BeginDrag and Win+Up toggles it outside us entirely, so anything cached here would drift.
                        if (window.IsMaximized)
                        {
                            window.Restore();
                        }
                        else
                        {
                            window.Maximize();
                        }

                        break;

                    case "win:close":
                        window.Close();
                        break;
                }
            };
        };

        // Run() starts the page, so there is no task to hold: a startup that fails is reported through this event.
        // Handled stays false on purpose — an app that cannot bring its page up should stop, with the reason printed first.
        window.UnhandledException += (_, eventArgs) =>
            Console.Error.WriteLine($"Startup or component failure: {eventArgs.Exception}");

        // Run() starts the page at its first pass through the message loop — every await in startup is delivered by that pump,
        // which is why starting it must never be awaited before the loop exists — then returns once this window is gone.
        return window.Run();
    }
}
