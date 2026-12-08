using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using LifetimeTests.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Win32BlazorWebViewAot;
using Functions = DirectN.Functions;
using HWND = DirectN.HWND;
using PEEK_MESSAGE_REMOVE_TYPE = DirectN.PEEK_MESSAGE_REMOVE_TYPE;
using POINT = DirectN.POINT;
using SET_WINDOW_POS_FLAGS = DirectN.SET_WINDOW_POS_FLAGS;

namespace Win32BlazorWebViewAot.LifetimeTests;

/// <summary>
/// Shared Win32 interop for the harness: P/Invoke declarations, structs, message/cursor constants and window-probing helpers (hover, raise, client size).
/// Shared by every scenario group; add raw interop here, not to a scenario file.
/// </summary>
internal static partial class Program
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private const uint MoEventLeftDown = 0x0002;
    private const uint MoEventLeftUp = 0x0004;

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(HWND hWnd, out NativeRect lpRect);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(HWND hWnd, out NativeRect lpRect);

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorInfo
    {
        public uint cbSize;
        public uint flags;
        public IntPtr hCursor;
        public int ptX;
        public int ptY;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorInfo(ref CursorInfo pci);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadCursorW(IntPtr hInstance, uint lpCursorName);

    private const uint IdcArrow = 32512;
    private const uint IdcSizeWe = 32644;

    // MAKEINTRESOURCE(IDC_SIZE_NS): the vertical size cursor a native frame shows over its top/bottom border.
    private const uint IdcSizeNs = 32645;

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(HWND hWnd, ref POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern void mouse_event(
        uint dwFlags,
        uint dx,
        uint dy,
        uint dwData,
        UIntPtr dwExtraInfo
    );

    // Real keyboard input, so the messages arrive through the same path a user's do — posted WM_KEYDOWN would skip the
    // system's own translation state and prove nothing about it.
    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    private const uint KeyEventKeyup = 0x0002;

    private const uint WmClose = 0x0010;

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(HWND hwnd);

    private static int WindowDpiOf(HWND hwnd)
    {
        var dpi = GetDpiForWindow(hwnd);
        return dpi == 0 ? 96 : (int)dpi;
    }

    // VK_A .. VK_C: letters, which a browser never treats as accelerator keys.
    private const byte VkA = 0x41;

    private const byte VkB = 0x42;
    private const byte VkC = 0x43;

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern HWND WindowFromPoint(POINT point);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(HWND hWnd);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(
        HWND hWnd,
        HWND hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        SET_WINDOW_POS_FLAGS uFlags
    );

    // Who holds mouse capture right now. A window that keeps it steals every later mouse message from its own non-client
    // area, so scenarios that press a button must find nobody holding it afterwards.
    [DllImport("user32.dll")]
    private static extern HWND GetCapture();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, char[] lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern IntPtr PostMessageW(
        IntPtr hWnd,
        uint message,
        IntPtr wParam,
        nint lParam
    );

    // Sent rather than posted: the call does not return until the target window's procedure has answered, which is what a
    // scenario needs when it wants a message delivered at an exact point — inside another window's creation sequence, say.
    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageW(
        IntPtr hWnd,
        uint message,
        IntPtr wParam,
        nint lParam
    );

    // A timer posts WM_TIMER to the owning thread's queue, which is how a scenario puts a non-input message in front of the drain.
    [DllImport("user32.dll")]
    private static extern UIntPtr SetTimer(
        IntPtr hWnd,
        UIntPtr nID,
        uint uElapse,
        IntPtr lpTimerFunc
    );

    [DllImport("user32.dll")]
    private static extern bool KillTimer(IntPtr hWnd, UIntPtr nID);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern HWND GetForegroundWindow();

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll")]
    private static extern uint SetErrorMode(uint uMode);

    // SetErrorMode alone leaves the error-reporting user interface enabled, so a crashing probe still gets a dialog.
    [DllImport("kernel32.dll")]
    private static extern int WerSetFlags(uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    // GDI objects held by this process. An HICON is one, so installs that never release what they replaced show up here as growth.
    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(IntPtr hProcess, uint uiFlags);

    private const uint GuiGdiObjects = 0;

    private static int GdiObjectCount() =>
        (int)GetGuiResources(Process.GetCurrentProcess().Handle, GuiGdiObjects);

    /// <summary>
    /// Whether a handle WM_GETICON answered with is still an icon Windows can read. GetIconInfo returns the bitmaps as new GDI objects,
    /// so both are deleted here — otherwise this probe leaks two objects per call and reports its own growth.
    /// </summary>
    private static bool IsLiveIcon(nint handle)
    {
        if (handle == 0 || !Functions.GetIconInfo(handle, out var info))
        {
            return false;
        }

        if (info.hbmMask != 0)
        {
            _ = Functions.DeleteObject(new DirectN.HGDIOBJ(info.hbmMask));
        }

        if (info.hbmColor != 0)
        {
            _ = Functions.DeleteObject(new DirectN.HGDIOBJ(info.hbmColor));
        }

        return true;
    }

    /// <summary>
    /// Hovers a pixel until it reports the wanted cursor, re-raising the window between attempts. Cursor shape is a live-desktop
    /// observable: another application taking the pixel or the foreground mid-run shows its own cursor there, which is not
    /// something this library caused. A pixel this window owns and still answers with the wrong cursor is a real defect and
    /// fails; one that never came back to us is reported as a skip.
    /// </summary>
    /// <returns><see langword="true"/> when the wanted cursor was observed on our own pixel.</returns>
    private static bool TryHoverForCursor(
        HWND hwnd,
        int x,
        int y,
        nint expected,
        out string? problem
    )
    {
        var info = default(CursorInfo);
        info.cbSize = (uint)Marshal.SizeOf<CursorInfo>();
        var ownedOnce = false;

        for (var attempt = 0; attempt < 6; attempt++)
        {
            if (WindowFromPoint(new POINT(x, y)) != hwnd)
            {
                // Someone else is over the pixel (or stole the foreground): raise and try again.
                RaiseAboveForeground(hwnd);
                Pump.For(TimeSpan.FromMilliseconds(120));
                continue;
            }

            ownedOnce = true;
            if (!SetCursorPos(x, y))
            {
                throw new InvalidOperationException($"Could not move the cursor to ({x},{y}).");
            }

            Pump.For(TimeSpan.FromMilliseconds(150));
            if (GetCursorInfo(ref info) && info.hCursor == expected)
            {
                problem = null;
                return true;
            }
        }

        var observed = GetCursorInfo(ref info) ? $"0x{info.hCursor.ToInt64():x}" : "unreadable";
        var owner = WindowFromPoint(new POINT(x, y));
        problem = ownedOnce
            ? $"cursor was {observed} on our own pixel"
            : $"pixel ({x},{y}) stayed with hwnd 0x{owner.Value:x}, never ours";
        return false;
    }

    private static void RaiseAboveForeground(HWND hwnd)
    {
        var foreground = GetForegroundWindow();
        var foregroundThread = GetWindowThreadProcessId(foreground, out _);
        var ownThread = GetCurrentThreadId();

        // Sharing input queues makes Windows treat us as if the user asked for this raise, defeating the foreground lock.
        var attached =
            foregroundThread != 0 && AttachThreadInput(ownThread, foregroundThread, true);
        _ = BringWindowToTop(hwnd);
        _ = SetForegroundWindow(hwnd);
        // hWndInsertAfter NULL is HWND_TOP; no move, no resize. Activation stays with the borrowed-foreground handshake.
        _ = SetWindowPos(
            hwnd,
            HWND.Null,
            0,
            0,
            0,
            0,
            SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE
        );
        if (attached)
        {
            _ = AttachThreadInput(ownThread, foregroundThread, false);
        }
    }

    private static int GetClientWidth(HWND hwnd)
    {
        _ = GetClientRect(hwnd, out var r);
        return r.Right - r.Left;
    }

    private static int GetClientHeight(HWND hwnd)
    {
        _ = GetClientRect(hwnd, out var r);
        return r.Bottom - r.Top;
    }

    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOPMOST = 0x8;
}
