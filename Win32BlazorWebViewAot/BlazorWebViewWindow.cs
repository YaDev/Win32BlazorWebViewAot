// A window that owns a BlazorWebView and drives it from its own messages. Close is deferred: the view is disposed on the
// message queue first, and the HWND is destroyed only afterwards.
// Why the deferral is required: "Lifetime" in docs/DESIGN.md.

namespace Win32BlazorWebViewAot
{
	/// <summary>
	/// A Win32 window with the normal Windows title bar, whose client area is a Blazor application.
	/// </summary>
	/// <remarks>
	/// <para>
	/// To give the page the whole window instead — no OS caption, so the HTML draws its own bar — use
	/// <see cref="BorderlessBlazorWebViewWindow"/>.
	/// </para>
	/// <example>
	/// <code>
	/// using var window = new BlazorWebViewWindow("My App")
	/// {
	///     Services = services,
	///     HostPage = "wwwroot/index.html",
	/// };
/// window.RootComponents.Add&lt;App&gt;("#app");
/// window.Show();
///
/// // Run() starts the page at its first pass through the message loop — every await in startup is delivered by that
/// // pump — and then returns once the last window on this thread is gone.
/// return window.Run();
	/// </code>
	/// </example>
	/// <para>
	/// <see cref="Win32Window.Close"/> and the close button both run that teardown. Dispose without a prior
	/// <see cref="BlazorWebView.DisposeAsync"/> is supported but skips component disposal.
	/// </para>
	/// </remarks>
	public class BlazorWebViewWindow : Win32Window
	{
		private Task? _closeTask;

		/// <summary>Creates a window and the view that fills it.</summary>
		/// <param name="title">Caption text (taskbar and Alt+Tab).</param>
		/// <param name="rect">Initial size in physical pixels, or <see langword="null"/> for the system default.</param>
		public BlazorWebViewWindow(string? title = null, RECT? rect = null)
			: this(title, WindowStyles.TitleBar, WindowStyles.Composition, rect)
		{
		}

		/// <summary>
		/// Creates a window with an explicit frame, for subclasses that sell a different chrome under their own name —
		/// see <see cref="BorderlessBlazorWebViewWindow"/>. Chrome cannot change after construction: styles are fixed at
		/// <c>CreateWindowExW</c> time.
		/// </summary>
		/// <param name="title">Caption text (taskbar and Alt+Tab).</param>
		/// <param name="style">Frame styles, e.g. <see cref="WindowStyles.TitleBar"/> or <see cref="WindowStyles.Borderless"/>.</param>
		/// <param name="extendedStyle">Extended styles; see <see cref="WindowStyles.Composition"/>.</param>
		/// <param name="rect">Initial size in physical pixels, or <see langword="null"/> for the system default.</param>
		protected BlazorWebViewWindow(string? title, WINDOW_STYLE style, WINDOW_EX_STYLE extendedStyle, RECT? rect)
			: base(title, style, extendedStyle, rect)
		{
			View = new BlazorWebView(this);
		}

		/// <summary>The view this window hosts.</summary>
		public BlazorWebView View { get; }

		/// <inheritdoc cref="BlazorWebView.Services"/>
		public IServiceProvider? Services
		{
			get => View.Services;
			set => View.Services = value;
		}

		/// <inheritdoc cref="BlazorWebView.HostPage"/>
		public string? HostPage
		{
			get => View.HostPage;
			set => View.HostPage = value;
		}

		/// <inheritdoc cref="BlazorWebView.StartPath"/>
		public string StartPath
		{
			get => View.StartPath;
			set => View.StartPath = value;
		}

		/// <summary>The components mounted in the host page.</summary>
		public RootComponentsCollection RootComponents => View.RootComponents;

		/// <summary>
		/// Whether external drags (from Explorer or another application) reach the page. On by default.
		/// </summary>
		public bool AllowDrop
		{
			get => View.AllowDrop;
			set => View.AllowDrop = value;
		}

		/// <inheritdoc cref="BlazorWebView.UnhandledException"/>
		public event EventHandler<BlazorWebViewUnhandledExceptionEventArgs>? UnhandledException
		{
			add => View.UnhandledException += value;
			remove => View.UnhandledException -= value;
		}

		/// <inheritdoc cref="BlazorWebView.BrowserProcessFailed"/>
		public event EventHandler<BrowserProcessFailedEventArgs>? BrowserProcessFailed
		{
			add => View.BrowserProcessFailed += value;
			remove => View.BrowserProcessFailed -= value;
		}

		/// <inheritdoc cref="BlazorWebView.UrlLoading"/>
		public event EventHandler<UrlLoadingEventArgs>? UrlLoading
		{
			add => View.UrlLoading += value;
			remove => View.UrlLoading -= value;
		}

		/// <inheritdoc cref="BlazorWebView.BlazorWebViewInitializing"/>
		public event EventHandler<BlazorWebViewInitializingEventArgs>? BlazorWebViewInitializing
		{
			add => View.BlazorWebViewInitializing += value;
			remove => View.BlazorWebViewInitializing -= value;
		}

		/// <inheritdoc cref="BlazorWebView.BlazorWebViewInitialized"/>
		public event EventHandler<BlazorWebViewInitializedEventArgs>? BlazorWebViewInitialized
		{
			add => View.BlazorWebViewInitialized += value;
			remove => View.BlazorWebViewInitialized -= value;
		}

		/// <summary>
		/// Whether this window starts its own page when the message loop first runs, so that showing the window and calling
		/// <see cref="Win32Window.Run"/> is all an application has to do. Default <see langword="true"/>. Set it to
		/// <see langword="false"/> to choose the moment yourself — after a splash screen closes, or after the user signs in — and call
		/// <see cref="StartWebViewAsync"/> then. Calling that method yourself always wins: an already running start is never restarted.
		/// </summary>
		public bool AutoStartWebView { get; set; } = true;

		/// <summary>Starts the web view in this window: creates the browser, mounts the root components, and issues the first
		/// navigation. See <see cref="BlazorWebView.StartWebViewAsync"/>.</summary>
		public Task StartWebViewAsync(CancellationToken cancellationToken = default) => View.StartWebViewAsync(cancellationToken);

		/// <inheritdoc />
		protected override void OnConstructed()
		{
			base.OnConstructed();

			// Runs on the first pump after construction, which is the earliest point where a start can make progress: its awaits come
			// back through this thread's queue. A window created while another one already pumps gets here too, so no window waits for
			// a loop that started before it existed.
			if (AutoStartWebView)
			{
				View.AutoStart();
			}
		}

		/// <inheritdoc />
		protected override void OnActivated(bool isActive)
		{
			if (isActive)
			{
				View.MoveFocus();
			}
		}

		/// <summary>
		/// Defers destruction until the view finished disposing asynchronously, which is what lets a component's
		/// asynchronous disposal logic run against a live browser.
		/// </summary>
		protected override bool OnCloseRequested()
		{
			_closeTask ??= CloseCoreAsync();
			return true;
		}

		private async Task CloseCoreAsync()
		{
			try
			{
				await View.DisposeAsync().ConfigureAwait(true);
			}
			catch (Exception exception)
			{
				// A window that fails to close cleanly still has to close — the caller is waiting on teardown, not on this
				// exception — but failing quietly is how a leaked browser becomes invisible. Reported, then swallowed.
				View.ReportTeardownFailure(exception);
			}
			finally
			{
				// Back on the UI thread through the queue's synchronization context. Destroying the HWND raises WM_DESTROY,
				// which posts WM_QUIT and ends Run().
				DestroyWindow();
			}
		}

		/// <inheritdoc />
		protected override void Dispose(bool disposing)
		{
			if (disposing)
			{
				// Disposal of the view is normally done by CloseCoreAsync. Reaching here without it means the owner threw
				// the window away synchronously: start releasing the browser, but neither await on a message loop that may be
				// gone nor drop what that release failed with. Base.Dispose also guarantees this runs on the window's own thread.
				View.DisposeUnawaited();
			}

			base.Dispose(disposing);
		}
	}
}
