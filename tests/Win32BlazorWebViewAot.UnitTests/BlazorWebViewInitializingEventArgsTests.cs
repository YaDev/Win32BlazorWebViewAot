using Win32BlazorWebViewAot;
using Xunit;

namespace Win32BlazorWebViewAot.UnitTests;

/// <summary>
/// Tests what an application can hand to the <c>BlazorWebViewInitializing</c> event. The settings this carries are applied
/// to the browser as they stand, so a null here used to surface much later as a <see cref="NullReferenceException"/> inside
/// startup — far from the assignment that caused it.
/// </summary>
public sealed class BlazorWebViewInitializingEventArgsTests
{
    [Fact]
    public void Ctor_CarriesItsOwnSettings()
    {
        var args = new BlazorWebViewInitializingEventArgs();

        Assert.NotNull(args.Settings);
    }

    [Fact]
    public void Settings_RejectsNull()
    {
        var args = new BlazorWebViewInitializingEventArgs();

        var thrown = Assert.Throws<ArgumentNullException>(() => args.Settings = null!);

        // A setter names its parameter, as the framework's own properties do.
        Assert.Equal("value", thrown.ParamName);
    }

    [Fact]
    public void Settings_KeepsAnInstanceAssigned()
    {
        var args = new BlazorWebViewInitializingEventArgs();
        var mine = new WebView2Settings { ZoomFactor = 2.0 };

        args.Settings = mine;

        Assert.Same(mine, args.Settings);
    }
}
