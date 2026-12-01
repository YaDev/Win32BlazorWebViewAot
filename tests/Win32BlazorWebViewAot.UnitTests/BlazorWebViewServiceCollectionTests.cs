using Microsoft.Extensions.DependencyInjection;
using Win32BlazorWebViewAot;
using Xunit;

namespace Win32BlazorWebViewAot.UnitTests;

/// <summary>
/// Tests what <see cref="BlazorWebViewServiceCollectionExtensions.AddWin32BlazorWebViewAot"/> registers for
/// <see cref="WebView2Settings"/>, because that is the object an application configures and every view now copies. Two properties
/// matter: the registered instance is a single app-wide <em>template</em> — views never see it, they see copies — and an instance the
/// application registers itself wins over the built-in one, which is what makes
/// <c>services.AddSingleton(new WebView2Settings { … })</c> before the call the documented recipe.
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
}
