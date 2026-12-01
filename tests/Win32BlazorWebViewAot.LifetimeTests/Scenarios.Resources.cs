using System;
using System.IO;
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
}
