<#
.SYNOPSIS
    Samples a window's client area from process start until it settles, and fails when the startup gap is an empty
    rectangle.

.DESCRIPTION
    A window built by this package appears before its page has drawn anything. What fills that gap is decided at
    start-up: a browser held out of the composition tree (BlazorWebView.HideUntilFirstPaint) leaves the window's own
    background color in charge, and an application that names no color gets Windows' light or dark app-mode color.
    Change either rule and the difference is only visible frame by frame, which is what this tool measures.

    Every pass samples the client area on a grid and records the dominant color plus how much of the area it covers.
    With -FailOnSolidFrame the run exits 1 as soon as one sampled frame is one flat color across at least 95 % of the
    client area: that shape is what an unpainted window looks like, and no page content produces it.

    A deliberate backdrop is also a flat color, so -ExpectedBackdrop names the color the application chose (for example
    "13,21,36"). Flat frames in exactly that color are then allowed; any other flat frame still fails. An application
    that named nothing should pass the app-mode color here too — RGB(255,255,255) on a light desktop, RGB(32,32,32) on
    a dark one.

.PARAMETER Exe
    Path to the executable to start. Required.

.PARAMETER OutDir
    Directory for frames-full.tsv (every sample) and frames-changes.tsv (one row per state change). Required.

.PARAMETER DurationMs
    How long to keep sampling. Defaults to 6000. The process is stopped when this expires.

.PARAMETER IntervalMs
    Milliseconds between samples. Defaults to 25 — short enough that a one-frame flash cannot slip between two samples.

.PARAMETER FailOnSolidFrame
    Exit with code 1 when any frame after the window first appears is flat across at least 95 % of its client area.

.PARAMETER ExpectedBackdrop
    "r,g,b" of the background color the application named. Flat frames in that color (within four per channel) are not
    failures.

.EXAMPLE
    tools\capture-startup.ps1 `
        -Exe samples\Win32BlazorWebViewAot.Vue\bin\Debug\net10.0-windows10.0.19041.0\Win32BlazorWebViewAot.Vue.exe `
        -OutDir .tmp\vue-startup -FailOnSolidFrame -ExpectedBackdrop "13,21,36"

    Exit codes: 0 = no offending frame, 1 = at least one flat frame was sampled, 2 = the run could not be measured (bad
    arguments, no window appeared).
#>

param(
    [Parameter(Mandatory = $true)][string]$Exe,
    [Parameter(Mandatory = $true)][string]$OutDir,
    [int]$DurationMs = 6000,
    [int]$IntervalMs = 25,
    [switch]$FailOnSolidFrame,
    [string]$ExpectedBackdrop
)

$ErrorActionPreference = "Stop"

Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class StartupCaptureNative {
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out Rect r);
  [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out Rect r);
  [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h, ref Point p);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern IntPtr GetWindowLongPtrW(IntPtr h, int index);
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc callback, IntPtr param);

  public delegate bool EnumProc(IntPtr handle, IntPtr param);

  [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
  [StructLayout(LayoutKind.Sequential)] public struct Point { public int X, Y; }

  // The largest visible top-level window of the process: a tray or tool window is not the one being measured.
  public static IntPtr FindMainWindow(uint target) {
    long bestArea = 0;
    IntPtr found = IntPtr.Zero;
    EnumWindows((handle, unused) => {
      uint pid;
      GetWindowThreadProcessId(handle, out pid);
      if (pid != target || !IsWindowVisible(handle)) {
        return true;
      }

      long extended = (long)GetWindowLongPtrW(handle, -20);   // GWL_EXSTYLE
      int style = (int)(long)GetWindowLongPtrW(handle, -16);  // GWL_STYLE
      if ((style & 0x10000000) == 0 || (extended & 0x80L) != 0) {   // WS_VISIBLE, not WS_EX_TOOLWINDOW
        return true;
      }

      Rect rect;
      long area = GetWindowRect(handle, out rect) ? (long)(rect.Right - rect.Left) * (rect.Bottom - rect.Top) : 0;
      if (area > bestArea) {
        bestArea = area;
        found = handle;
      }

      return true;
    }, IntPtr.Zero);

    return found;
  }

  // The client area in screen coordinates: the caption belongs to Windows, and only the client area can be unpainted.
  public static Rect ClientBounds(IntPtr handle) {
    Rect client;
    if (!GetClientRect(handle, out client)) {
      return new Rect();
    }

    Point origin = new Point { X = 0, Y = 0 };
    Point far = new Point { X = client.Right, Y = client.Bottom };
    ClientToScreen(handle, ref origin);
    ClientToScreen(handle, ref far);

    return new Rect { Left = origin.X, Top = origin.Y, Right = far.X, Bottom = far.Y };
  }
}
"@

[StartupCaptureNative]::SetProcessDPIAware() | Out-Null

if (-not [IO.Path]::IsPathRooted($OutDir)) { $OutDir = Join-Path (Get-Location).Path $OutDir }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$allowed = $null
if ($ExpectedBackdrop) {
    $parts = $ExpectedBackdrop.Split(",")
    if ($parts.Count -ne 3) {
        Write-Output "ERROR -ExpectedBackdrop wants three numbers, for example '13,21,36'."
        exit 2
    }

    $allowed = [pscustomobject]@{ R = [int]$parts[0]; G = [int]$parts[1]; B = [int]$parts[2] }
}

$stdoutLog = Join-Path $OutDir "app.log"
$stderrLog = Join-Path $OutDir "app.err"
$t0 = Get-Date
$process = Start-Process -FilePath $Exe -PassThru -WorkingDirectory (Split-Path -Parent $Exe) `
    -RedirectStandardOutput $stdoutLog -RedirectStandardError $stderrLog

$rows = New-Object System.Collections.ArrayList
$offenders = New-Object System.Collections.ArrayList
$sawWindow = $false

while (((Get-Date) - $t0).TotalMilliseconds -lt $DurationMs) {
    # Sleeping first means every path through the loop waits, including the ones that leave early: a busy loop here
    # would sample the same frame thousands of times and hide the one-frame flash this tool exists to catch.
    Start-Sleep -Milliseconds $IntervalMs

    $process.Refresh()
    if ($process.HasExited) {
        [void]$rows.Add("exited`t`t+$([int](((Get-Date) - $t0).TotalMilliseconds))ms")
        break
    }

    $handle = [StartupCaptureNative]::FindMainWindow([uint32]$process.Id)
    if ($handle -eq [IntPtr]::Zero) {
        [void]$rows.Add("no-window`t`t+$([int](((Get-Date) - $t0).TotalMilliseconds))ms")
        continue
    }

    $bounds = [StartupCaptureNative]::ClientBounds($handle)
    $width = $bounds.Right - $bounds.Left
    $height = $bounds.Bottom - $bounds.Top
    if ($width -lt 41 -or $height -lt 41) {
        continue
    }

    $sawWindow = $true
    $bitmap = New-Object System.Drawing.Bitmap($width, $height)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.CopyFromScreen($bounds.Left, $bounds.Top, 0, 0, (New-Object System.Drawing.Size($width, $height)))

        $tally = @{}
        $total = 0
        $stepX = [Math]::Max(4, [int]($width / 200))
        $stepY = [Math]::Max(4, [int]($height / 150))
        for ($y = 2; $y -lt $height - 2; $y += $stepY) {
            for ($x = 2; $x -lt $width - 2; $x += $stepX) {
                $pixel = $bitmap.GetPixel($x, $y)
                $total++
                $key = "$($pixel.R),$($pixel.G),$($pixel.B)"
                if ($tally.ContainsKey($key)) { $tally[$key]++ } else { $tally[$key] = 1 }
            }
        }

        $top = $tally.GetEnumerator() | Sort-Object -Property Value -Descending | Select-Object -First 1
        $share = if ($total -gt 0) { 100.0 * $top.Value / $total } else { 0 }
        $distinct = $tally.Count
        $state = if ($distinct -le 3) { "flat" } elseif ($share -ge 80) { "mostly-one-color" } else { "content" }
        $elapsed = [int](((Get-Date) - $t0).TotalMilliseconds)

        [void]$rows.Add(("{0}`t{1}`t+{2}ms`tdom=RGB({3})`tshare={4:N1}%`tcolors={5}" -f `
                $state, "", $elapsed, $top.Key, $share, $distinct))

        if ($FailOnSolidFrame -and $share -ge 95) {
            $isAllowed = $false
            if ($allowed) {
                $channels = $top.Key.Split(",")
                $isAllowed = ([Math]::Abs([int]$channels[0] - $allowed.R) -le 4) -and
                    ([Math]::Abs([int]$channels[1] - $allowed.G) -le 4) -and
                    ([Math]::Abs([int]$channels[2] - $allowed.B) -le 4)
            }

            if (-not $isAllowed) {
                [void]$offenders.Add(("{0} flat client area at +{1}ms: RGB({2}) covers {3:N1}% of it" -f `
                        "FAIL", $elapsed, $top.Key, $share))
            }
        }

    } finally {
        $graphics.Dispose()
        $bitmap.Dispose()
    }
}

# Consecutive rows in the same state collapse, so the change log stays readable next to the full one.
$collapsed = New-Object System.Collections.ArrayList
$lastKey = $null
foreach ($row in $rows) {
    $key = ($row -split "`t")[0]
    if ($key -ne $lastKey) { [void]$collapsed.Add($row); $lastKey = $key }
}

$rows | Set-Content (Join-Path $OutDir "frames-full.tsv")
$collapsed | Set-Content (Join-Path $OutDir "frames-changes.tsv")

Write-Output ("process start:  " + $t0.ToString("HH:mm:ss.fff"))
Write-Output ("frames sampled: " + $rows.Count)

if (-not $sawWindow) {
    Write-Output "ERROR no window of the started process was ever visible, so nothing could be measured."
    if (-not $process.HasExited) { Stop-Process -Id $process.Id -Force }
    exit 2
}

Write-Output "--- state changes ---"
$collapsed | ForEach-Object { Write-Output $_ }

if (-not $process.HasExited) { Stop-Process -Id $process.Id -Force }

if ($offenders.Count -gt 0) {
    Write-Output "--- offending frames ---"
    $offenders | ForEach-Object { Write-Output $_ }
    $report = Join-Path $OutDir "frames-full.tsv"
    Write-Output ("FAIL " + $offenders.Count + " frame(s) showed an empty client area; see " + $report)
    exit 1
}

if ($FailOnSolidFrame) {
    Write-Output "PASS no flat client area was sampled after the window appeared."
}

exit 0
