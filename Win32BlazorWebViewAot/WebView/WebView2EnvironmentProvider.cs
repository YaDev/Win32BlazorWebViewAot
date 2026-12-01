using DirectN.Extensions.Com;

namespace Win32BlazorWebViewAot
{
	/// <summary>
	/// Supplies a WebView2 environment shared by several views. Register through
	/// <see cref="IWin32BlazorWebViewAotBuilder.UseSharedCoreWebView2Environment(IComObject{ICoreWebView2Environment})"/>.
	/// </summary>
	public interface ICoreWebView2EnvironmentProvider
	{
		/// <summary>Returns the shared environment, creating it at most once.</summary>
		ValueTask<IComObject<ICoreWebView2Environment>> GetEnvironmentAsync(CancellationToken cancellationToken = default);
	}

	/// <summary>
	/// Memoizes either a ready environment or an async factory, so concurrent views initialize one browser.
	/// </summary>
	/// <remarks>
	/// Only a creation that worked is remembered. A task caches whatever it holds, failure included, so holding on to a failed one
	/// would hand the same error to every window for the rest of the application's life — after a WebView2 runtime that was not
	/// installed yet, or a user data folder briefly locked by another process, both of which usually clear up. A caller waiting on a
	/// failed attempt gets that failure (it is the attempt they took part in) and it is then forgotten, so the next view tries again.
	/// </remarks>
	internal sealed class DefaultCoreWebView2EnvironmentProvider : ICoreWebView2EnvironmentProvider
	{
		private readonly Func<IServiceProvider, CancellationToken, ValueTask<IComObject<ICoreWebView2Environment>>> _factory;
		private readonly object _gate = new();
		private readonly IServiceProvider _services;
		private Task<IComObject<ICoreWebView2Environment>>? _pending;

		public DefaultCoreWebView2EnvironmentProvider(IComObject<ICoreWebView2Environment> environment)
		{
			ArgumentNullException.ThrowIfNull(environment);

			_services = null!;
			_factory = (_, _) => ValueTask.FromResult(environment);
		}

		public DefaultCoreWebView2EnvironmentProvider(IServiceProvider services, Func<IServiceProvider, CancellationToken, ValueTask<IComObject<ICoreWebView2Environment>>> factory)
		{
			ArgumentNullException.ThrowIfNull(services);
			ArgumentNullException.ThrowIfNull(factory);

			_services = services;
			_factory = factory;
		}

		public ValueTask<IComObject<ICoreWebView2Environment>> GetEnvironmentAsync(CancellationToken cancellationToken = default) => new(CreateSharedAsync());

		private async Task<IComObject<ICoreWebView2Environment>> CreateSharedAsync()
		{
			// Taken under the lock so ten views starting at once still build one browser rather than ten. The caller's token is
			// deliberately not forwarded: one view cancelling would fail the attempt every other view is waiting on.
			Task<IComObject<ICoreWebView2Environment>> attempt;
			lock (_gate)
			{
				_pending ??= _factory(_services, CancellationToken.None).AsTask();
				attempt = _pending;
			}

			try
			{
				return await attempt.ConfigureAwait(false);
			}
			catch
			{
				// Drop it only if nothing has replaced it meanwhile, so a late failure from an old attempt cannot discard a newer one.
				lock (_gate)
				{
					if (ReferenceEquals(_pending, attempt))
					{
						_pending = null;
					}
				}

				throw;
			}
		}
	}
}
