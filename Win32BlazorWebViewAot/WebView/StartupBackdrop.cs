// The color shown behind a page that has not painted yet, when the application did not name one.

using Microsoft.Win32;

namespace Win32BlazorWebViewAot;

/// <summary>
/// Picks the startup backdrop from the desktop's app-mode setting.
/// </summary>
/// <remarks>
/// A window appears before its page has drawn anything, and that gap needs a color. An application that names one gets
/// exactly it; an application that says nothing follows Windows' own light or dark app mode, so a dark-themed desktop does
/// not get a white flash and a light one does not get a black hole. The setting is read once per view rather than watched:
/// a theme change mid-session would leave a page already painted in the old colors behind anyway, and listening for
/// <c>WM_SETTINGCHANGE</c> to repaint a backdrop that is about to be covered is not worth the message traffic.
/// </remarks>
internal static class StartupBackdrop
{
    // The same key Settings writes when the app-mode toggle changes. Read from HKCU because it is a per-user choice.
    private const string PersonalizeKey =
        @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    /// <summary>
    /// Turns the value of <c>AppsUseLightTheme</c> into a color: <c>0</c> means dark app mode and gives RGB(32, 32, 32),
    /// anything else — including no value at all — is treated as light and gives white.
    /// </summary>
    /// <remarks>
    /// A missing key reads as light on purpose. That is what Windows itself does for a profile that never set the value,
    /// and it keeps an unreadable registry from turning every window dark.
    /// </remarks>
    internal static WebViewColor FromAppsUseLightTheme(int? appsUseLightTheme) =>
        appsUseLightTheme == 0 ? new WebViewColor(32, 32, 32) : WebViewColor.White;

    /// <summary>Reads this user's app mode once. Returns <see langword="null"/> when the value cannot be read.</summary>
    internal static int? ReadAppsUseLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);

            // The value is a DWORD, but a registry read hands back an object: anything unexpected is treated as unread rather than
            // thrown away on a cast, because the fallback color is a reasonable answer either way.
            return key?.GetValue("AppsUseLightTheme") is int value ? value : null;
        }
        catch (Exception exception)
            when (exception
                    is System.Security.SecurityException
                        or UnauthorizedAccessException
                        or IOException
            )
        {
            // A restricted profile can refuse the read. The default color is the answer, not a failure worth reporting.
            return null;
        }
    }

    /// <summary>The color to use when the application has not chosen one.</summary>
    internal static WebViewColor SystemDefault => FromAppsUseLightTheme(ReadAppsUseLightTheme());
}
