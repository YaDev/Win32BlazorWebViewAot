using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Win32BlazorWebViewAot;
using WebView2.Utilities;
using HWND = DirectN.HWND;
using SET_WINDOW_POS_FLAGS = DirectN.SET_WINDOW_POS_FLAGS;

namespace Win32BlazorWebViewAot.LifetimeTests;

/// <summary>
/// Content serving and browser visibility: the handle a served asset holds, and who decides whether the browser renders.
/// </summary>
internal static partial class Program
{
	/// <summary>
	/// A response stream must hand its source back as soon as the answer is prepared, whatever kind of stream the source
	/// was. The wrapper that used to promise this closed only sources that could not seek — and every non-seekable source was
	/// already buffered before reaching it, so the close never fired and a file handle stayed open until the browser chose
	/// to release its IStream. A locked file is the observable: on Windows a file cannot be deleted while a handle is open.
	/// </summary>
	private static void ServedContentReleasesItsSource(IServiceProvider services, int delay)
	{
		var path = Path.Combine(Path.GetTempPath(), $"win32aotblazor-b11-{Guid.NewGuid():N}.asset");
		File.WriteAllBytes(path, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });

		try
		{
			// (a) A seekable source — a file on disk, the case the old wrapper silently skipped.
			var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
			using var servedFile = WebView2ResourceHandler.MakeSeekable(file);

			if (!servedFile.CanSeek)
			{
				throw new InvalidOperationException("The browser was handed a stream it cannot seek.");
			}

			if (file.CanRead)
			{
				throw new InvalidOperationException("The file source is still open: its handle should have been released while serving.");
			}

			try
			{
				File.Delete(path);
			}
			catch (IOException exception)
			{
				throw new InvalidOperationException($"The served file was still locked on disk: {exception.Message}");
			}

			// (b) A non-seekable source keeps behaving as before: copied, source closed on the spot, answer seekable.
			var unseekable = new UnseekableStream(new MemoryStream([9, 8, 7]));
			using var servedBuffered = WebView2ResourceHandler.MakeSeekable(unseekable);

			if (!servedBuffered.CanSeek)
			{
				throw new InvalidOperationException("The browser was handed a non-seekable stream for buffered content.");
			}

			if (!unseekable.InnerDisposed)
			{
				throw new InvalidOperationException("A non-seekable source survived serving; it should be closed once copied.");
			}

			var read = new byte[3];
			if (servedBuffered.Read(read, 0, 3) != 3 || read[0] != 9 || read[2] != 7)
			{
				throw new InvalidOperationException("The buffered response stream lost content.");
			}

			// The browser probes with Seek before reading, so a served stream must survive being rewound.
			servedBuffered.Position = 0;
			if (servedBuffered.Read(read, 0, 1) != 1 || read[0] != 9)
			{
				throw new InvalidOperationException("The buffered response stream could not be rewound.");
			}
		}
		finally
		{
			TryDelete(path);
		}
	}

	private static void TryDelete(string path)
	{
		try
		{
			if (File.Exists(path))
			{
				File.Delete(path);
			}
		}
		catch (IOException)
		{
			// Left behind in temp: not a scenario failure.
		}
	}

	/// <summary>A stream that cannot seek, standing in for whatever the framework hands back for a non-file asset.</summary>
	private sealed class UnseekableStream(Stream inner) : Stream
	{
		public bool InnerDisposed { get; private set; }

		public override bool CanRead => !InnerDisposed && inner.CanRead;

		public override bool CanSeek => false;

		public override bool CanWrite => false;

		public override long Length => throw new NotSupportedException();

		public override long Position
		{
			get => throw new NotSupportedException();
			set => throw new NotSupportedException();
		}

		public override void Flush() => inner.Flush();

		public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);

		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

		public override void SetLength(long value) => throw new NotSupportedException();

		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

		protected override void Dispose(bool disposing)
		{
			if (disposing)
			{
				InnerDisposed = true;
				inner.Dispose();
			}

			base.Dispose(disposing);
		}
	}

	/// <summary>
	/// Two owners write one piece of state: the window hides the browser while minimized, the app hides it through
	/// <see cref="BlazorWebView.IsVisible"/>. A plain write from either side used to overwrite the other, so an app that hid
	/// its view saw the browser reappear on the next <c>WM_SIZE</c>. The controller's own flag is the observable here: resize
	/// and minimize/restore must never contradict what the app asked for.
	/// </summary>
	private static void HiddenViewStaysHiddenThroughResize(IServiceProvider services, int delay)
	{
		var window = OpenWindow(services, delay);

		try
		{
			var controller = window.View.Controller ?? throw new InvalidOperationException("The view has no browser controller after start.");

			if (!controller.IsVisible)
			{
				throw new InvalidOperationException("A freshly started view is expected to render.");
			}

			// (a) The app hides the view; a resize of any kind must not bring it back.
			window.View.IsVisible = false;
			Pump.For(TimeSpan.FromMilliseconds(200));

			if (controller.IsVisible)
			{
				throw new InvalidOperationException("Hiding the view did nothing: the browser was already shown again.");
			}

			_ = SetWindowPos(
				window.Handle,
				HWND.Null,
				0,
				0,
				GetClientWidth(window.Handle) + 80,
				GetClientHeight(window.Handle) + 60,
				SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
			Pump.For(TimeSpan.FromMilliseconds(500));

			if (controller.IsVisible)
			{
				throw new InvalidOperationException("Resizing the window showed a view the app had hidden.");
			}

			if (window.View.IsVisible)
			{
				throw new InvalidOperationException("The view stopped reporting its own visibility faithfully.");
			}

			// (b) Minimize and restore must not lose the app's request either: still hidden after restore.
			window.Minimize();
			Pump.For(TimeSpan.FromMilliseconds(500));
			if (controller.IsVisible)
			{
				throw new InvalidOperationException("A minimized window showed a view the app had hidden.");
			}

			window.Restore();
			Pump.For(TimeSpan.FromMilliseconds(500));
			if (controller.IsVisible)
			{
				throw new InvalidOperationException("Restoring from minimize showed a view the app had hidden.");
			}

			// (c) The app shows it again: an ordinary window renders, and only an actual minimize hides it.
			window.View.IsVisible = true;
			Pump.For(TimeSpan.FromMilliseconds(300));
			if (!controller.IsVisible)
			{
				throw new InvalidOperationException("The view stayed hidden after the app asked for it to show.");
			}

			window.Minimize();
			Pump.For(TimeSpan.FromMilliseconds(500));
			if (controller.IsVisible)
			{
				throw new InvalidOperationException("A minimized window kept rendering a visible view.");
			}

			window.Restore();
			Pump.For(TimeSpan.FromMilliseconds(500));
			if (!controller.IsVisible)
			{
				throw new InvalidOperationException("The browser stayed hidden after restore.");
			}

			// (d) The same request made before startup must survive the controller being created, instead of flashing visible.
			var early = new BorderlessBlazorWebViewWindow("Win32BlazorWebViewAot.LifetimeTests")
			{
				QuitOnDestroy = false,
			};

			Configure(early.View, services, delay);
			early.View.IsVisible = false;
			early.Show();

			var earlyStart = early.View.StartWebViewAsync();
			WaitFor(() => earlyStart.IsCompleted, TimeSpan.FromSeconds(90), "the pre-hidden view to start");
			if (earlyStart.IsFaulted)
			{
				throw earlyStart.Exception!.GetBaseException();
			}

			try
			{
				var earlyController = early.View.Controller ?? throw new InvalidOperationException("The pre-hidden view has no controller.");
				if (earlyController.IsVisible)
				{
					throw new InvalidOperationException("A view hidden before startup was shown when the browser was created.");
				}
			}
			finally
			{
				early.Close();
				WaitFor(() => early.IsDisposed, TimeSpan.FromSeconds(30), "the pre-hidden window to close");
			}
		}
		finally
		{
			window.Close();
			WaitFor(() => window.IsDisposed, TimeSpan.FromSeconds(30), "the window to close");
		}
	}

	/// <summary>
	/// A request carrying <c>Range</c> gets 206 and the bytes it named. Media elements seek with one range at a time, and a response
	/// without the matching status gives them the whole file where a slice was expected. The page issues the request through
	/// <c>fetch</c>, because only the browser sends one this library answers.
	/// </summary>
	private static void RangedRequestGetsPartialContent(IServiceProvider services, int delay)
	{
		// Text of a known length, so a slice is compared as text rather than as a byte count alone.
		var body = new string(Enumerable.Range(0, 1000).Select(i => (char)('a' + (i % 26))).ToArray());
		var path = WriteServedAsset("range-probe.txt", Encoding.UTF8.GetBytes(body));

		var window = OpenWindow(services, delay);
		try
		{
			var webView = RequireWebView();

			// The control first: an ordinary request has to keep answering 200 with the whole file and all of its length.
			var full = FetchProbe(webView, "range-probe.txt", rangeHeader: null);
			if (full != "200|-|bytes|1000")
			{
				throw new InvalidOperationException(
				$"An un-ranged request answered '{full}' instead of status 200, no Content-Range, Accept-Ranges: bytes and 1000 bytes.");
			}

			var slice = FetchProbe(webView, "range-probe.txt", "bytes=10-19");
			if (slice != "206|bytes 10-19/1000|bytes|10")
			{
				throw new InvalidOperationException(
				$"A request for bytes=10-19 answered '{slice}' instead of status 206, Content-Range 'bytes 10-19/1000' and 10 bytes.");
			}

			// The slice has to be the right ten characters, not merely ten of something.
			var text = FetchProbe(webView, "range-probe.txt", "bytes=10-19", includeBody: true);
			if (!text.EndsWith("|" + body[10..20], StringComparison.Ordinal))
			{
				throw new InvalidOperationException($"The ranged answer ended with '{text}' instead of the bytes 10 through 19.");
			}

			// Past the end is an answer of its own: no body, and the real length stated.
			var beyond = FetchProbe(webView, "range-probe.txt", "bytes=4000-5000");
			if (beyond != "416|*/1000|bytes|0")
			{
				throw new InvalidOperationException($"A range past the end answered '{beyond}' instead of 416 with Content-Range '*/1000'.");
			}

			// A header this library does not parse falls back to the whole file under its original status.
			var multi = FetchProbe(webView, "range-probe.txt", "bytes=0-9,20-29");
			if (multi != "200|-|bytes|1000")
			{
				throw new InvalidOperationException($"A multi-range request answered '{multi}' instead of the whole file as 200.");
			}

			s_notes.Add("ranged requests: 200 full, 206 slice with Content-Range, 416 past the end, multi-range served whole");
		}
		finally
		{
			window.Close();
			WaitFor(() => window.IsDisposed, TimeSpan.FromSeconds(30), "the window to close");
			DeleteServedAsset(path);
		}
	}

	/// <summary>
	/// A large asset must not hold this thread. The copy into memory used to run inside the request callback, so input and paint waited
	/// for it; above the library's threshold the answer goes through a deferral with the copy on a pool thread.
	/// The observable is a WM_TIMER count taken between the two log lines one response spans: receiving the request and writing the
	/// answer. A callback that copies inline never returns to the loop in between, so no tick can be counted there; a deferred answer
	/// leaves the loop free for the length of the copy.
	/// </summary>
	private static void LargeAssetServedWithoutStallingThePump(IServiceProvider services, int delay)
	{
		const string AssetName = "large-probe.bin";

		// Well above the library's threshold, and long enough to read that a ten-millisecond timer gets at least one turn inside the
		// copy on a fast machine — the assertion below counts turns, so a shorter copy would make it flaky rather than false.
		const int AssetBytes = 32 << 20;
		const int Requests = 3;

		var path = WriteServedAsset(AssetName, new byte[AssetBytes]);

		// The two log lines are Trace level, so this scenario needs its own provider at that level: the shared one filters them out.
		var spans = new ConcurrentQueue<(string Phase, long Ticks)>();
		var viewServices = new ServiceCollection();
		viewServices.AddWin32BlazorWebViewAot();
		viewServices.AddLogging(builder =>
		{
			builder.SetMinimumLevel(LogLevel.Trace);
			builder.AddProvider(new ServingSpanLogger(spans, AssetName));
		});

		using var provider = viewServices.BuildServiceProvider();
		var window = OpenWindow(provider, delay);
		var counter = CreateMessageCountingWindow();
		var timerId = (UIntPtr)0xB11B;
		try
		{
			var webView = RequireWebView();

			if (SetTimer(counter, timerId, 10, IntPtr.Zero) == UIntPtr.Zero)
			{
				throw new InvalidOperationException($"SetTimer failed: Win32 error {Marshal.GetLastWin32Error()}.");
			}

			ResetTimerProbe();

			var gaps = new List<string>();
			for (var i = 0; i < Requests; i++)
			{
				// A distinct query string per pass keeps each request out of the browser's cache; the library strips the query before
				// resolving the file, so every pass lands on this asset.
				var receivedBefore = spans.Count;
				_ = Evaluate(webView, $"fetch('{AssetName}?pass={i}', {{ cache: 'no-store' }}).then(r => r.arrayBuffer()).then(b => window['__bulk'] = b.byteLength)", seconds: 60);

				long arrived = -1;
				WaitFor(() => long.TryParse(Evaluate(webView, "window['__bulk']"), out arrived) && arrived == AssetBytes, TimeSpan.FromSeconds(60), $"pass {i} to deliver the asset");

				var phases = spans.ToArray()[receivedBefore..];
				var request = Array.FindIndex(phases, p => p.Phase == "request");
				var answered = Array.FindIndex(phases, request + 1, p => p.Phase == "response");
				if (request < 0 || answered < 0)
				{
					throw new InvalidOperationException(
						$"Pass {i} produced no pair of 'received' and 'answered' log lines for '{AssetName}', so the span cannot be measured. " +
						$"Captured: {phases.Length}.");
				}

				var ticksInside = phases[answered].Ticks - phases[request].Ticks;
				gaps.Add($"pass {i}: {ticksInside} tick(s) between receiving and answering");
				if (ticksInside < 1)
				{
					throw new InvalidOperationException(
						$"Pass {i} dispatched no timer message between receiving the request for '{AssetName}' and answering it: " +
						$"the copy of {AssetBytes >> 20} MB ran on this thread. Above the threshold it belongs on a pool thread, with the " +
						"answer handed back through a deferral.");
				}

				// Reset for the next pass so a stray line from an earlier one cannot pair with this one.
				_ = Evaluate(webView, "window['__bulk'] = 0", seconds: 20);
			}

			s_notes.Add(
				$"{AssetBytes >> 20} MB asset served {Requests}×; {string.Join("; ", gaps)}; " +
				$"longest timer gap in the run {Volatile.Read(ref s_maxTimerGapMs)} ms");
		}
		finally
		{
			_ = KillTimer(counter, timerId);
			_ = DestroyWindow(counter);
			window.Close();
			WaitFor(() => window.IsDisposed, TimeSpan.FromSeconds(30), "the window to close");
			DeleteServedAsset(path);
		}
	}

	/// <summary>
	/// Records the moment one response for <paramref name="assetName"/> was received and the moment its content was written, each with
	/// how many timer messages this thread had dispatched by then. Only those two lines of one asset are kept.
	/// </summary>
	private sealed class ServingSpanLogger(ConcurrentQueue<(string Phase, long Ticks)> sink, string assetName) : ILoggerProvider, ILogger
	{
		public ILogger CreateLogger(string categoryName) => this;

		public IDisposable? BeginScope<TState>(TState state)
			where TState : notnull => null;

		public bool IsEnabled(LogLevel logLevel) => true;

		public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
		{
			var message = formatter(state, exception);
			if (!message.Contains(assetName, StringComparison.Ordinal))
			{
				return;
			}

			string? phase = message.Contains("Handling web request", StringComparison.Ordinal)
				? "request"
				: message.Contains("Sending response content", StringComparison.Ordinal)
					? "response"
					: null;

			if (phase is not null)
			{
				sink.Enqueue((phase, Volatile.Read(ref s_timerDispatched)));
			}
		}

		public void Dispose()
		{
		}
	}

	/// <summary>
	/// A response prepared on a pool thread must still be able to answer. The event args arrive as a COM
	/// wrapper, and its reference outlives the request callback only while somebody holds it, so this forces
	/// full collections with finalizers between the deferral and the pump turn that answers: an answer that
	/// let go of its reference when the callback returned could not come back.
	/// </summary>
	private static void DeferredAnswerSurvivesCollection(IServiceProvider services, int delay)
	{
		// Above the library's 1 MiB threshold, so this response is answered through a deferral. Text of a
		// known length keeps the byte count readable: the probe measures what the page decoded, and
		// arbitrary bytes would not survive that as the same number of characters.
		const int PayloadBytes = 2 * 1024 * 1024;
		var block = new string(Enumerable.Range(0, 32).Select(i => (char)('a' + (i % 26))).ToArray());
		var body = string.Concat(Enumerable.Repeat(block, PayloadBytes / block.Length));
		var path = WriteServedAsset("deferred-collect-probe.txt", Encoding.UTF8.GetBytes(body));

		var window = OpenWindow(services, delay);
		try
		{
			var webView = RequireWebView();
			StartFetchProbe(webView, "deferred-collect-probe.txt", rangeHeader: null);

			// Pumping in slices with a collection after each one puts a full gen-2 collect and finalizer pass inside the deferral.
			var collections = 0;
			var outcome = "PENDING";
			WaitFor(
				() =>
				{
					Pump.For(TimeSpan.FromMilliseconds(5));
					GC.Collect(2, GCCollectionMode.Forced, true);
					GC.WaitForPendingFinalizers();
					collections++;
					outcome = Evaluate(webView, $"window['{FetchProbeSlot}']") ?? "PENDING";
					return outcome != "PENDING";
				},
				TimeSpan.FromSeconds(60),
				"the deferred fetch to settle");

			if (outcome.StartsWith("REJECT", StringComparison.Ordinal))
			{
				throw new InvalidOperationException($"The page could not fetch the deferred asset: {outcome}");
			}

			var expected = $"200|-|bytes|{PayloadBytes}";
			if (outcome != expected)
			{
				throw new InvalidOperationException(
					$"A deferred answer collected {collections} times before settling came back as '{outcome}' instead of '{expected}'.");
			}

			s_notes.Add($"deferred answer intact after {collections} forced collections: {outcome}");
		}
		finally
		{
			window.Close();
			WaitFor(() => window.IsDisposed, TimeSpan.FromSeconds(30), "the window to close");
			DeleteServedAsset(path);
		}
	}

	/// <summary>
	/// The site root these scenarios created for a probe, or <see langword="null"/> when the build already had one. A publish embeds
	/// its content and leaves the folder out, so the probe helpers make it themselves and hand it back afterwards.
	/// </summary>
	private static string? s_provisionedContentRoot;

	/// <summary>
	/// Writes content into the site root the view serves — <c>wwwroot</c> beside the executable — so a request for it reaches this
	/// library's handler. Called before the window opens: the provider chooses between files and embedded content once, at start.
	/// Names the assembly carries still answer from inside it, so a created folder only adds these probe files.
	/// </summary>
	private static string WriteServedAsset(string name, byte[] content)
	{
		var directory = Path.Combine(AppContext.BaseDirectory, "wwwroot");
		if (!Directory.Exists(directory))
		{
			Directory.CreateDirectory(directory);
			s_provisionedContentRoot = directory;
		}

		var path = Path.Combine(directory, name);
		File.WriteAllBytes(path, content);
		return path;
	}

	/// <summary>
	/// Deletes a probe file, then the site root when these scenarios created it and nothing is left inside. Handing the folder back
	/// keeps later scenarios on the embedded-only path a publish takes. A folder a file watcher still holds is left alone: an empty
	/// one changes no assertion.
	/// </summary>
	private static void DeleteServedAsset(string path)
	{
		TryDelete(path);

		var directory = s_provisionedContentRoot;
		if (directory is null || !Directory.Exists(directory) || Directory.EnumerateFileSystemEntries(directory).Any())
		{
			return;
		}

		try
		{
			Directory.Delete(directory);
			s_provisionedContentRoot = null;
		}
		catch (IOException)
		{
		}
	}

	private static DirectN.Extensions.Com.IComObject<WebView2.ICoreWebView2> RequireWebView() =>
		s_lastWebView ?? throw new InvalidOperationException("No browser was handed to BlazorWebViewInitialized, so there is no page to run script in.");

	/// <summary>
	/// The window property a fetch probe parks its answer on, so the result can be read back after this thread has pumped.
	/// </summary>
	private const string FetchProbeSlot = "__win32aot_fetch_probe";

	/// <summary>
	/// Starts one fetch in the live page without waiting for it, so a scenario can pump slices or force collections while the
	/// response is still on its way. <see cref="AwaitFetchProbe"/> reads the outcome of the pass this started.
	/// </summary>
	private static void StartFetchProbe(
		DirectN.Extensions.Com.IComObject<WebView2.ICoreWebView2> webView,
		string name,
		string? rangeHeader,
		bool includeBody = false)
	{
		var headers = rangeHeader is null ? string.Empty : $", headers: {{ 'Range': '{rangeHeader}' }}";
		var report = includeBody
			? "[r.status, r.headers.get('Content-Range') || '-', r.headers.get('Accept-Ranges') || '-', t.length, t].join('|')"
			: "[r.status, r.headers.get('Content-Range') || '-', r.headers.get('Accept-Ranges') || '-', t.length].join('|')";

		_ = Evaluate(
			webView,
			$"window['{FetchProbeSlot}'] = 'PENDING'; fetch('{name}', {{ cache: 'no-store'{headers} }}) "
			+ $".then(r => r.text().then(t => window['{FetchProbeSlot}'] = {report}), "
			+ $"e => window['{FetchProbeSlot}'] = 'REJECT ' + String(e));",
			seconds: 30);
	}

	/// <summary>
	/// Waits for the fetch probe this thread started and reports what came back as
	/// <c>status|Content-Range|Accept-Ranges|length</c>, plus the body when that probe asked for one.
	/// </summary>
	private static string AwaitFetchProbe(string name)
	{
		var webView = RequireWebView();
		string? outcome = null;
		WaitFor(
			() => (outcome = Evaluate(webView, $"window['{FetchProbeSlot}']")) is not null && outcome != "PENDING",
			TimeSpan.FromSeconds(60),
			$"the page's fetch of '{name}' to settle");

		if (outcome!.StartsWith("REJECT", StringComparison.Ordinal))
		{
			throw new InvalidOperationException($"The page could not fetch '{name}': {outcome}");
		}

		return outcome;
	}

	/// <summary>
	/// Fetches one URL from the live page and reports what came back as
	/// <c>status|Content-Range|Accept-Ranges|length[|body]</c>. The answer is parked on a window
	/// property and read back, because script results settle after this thread has pumped.
	/// </summary>
	private static string FetchProbe(
		DirectN.Extensions.Com.IComObject<WebView2.ICoreWebView2> webView,
		string name,
		string? rangeHeader,
		bool includeBody = false)
	{
		StartFetchProbe(webView, name, rangeHeader, includeBody);
		return AwaitFetchProbe(name);
	}

}
