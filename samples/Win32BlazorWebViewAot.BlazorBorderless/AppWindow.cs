using System;
using Win32BlazorWebViewAot;

namespace Win32BlazorWebViewAot.BlazorBorderless
{
    /// <summary>
    /// Handle on the main window for components: the title bar drives the window through this service because a
    /// borderless window has no OS caption — dragging, minimizing and closing must come from the page itself.
    /// The window is created after the service provider (it needs <c>Services</c>), so it attaches to the holder
    /// instead of the other way around.
    /// </summary>
    public sealed class AppWindow
    {
        private Win32Window? _window;

        internal void Attach(Win32Window window) => _window = window;

        /// <summary>
        /// Asks for the native move loop on this thread's queue, rather than starting it here. The mousedown reaches this method
        /// as a Blazor event carried over the browser's message channel, and the move loop is modal: run inside that handler it
        /// would hold the handler and all later browser events until the pointer is released. Queued, the drag starts on the next
        /// turn of the pump. A thread with no queue pumping has nothing to hold the request, so the direct call covers that case.
        /// </summary>
        public void BeginDrag()
        {
            if (_window is null)
            {
                return;
            }

            if (!_window.TryPostBeginDrag())
            {
                _window.BeginDrag();
            }
        }

        public void Minimize() => _window?.Minimize();

        public void Close() => _window?.Close();

        /// <summary>
        /// Maximizes to the work area, or restores when already maximized. The state is read from Windows rather than
        /// cached: the caption's double-click toggles it inside the library, and Win+Up does too, so any flag kept here
        /// would drift out of step with the window.
        /// </summary>
        public void ToggleMaximize()
        {
            if (_window is null)
            {
                return;
            }

            if (_window.IsMaximized)
            {
                _window.Restore();
            }
            else
            {
                _window.Maximize();
            }
        }
    }
}
