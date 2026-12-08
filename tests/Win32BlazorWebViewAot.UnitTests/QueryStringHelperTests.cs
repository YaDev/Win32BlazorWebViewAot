using Win32BlazorWebViewAot;
using Xunit;

namespace Win32BlazorWebViewAot.UnitTests;

/// <summary>
/// Tests the request-path cleanup in <see cref="QueryStringHelper"/>. Static assets are looked up by path, so a cache buster such
/// as <c>app.css?v=3</c> has to resolve to <c>app.css</c>, and so does the hash route a Blazor app puts on its own page —
/// <c>index.html#/counter</c> must still find <c>index.html</c> rather than be reported as a missing file.
/// </summary>
public sealed class QueryStringHelperTests
{
    [Theory]
    [InlineData("/css/app.css?v=3", "/css/app.css")]
    [InlineData("/index.html#/counter", "/index.html")] // a hash route must not become a missing file
    [InlineData("/app.js?x=1#frag", "/app.js")] // query wins over the later fragment
    [InlineData("/assets/logo.png", "/assets/logo.png")] // nothing to strip
    [InlineData("", "")]
    [InlineData(null, null)]
    public void RemovePossibleQueryString_StripsQueryAndFragment(string? url, string? expected) =>
        Assert.Equal(expected, QueryStringHelper.RemovePossibleQueryString(url));
}
