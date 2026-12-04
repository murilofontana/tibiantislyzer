using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Tibiantislyzer.Capture;

/// <summary>
/// Top-down BGRA pixel buffer captured passively from the target game window.
/// </summary>
public sealed class CapturedFrame
{
    public int Width { get; }
    public int Height { get; }
    public int ByteLength { get; }
    public byte[] Bgra { get; }

    public CapturedFrame(int width, int height, byte[] bgra)
    {
        Width = width;
        Height = height;
        ByteLength = width * height * 4;
        Bgra = bgra;
    }

    public bool TryGetRgb(int x, int y, out byte r, out byte g, out byte b)
    {
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height)
        {
            r = g = b = 0;
            return false;
        }
        int offset = (y * Width + x) * 4;
        b = Bgra[offset];
        g = Bgra[offset + 1];
        r = Bgra[offset + 2];
        return true;
    }

    public bool IsAllBlack()
    {
        int step = 4 * 97;
        for (int i = 0; i + 2 < ByteLength; i += step)
        {
            if (Bgra[i] != 0 || Bgra[i + 1] != 0 || Bgra[i + 2] != 0)
                return false;
        }
        return true;
    }

    public Bitmap ToBitmap()
    {
        var bmp = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
        var data = bmp.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            if (data.Stride == Width * 4)
            {
                Marshal.Copy(Bgra, 0, data.Scan0, ByteLength);
            }
            else
            {
                int rowBytes = Width * 4;
                for (int y = 0; y < Height; y++)
                    Marshal.Copy(Bgra, y * rowBytes, data.Scan0 + y * data.Stride, rowBytes);
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }
        return bmp;
    }

    public void SavePng(string path)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        using var bmp = ToBitmap();
        bmp.Save(path, ImageFormat.Png);
    }
}

public sealed class TibiaWindow
{
    private readonly object _captureLock = new();
    private byte[]? _reusableBuffer;

    public IntPtr Handle { get; private set; }
    public uint ProcessId { get; private set; }
    public string CaptureMode { get; set; }

    public TibiaWindow(IntPtr handle, string captureMode = "window")
    {
        Handle = handle;
        CaptureMode = captureMode;
        uint pid = 0;
        if (handle != IntPtr.Zero)
            NativeWin32.GetWindowThreadProcessId(handle, out pid);
        ProcessId = pid;
    }

    public bool IsForegroundOrSameProcess(IntPtr fgHwnd)
    {
        if (fgHwnd == IntPtr.Zero || !Exists)
            return false;
        if (fgHwnd == Handle)
            return true;
        if (NativeWin32.GetAncestor(fgHwnd, NativeWin32.GA_ROOT) == Handle)
            return true;
        if (ProcessId != 0)
        {
            NativeWin32.GetWindowThreadProcessId(fgHwnd, out uint fgPid);
            if (fgPid == ProcessId)
                return true;
        }
        return false;
    }

    public bool Exists => Handle != IntPtr.Zero && NativeWin32.IsWindow(Handle);
    public bool IsMinimized => Exists && NativeWin32.IsIconic(Handle);

    public static (string Title, string ClassName) GetWindowInfo(IntPtr hwnd)
    {
        var titleBuf = new char[256];
        var classBuf = new char[256];
        int tLen = NativeWin32.GetWindowText(hwnd, titleBuf, titleBuf.Length);
        int cLen = NativeWin32.GetClassName(hwnd, classBuf, classBuf.Length);
        return (new string(titleBuf, 0, Math.Max(0, tLen)), new string(classBuf, 0, Math.Max(0, cLen)));
    }

    public static IntPtr GetWindowAtScreenPoint(int x, int y)
    {
        var pt = new NativeWin32.POINT { X = x, Y = y };
        var hwnd = NativeWin32.WindowFromPoint(pt);
        return hwnd == IntPtr.Zero ? IntPtr.Zero : NativeWin32.GetAncestor(hwnd, NativeWin32.GA_ROOT);
    }

    public static IntPtr FindWindow(string className, string title)
    {
        var exactClassMatches = new List<(IntPtr Hwnd, string Title)>();
        var fallbackMatches = new List<(IntPtr Hwnd, string Title, string ClassName)>();

        NativeWin32.EnumWindows((hwnd, _) =>
        {
            if (NativeWin32.IsWindowVisible(hwnd))
            {
                var (t, c) = GetWindowInfo(hwnd);
                if (string.Equals(c, className, StringComparison.Ordinal))
                {
                    exactClassMatches.Add((hwnd, t));
                }
                else if (LooksLikeTibiantisWindow(t, c))
                {
                    fallbackMatches.Add((hwnd, t, c));
                }
            }
            return true;
        }, IntPtr.Zero);

        foreach (var (hwnd, t) in exactClassMatches)
        {
            if (string.Equals(t, title, StringComparison.Ordinal))
                return hwnd;
        }
        if (exactClassMatches.Count == 1)
            return exactClassMatches[0].Hwnd;

        foreach (var (hwnd, t, _) in fallbackMatches)
        {
            if (string.Equals(t.Trim(), title.Trim(), StringComparison.OrdinalIgnoreCase))
                return hwnd;
        }
        return fallbackMatches.Count == 1 ? fallbackMatches[0].Hwnd : IntPtr.Zero;
    }

    public static bool LooksLikeTibiantisWindow(string title, string className)
    {
        string trimmedTitle = title.Trim();
        if (trimmedTitle.Contains("Tibiantislyzer", StringComparison.OrdinalIgnoreCase))
            return false;
        return className.StartsWith("Tibiantis", StringComparison.OrdinalIgnoreCase)
            || trimmedTitle.Equals("Tibiantis", StringComparison.OrdinalIgnoreCase)
            || trimmedTitle.StartsWith("Tibiantis ", StringComparison.OrdinalIgnoreCase)
            || trimmedTitle.StartsWith("Tibiantis -", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Converts a physical PerMonitorV2 screen coordinate (from RegionSelectorForm) into client coordinates
    /// matching the captured frame's DPI coordinate space (even when Tibiantis is DPI-unaware on 125%/150% displays).
    /// </summary>
    public Point ScreenToClient(Point physicalScreenPt)
    {
        var pt = new NativeWin32.POINT { X = physicalScreenPt.X, Y = physicalScreenPt.Y };
        if (string.Equals(CaptureMode, "window", StringComparison.OrdinalIgnoreCase) && Handle != IntPtr.Zero)
        {
            // Must be called while thread is still PerMonitorV2: maps physical desktop pt -> target window's logical pt
            try { NativeWin32.PhysicalToLogicalPointForPerMonitorDPI(Handle, ref pt); } catch { }

            return WithDpiContext(() =>
            {
                NativeWin32.ScreenToClient(Handle, ref pt);
                return new Point(pt.X, pt.Y);
            });
        }

        NativeWin32.ScreenToClient(Handle, ref pt);
        return new Point(pt.X, pt.Y);
    }

    /// <summary>
    /// Captures the client area. When <paramref name="reuseBuffer"/> is true (background loop),
    /// reuses a single backing array to avoid Large Object Heap allocations.
    /// </summary>
    public CapturedFrame? Capture(bool reuseBuffer = true)
    {
        if (!Exists || IsMinimized)
            return null;

        lock (_captureLock)
        {
            if (string.Equals(CaptureMode, "window", StringComparison.OrdinalIgnoreCase))
            {
                var windowFrame = WithDpiContext(() =>
                {
                    if (!NativeWin32.GetClientRect(Handle, out var rc))
                        return null;

                    int w = rc.Right - rc.Left;
                    int h = rc.Bottom - rc.Top;
                    if (w <= 0 || h <= 0)
                        return null;

                    byte[] buffer = GetBuffer(w * h * 4, reuseBuffer);
                    return CaptureInternal(w, h, buffer, (mem, _) =>
                        NativeWin32.PrintWindow(Handle, mem, NativeWin32.PW_CLIENTONLY | NativeWin32.PW_RENDERFULLCONTENT));
                });

                if (windowFrame is not null && !windowFrame.IsAllBlack())
                    return windowFrame;
            }

            // Screen fallback (BitBlt): run in caller's physical PerMonitorV2 context to match desktop DC
            if (!NativeWin32.GetClientRect(Handle, out var screenRc))
                return null;

            int sw = screenRc.Right - screenRc.Left;
            int sh = screenRc.Bottom - screenRc.Top;
            if (sw <= 0 || sh <= 0)
                return null;

            var origin = new NativeWin32.POINT { X = 0, Y = 0 };
            NativeWin32.ClientToScreen(Handle, ref origin);
            byte[] screenBuf = GetBuffer(sw * sh * 4, reuseBuffer);
            var fallback = CaptureInternal(sw, sh, screenBuf, (mem, screen) =>
                NativeWin32.BitBlt(mem, 0, 0, sw, sh, screen, origin.X, origin.Y, NativeWin32.SRCCOPY));

            return fallback is null || fallback.IsAllBlack() ? null : fallback;
        }
    }

    private byte[] GetBuffer(int needed, bool reuseBuffer)
    {
        if (!reuseBuffer)
            return new byte[needed];

        if (_reusableBuffer is null || _reusableBuffer.Length < needed || _reusableBuffer.Length > needed * 2)
            _reusableBuffer = new byte[needed];
        return _reusableBuffer;
    }

    private T WithDpiContext<T>(Func<T> action)
    {
        IntPtr prev = IntPtr.Zero;
        if (Handle != IntPtr.Zero)
        {
            try
            {
                var ctx = NativeWin32.GetWindowDpiAwarenessContext(Handle);
                if (ctx != IntPtr.Zero)
                    prev = NativeWin32.SetThreadDpiAwarenessContext(ctx);
            }
            catch { }
        }
        try
        {
            return action();
        }
        finally
        {
            if (prev != IntPtr.Zero)
            {
                try { NativeWin32.SetThreadDpiAwarenessContext(prev); } catch { }
            }
        }
    }

    private static CapturedFrame? CaptureInternal(int w, int h, byte[] buffer, Func<IntPtr, IntPtr, bool> draw)
    {
        IntPtr screenDc = NativeWin32.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
            return null;

        IntPtr memDc = NativeWin32.CreateCompatibleDC(screenDc);
        IntPtr bmp = NativeWin32.CreateCompatibleBitmap(screenDc, w, h);
        IntPtr old = NativeWin32.SelectObject(memDc, bmp);
        try
        {
            if (!draw(memDc, screenDc))
                return null;

            NativeWin32.SelectObject(memDc, old);
            var info = new NativeWin32.BITMAPINFO
            {
                bmiHeader = new NativeWin32.BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<NativeWin32.BITMAPINFOHEADER>(),
                    biWidth = w,
                    biHeight = -h, // top-down
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = NativeWin32.BI_RGB,
                },
                bmiColors = new uint[3]
            };

            if (NativeWin32.GetDIBits(memDc, bmp, 0, (uint)h, buffer, ref info, NativeWin32.DIB_RGB_COLORS) != h)
                return null;

            return new CapturedFrame(w, h, buffer);
        }
        finally
        {
            NativeWin32.SelectObject(memDc, old);
            NativeWin32.DeleteObject(bmp);
            NativeWin32.DeleteDC(memDc);
            NativeWin32.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }
}
