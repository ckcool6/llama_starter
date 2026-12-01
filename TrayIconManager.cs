using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace llamaStarter;

public sealed class TrayIconManager : IDisposable
{
    private const uint WM_USER = 0x0400;
    private const uint WM_TRAYICON = WM_USER + 2048;

    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_LBUTTONDBLCLK = 0x0203;
    private const uint WM_RBUTTONUP = 0x0205;

    private const int NIF_MESSAGE = 0x0001;
    private const int NIF_ICON = 0x0002;
    private const int NIF_TIP = 0x0004;
    private const int NIF_INFO = 0x0010;

    private const int NIM_ADD = 0x0000;
    private const int NIM_MODIFY = 0x0001;
    private const int NIM_DELETE = 0x0002;

    private const int NIIF_INFO = 0x0001;
    private const uint NIN_BALLOONUSERCLICK = 0x0405; // User clicked the notification banner

    private const uint MF_STRING = 0x0000;
    private const uint MF_SEPARATOR = 0x0800;
    private const uint TPM_RETURNCMD = 0x0100;
    private const uint TPM_RIGHTBUTTON = 0x0002;

    private const int CMD_RESTORE = 1001;
    private const int CMD_EXIT = 1002;

    private readonly nint _hwnd;
    private readonly SubclassProc _subclassProc;
    private bool _isCreated;
    private const nuint SubclassId = 999;

    // Dual-state icons and status tracking
    private nint _hNormalIcon = nint.Zero;
    private nint _hActiveIcon = nint.Zero;
    private bool _isRunningState = false;
    private readonly string _baseTooltip;

    public event Action? RestoreRequested;
    public event Action? ExitRequested;

    public TrayIconManager(nint hwnd, string tooltip)
    {
        _hwnd = hwnd;
        _baseTooltip = tooltip;
        _subclassProc = WindowSubclassHandler;

        // Initialize base icon and synthesize badged active icon in memory
        InitializeIcons();

        // Subclass the Win32 window procedure to listen for tray notifications
        SetWindowSubclass(_hwnd, _subclassProc, SubclassId, 0);

        // Create the system tray icon
        CreateTrayIcon(tooltip);
    }

    private void InitializeIcons()
    {
        _hNormalIcon = LoadNormalAppIcon();

        // Synthesize an active badge indicator over the base icon entirely in-memory
        _hActiveIcon = CreateActiveBadgedIcon(_hNormalIcon);
    }

    private nint LoadNormalAppIcon()
    {
        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        if (File.Exists(iconPath))
        {
            int cx = GetSystemMetrics(49); // SM_CXSMICON
            int cy = GetSystemMetrics(50); // SM_CYSMICON
            nint hIcon = LoadImage(nint.Zero, iconPath, 1 /* IMAGE_ICON */, cx, cy, 0x0010 /* LR_LOADFROMFILE */);
            if (hIcon != nint.Zero) return hIcon;
        }

        nint fallback = ExtractIcon(nint.Zero, Environment.ProcessPath ?? string.Empty, 0);
        if (fallback == nint.Zero || fallback == 1)
        {
            fallback = LoadIcon(nint.Zero, (nint)32512); // IDI_APPLICATION
        }
        return fallback;
    }

    /// <summary>
    /// Synthesizes an active status icon in memory by overlaying a luminous green badge in the bottom-right corner.
    /// </summary>
    private static nint CreateActiveBadgedIcon(nint hBaseIcon)
    {
        if (hBaseIcon == nint.Zero) return nint.Zero;

        if (!GetIconInfo(hBaseIcon, out ICONINFO ii)) return hBaseIcon;

        nint hdcScreen = GetDC(nint.Zero);
        nint hdcMem = CreateCompatibleDC(hdcScreen);

        try
        {
            // Retrieve dimensions of the base icon
            BITMAP bm = new();
            GetObject(ii.hbmColor, Marshal.SizeOf<BITMAP>(), out bm);
            int width = bm.bmWidth;
            int height = bm.bmHeight;

            BITMAPINFO bmi = new();
            bmi.bmiHeader.biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>();
            bmi.bmiHeader.biWidth = width;
            bmi.bmiHeader.biHeight = -height; // Top-down DIB
            bmi.bmiHeader.biPlanes = 1;
            bmi.bmiHeader.biBitCount = 32;
            bmi.bmiHeader.biCompression = 0;  // BI_RGB

            int[] pixels = new int[width * height];
            GetDIBits(hdcMem, ii.hbmColor, 0, (uint)height, pixels, ref bmi, 0);

            // Adaptive sizing: badge diameter is approximately 38% of the icon width
            int dotDiameter = Math.Max(5, (int)(width * 0.38));
            int radius = dotDiameter / 2;
            int centerX = width - radius - 1;
            int centerY = height - radius - 1;

            int rInnerSq = (radius - 1) * (radius - 1);
            int rOuterSq = (radius + 1) * (radius + 1);

            // Rasterize circular indicator badge pixel-by-pixel
            for (int y = Math.Max(0, centerY - radius - 1); y < Math.Min(height, centerY + radius + 2); y++)
            {
                for (int x = Math.Max(0, centerX - radius - 1); x < Math.Min(width, centerX + radius + 2); x++)
                {
                    int dx = x - centerX;
                    int dy = y - centerY;
                    int distSq = dx * dx + dy * dy;

                    if (distSq <= rInnerSq)
                    {
                        // Inner green core with subtle specular highlight at top-left
                        if (dx <= 0 && dy <= 0 && distSq <= (rInnerSq / 2))
                        {
                            pixels[y * width + x] = unchecked((int)0xFF69F0AE); // Specular highlight
                        }
                        else
                        {
                            pixels[y * width + x] = unchecked((int)0xFF00E676); // Emerald neon green
                        }
                    }
                    else if (distSq <= rOuterSq)
                    {
                        // Outer dark border to ensure high contrast against both light and dark taskbars
                        pixels[y * width + x] = unchecked((int)0xFF121212);
                    }
                }
            }

            // Write modified 32-bit ARGB pixels back into the color bitmap
            SetDIBits(hdcMem, ii.hbmColor, 0, (uint)height, pixels, ref bmi, 0);

            // Clear corresponding mask bits to black (0 = opaque) to prevent legacy clipping
            SelectObject(hdcMem, ii.hbmMask);
            PatBlt(hdcMem, centerX - radius - 1, centerY - radius - 1, (radius + 1) * 2, (radius + 1) * 2, 0x00000042 /* BLACKNESS */);

            // Create and return the synthesized active icon handle
            return CreateIconIndirect(ref ii);
        }
        catch
        {
            return hBaseIcon;
        }
        finally
        {
            DeleteDC(hdcMem);
            ReleaseDC(nint.Zero, hdcScreen);
            DeleteObject(ii.hbmColor);
            DeleteObject(ii.hbmMask);
        }
    }

    private void CreateTrayIcon(string tooltip)
    {
        var nid = new NOTIFYICONDATA
        {
            cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage = (int)WM_TRAYICON,
            hIcon = _hNormalIcon,
            szTip = tooltip.Length > 127 ? tooltip[..127] : tooltip
        };

        _isCreated = Shell_NotifyIcon(NIM_ADD, ref nid);
    }

    /// <summary>
    /// Dynamically toggles between normal and active tray icons based on whether instances are running.
    /// </summary>
    public void SetRunningState(bool isRunning)
    {
        // Avoid redundant Win32 modifications if state has not changed
        if (!_isCreated || _isRunningState == isRunning) return;

        _isRunningState = isRunning;
        nint targetIcon = isRunning ? _hActiveIcon : _hNormalIcon;
        if (targetIcon == nint.Zero) targetIcon = _hNormalIcon;

        string tipText = isRunning ? $"{_baseTooltip} [Running]" : _baseTooltip;
        if (tipText.Length > 127) tipText = tipText[..127];

        var nid = new NOTIFYICONDATA
        {
            cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = NIF_ICON | NIF_TIP,
            hIcon = targetIcon,
            szTip = tipText
        };

        Shell_NotifyIcon(NIM_MODIFY, ref nid);
    }

    private nint WindowSubclassHandler(nint hWnd, uint uMsg, nint wParam, nint lParam, nuint uIdSubclass, nuint dwRefData)
    {
        if (uMsg == WM_TRAYICON)
        {
            uint mouseMsg = (uint)(lParam.ToInt64() & 0xFFFF);

            // Left-click, double-click, or clicking the notification banner restores the main window
            if (mouseMsg is WM_LBUTTONUP or WM_LBUTTONDBLCLK or NIN_BALLOONUSERCLICK)
            {
                RestoreRequested?.Invoke();
                return 0;
            }
            else if (mouseMsg == WM_RBUTTONUP)
            {
                ShowContextMenu();
                return 0;
            }
        }

        return DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }

    private void ShowContextMenu()
    {
        GetCursorPos(out POINT pt);
        nint hMenu = CreatePopupMenu();

        AppendMenu(hMenu, MF_STRING, (nuint)CMD_RESTORE, "Show Window");
        AppendMenu(hMenu, MF_SEPARATOR, 0, string.Empty);
        AppendMenu(hMenu, MF_STRING, (nuint)CMD_EXIT, "Exit");

        // Win32 requires the window to be in the foreground before TrackPopupMenu, otherwise clicking outside will not dismiss the menu
        SetForegroundWindow(_hwnd);
        int cmd = TrackPopupMenu(hMenu, TPM_RETURNCMD | TPM_RIGHTBUTTON, pt.X, pt.Y, 0, _hwnd, nint.Zero);
        PostMessage(_hwnd, 0, nint.Zero, nint.Zero);
        DestroyMenu(hMenu);

        if (cmd == CMD_RESTORE)
        {
            RestoreRequested?.Invoke();
        }
        else if (cmd == CMD_EXIT)
        {
            ExitRequested?.Invoke();
        }
    }

    /// <summary>
    /// Displays a native system tray notification banner.
    /// </summary>
    public void ShowNotification(string title, string message)
    {
        if (!_isCreated) return;

        var nid = new NOTIFYICONDATA
        {
            cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = NIF_INFO,
            szInfo = message.Length > 255 ? message[..255] : message,
            szInfoTitle = title.Length > 63 ? title[..63] : title,
            dwInfoFlags = NIIF_INFO
        };

        Shell_NotifyIcon(NIM_MODIFY, ref nid);
    }

    public void Dispose()
    {
        if (_isCreated)
        {
            var nid = new NOTIFYICONDATA
            {
                cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
                hWnd = _hwnd,
                uID = 1
            };
            Shell_NotifyIcon(NIM_DELETE, ref nid);
            _isCreated = false;
        }

        RemoveWindowSubclass(_hwnd, _subclassProc, SubclassId);

        // Free loaded native icon handles
        if (_hNormalIcon != nint.Zero)
        {
            DestroyIcon(_hNormalIcon);
            _hNormalIcon = nint.Zero;
        }

        if (_hActiveIcon != nint.Zero && _hActiveIcon != _hNormalIcon)
        {
            DestroyIcon(_hActiveIcon);
            _hActiveIcon = nint.Zero;
        }
    }

    #region P/Invoke

    private delegate nint SubclassProc(nint hWnd, uint uMsg, nint wParam, nint lParam, nuint uIdSubclass, nuint dwRefData);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public nint hWnd;
        public int uID;
        public int uFlags;
        public int uCallbackMessage;
        public nint hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public int dwState;
        public int dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public int uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public nint hbmMask;
        public nint hbmColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP
    {
        public int bmType;
        public int bmWidth;
        public int bmHeight;
        public int bmWidthBytes;
        public ushort bmPlanes;
        public ushort bmBitsPixel;
        public nint bmBits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(int dwMessage, ref NOTIFYICONDATA lpData);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern nint ExtractIcon(nint hInst, string pszExeFileName, int nIconIndex);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern nint LoadIcon(nint hInstance, nint lpIconName);

    [DllImport("user32.dll")]
    private static extern nint CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(nint hMenu, uint uFlags, nuint uIDNewItem, string lpNewItem);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(nint hMenu);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenu(nint hMenu, uint uFlags, int x, int y, int nReserved, nint hWnd, nint prcRect);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(nint hWnd, uint msg, nint wParam, nint lParam);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool SetWindowSubclass(nint hWnd, SubclassProc pfnSubclass, nuint uIdSubclass, nuint dwRefData);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool RemoveWindowSubclass(nint hWnd, SubclassProc pfnSubclass, nuint uIdSubclass);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hWnd, uint uMsg, nint wParam, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint LoadImage(nint hInst, string lpszName, uint uType, int cxDesired, int cyDesired, uint fuLoad);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(nint hIcon);

    [DllImport("user32.dll")]
    private static extern bool GetIconInfo(nint hIcon, out ICONINFO piconinfo);

    [DllImport("user32.dll")]
    private static extern nint CreateIconIndirect(ref ICONINFO piconinfo);

    [DllImport("user32.dll")]
    private static extern nint GetDC(nint hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint hWnd, nint hDC);

    [DllImport("gdi32.dll")]
    private static extern nint CreateCompatibleDC(nint hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(nint hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint hObject);

    [DllImport("gdi32.dll")]
    private static extern nint SelectObject(nint hdc, nint hgdiobj);

    [DllImport("gdi32.dll")]
    private static extern int GetObject(nint hgdiobj, int cbBuffer, out BITMAP lpvObject);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(nint hdc, nint hbm, uint start, uint cLines, [Out] int[] lpvBits, ref BITMAPINFO lpbmi, uint usage);

    [DllImport("gdi32.dll")]
    private static extern int SetDIBits(nint hdc, nint hbm, uint start, uint cLines, [In] int[] lpvBits, ref BITMAPINFO lpbmi, uint usage);

    [DllImport("gdi32.dll")]
    private static extern bool PatBlt(nint hdc, int nXLeft, int nYLeft, int nWidth, int nHeight, uint dwRop);

    #endregion
}