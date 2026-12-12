using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LensaTerjemah
{
    public struct PhysicalRect
    {
        public int X;
        public int Y;
        public int Width;
        public int Height;
    }

    public static class Win32Helper
    {
        public const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;

        public const int GWL_EXSTYLE = -20;
        public const int WS_EX_TRANSPARENT = 0x00000020;
        public const int WS_EX_LAYERED = 0x00080000;

        public const int WM_HOTKEY = 0x0312;
        public const int WH_KEYBOARD_LL = 13;
        public const int WM_KEYDOWN = 0x0100;
        public const int WM_KEYUP = 0x0101;
        public const int WM_SYSKEYDOWN = 0x0104;
        public const int WM_SYSKEYUP = 0x0105;

        public const uint MOD_CONTROL = 0x0002;
        public const uint MOD_SHIFT = 0x0004;
        public const uint MOD_NOREPEAT = 0x4000;

        public const int HOTKEY_TRANSLATE_ID = 9001;
        public const int HOTKEY_LOCK_ID = 9002;
        public const int HOTKEY_SNIP_ID = 9003;

        public const uint VK_T = 0x54;
        public const uint VK_S = 0x53;
        public const uint VK_L = 0x4C;
        private const int VK_CONTROL = 0x11;
        private const int VK_MENU = 0x12;
        private const int VK_LWIN = 0x5B;
        private const int VK_RWIN = 0x5C;

        public delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        private const uint SWP_NOACTIVATE = 0x0010;
        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

        private static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        public static extern IntPtr GetModuleHandle(string lpModuleName);

        public static bool IsModifierHeld()
        {
            return (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0
                || (GetAsyncKeyState(VK_MENU) & 0x8000) != 0
                || (GetAsyncKeyState(VK_LWIN) & 0x8000) != 0
                || (GetAsyncKeyState(VK_RWIN) & 0x8000) != 0;
        }

        /// <summary>
        /// Mendapatkan area piksel fisik monitor tempat kursor mouse berada saat ini.
        /// </summary>
        public static PhysicalRect GetActiveMonitorRectPx()
        {
            Rectangle b = Screen.FromPoint(Cursor.Position).Bounds;
            return new PhysicalRect
            {
                X = b.X,
                Y = b.Y,
                Width = b.Width,
                Height = b.Height
            };
        }

        /// <summary>
        /// Memindahkan & mengubah ukuran jendela menggunakan koordinat piksel fisik (akurat untuk multi-monitor & DPI).
        /// </summary>
        public static void MoveWindowPhysical(IntPtr hwnd, PhysicalRect rect)
        {
            SetWindowPos(hwnd, HWND_TOPMOST, rect.X, rect.Y, rect.Width, rect.Height, SWP_NOACTIVATE);
        }

        private const string StartupRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string StartupValueName = "LensaTerjemah";

        public static bool IsAutoStartEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(StartupRunKey, false))
                {
                    if (key == null) return false;
                    string val = key.GetValue(StartupValueName) as string;
                    return !string.IsNullOrEmpty(val);
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool SetAutoStart(bool enable, out string error)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(StartupRunKey, true))
                {
                    if (key == null)
                    {
                        error = "Gagal membuka registry Startup Windows.";
                        return false;
                    }

                    if (enable)
                    {
                        string exePath = Assembly.GetExecutingAssembly().Location;
                        key.SetValue(StartupValueName, "\"" + exePath + "\"");
                    }
                    else
                    {
                        if (key.GetValue(StartupValueName) != null)
                            key.DeleteValue(StartupValueName, false);
                    }
                }
                error = null;
                return true;
            }
            catch (Exception ex)
            {
                error = "Gagal mengubah Startup Windows: " + ex.Message;
                return false;
            }
        }

        public static void EnablePerMonitorDpiAwareness()
        {
            try
            {
                SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
            }
            catch
            {
                // Abaikan jika OS tidak mendukung Per-Monitor V2
            }
        }

        public static bool ExcludeFromCapture(IntPtr hwnd, out string error)
        {
            if (SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE))
            {
                error = null;
                return true;
            }
            int code = Marshal.GetLastWin32Error();
            error = "SetWindowDisplayAffinity gagal (kode " + code + "). Pastikan Windows 10 versi 2004+ atau Windows 11.";
            return false;
        }

        public static void SetClickThrough(IntPtr hwnd, bool enable)
        {
            int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
            if (enable)
            {
                SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_LAYERED | WS_EX_TRANSPARENT);
            }
            else
            {
                SetWindowLong(hwnd, GWL_EXSTYLE, exStyle & ~WS_EX_TRANSPARENT);
            }
        }

        public static PhysicalRect? GetCaptureRectPx(IntPtr hwnd, int topInsetPx)
        {
            RECT rect;
            if (!GetClientRect(hwnd, out rect))
                return null;

            POINT origin = new POINT { X = 0, Y = 0 };
            if (!ClientToScreen(hwnd, ref origin))
                return null;

            int totalW = Math.Max(1, rect.Right - rect.Left);
            int totalH = Math.Max(1, rect.Bottom - rect.Top);
            int inset = Math.Max(0, Math.Min(topInsetPx, totalH - 1));

            return new PhysicalRect
            {
                X = origin.X,
                Y = origin.Y + inset,
                Width = totalW,
                Height = Math.Max(1, totalH - inset)
            };
        }

        /// <summary>
        /// Menangkap area layar pada koordinat piksel fisik (mendukung DPI & multi-monitor).
        /// Karena WDA_EXCLUDEFROMCAPTURE aktif, overlay tidak ikut tertangkap.
        /// </summary>
        public static Bitmap CaptureScreenRegion(PhysicalRect rect, out string error)
        {
            Rectangle vs = SystemInformation.VirtualScreen;
            int left = Math.Max(rect.X, vs.Left);
            int top = Math.Max(rect.Y, vs.Top);
            int right = Math.Min(rect.X + rect.Width, vs.Right);
            int bottom = Math.Min(rect.Y + rect.Height, vs.Bottom);

            int width = right - left;
            int height = bottom - top;

            if (width <= 0 || height <= 0)
            {
                error = "Area kotak overlay berada di luar layar aktif.";
                return null;
            }

            try
            {
                Bitmap bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.CopyFromScreen(left, top, 0, 0, new Size(width, height), CopyPixelOperation.SourceCopy);
                }
                error = null;
                return bmp;
            }
            catch (Exception ex)
            {
                error = "Gagal menangkap layar: " + ex.Message;
                return null;
            }
        }

        /// <summary>
        /// Membuat ikon tray 16x16 bergaya bingkai lensa cyan secara terprogram.
        /// </summary>
        public static Icon CreateTrayIcon()
        {
            using (Bitmap bmp = new Bitmap(16, 16, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.FromArgb(225, 15, 23, 42));
                    using (Pen pen = new Pen(Color.FromArgb(255, 56, 189, 248), 2))
                    {
                        g.DrawRectangle(pen, 1, 1, 13, 13);
                    }
                    using (Brush b = new SolidBrush(Color.FromArgb(255, 56, 189, 248)))
                    {
                        g.FillRectangle(b, 7, 7, 2, 2);
                    }
                }
                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    return (Icon)Icon.FromHandle(hIcon).Clone();
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }
    }
}
