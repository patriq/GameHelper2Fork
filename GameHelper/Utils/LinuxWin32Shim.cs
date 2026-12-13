namespace ClickableTransparentOverlay.Win32
{
    using System;
    using System.Collections.Concurrent;
    using System.Runtime.InteropServices;

    public enum VK
    {
        LBUTTON = 0x01,
        RBUTTON = 0x02,
        CANCEL = 0x03,
        MBUTTON = 0x04,
        BACK = 0x08,
        TAB = 0x09,
        CLEAR = 0x0C,
        RETURN = 0x0D,
        SHIFT = 0x10,
        CONTROL = 0x11,
        MENU = 0x12,
        PAUSE = 0x13,
        CAPITAL = 0x14,
        ESCAPE = 0x1B,
        SPACE = 0x20,
        PRIOR = 0x21,
        NEXT = 0x22,
        END = 0x23,
        HOME = 0x24,
        LEFT = 0x25,
        UP = 0x26,
        RIGHT = 0x27,
        DOWN = 0x28,
        DELETE = 0x2E,
        KEY_0 = 0x30,
        KEY_1 = 0x31,
        KEY_2 = 0x32,
        KEY_3 = 0x33,
        KEY_4 = 0x34,
        KEY_5 = 0x35,
        KEY_6 = 0x36,
        KEY_7 = 0x37,
        KEY_8 = 0x38,
        KEY_9 = 0x39,
        KEY_A = 0x41,
        KEY_B = 0x42,
        KEY_C = 0x43,
        KEY_D = 0x44,
        KEY_E = 0x45,
        KEY_F = 0x46,
        KEY_G = 0x47,
        KEY_H = 0x48,
        KEY_I = 0x49,
        KEY_J = 0x4A,
        KEY_K = 0x4B,
        KEY_L = 0x4C,
        KEY_M = 0x4D,
        KEY_N = 0x4E,
        KEY_O = 0x4F,
        KEY_P = 0x50,
        KEY_Q = 0x51,
        KEY_R = 0x52,
        KEY_S = 0x53,
        KEY_T = 0x54,
        KEY_U = 0x55,
        KEY_V = 0x56,
        KEY_W = 0x57,
        KEY_X = 0x58,
        KEY_Y = 0x59,
        KEY_Z = 0x5A,
        F1 = 0x70,
        F2 = 0x71,
        F3 = 0x72,
        F4 = 0x73,
        F5 = 0x74,
        F6 = 0x75,
        F7 = 0x76,
        F8 = 0x77,
        F9 = 0x78,
        F10 = 0x79,
        F11 = 0x7A,
        F12 = 0x7B
    }

    public static class User32
    {
        public static short GetAsyncKeyState(VK vKey)
        {
            return Utils.IsKeyPressed(vKey) ? (short)-32767 : (short)0;
        }

        public static short GetAsyncKeyState(int vKey)
        {
            return Utils.IsKeyPressed((VK)vKey) ? (short)-32767 : (short)0;
        }
    }

    public static class Utils
    {
        private static readonly ConcurrentDictionary<VK, DateTime> KeyCooldowns = new();
        private static IntPtr x11Display = IntPtr.Zero;
        private static readonly object displayLock = new();

        [DllImport("libX11.so.6")]
        private static extern IntPtr XOpenDisplay(string? displayName);

        [DllImport("libX11.so.6")]
        private static extern byte XKeysymToKeycode(IntPtr display, ulong keysym);

        [DllImport("libX11.so.6")]
        private static extern int XQueryKeymap(IntPtr display, [Out] byte[] keys);

        [DllImport("libX11.so.6")]
        private static extern IntPtr XDefaultRootWindow(IntPtr display);

        [DllImport("libX11.so.6")]
        private static extern int XQueryPointer(
            IntPtr display,
            IntPtr window,
            out IntPtr rootReturn,
            out IntPtr childReturn,
            out int rootXReturn,
            out int rootYReturn,
            out int winXReturn,
            out int winYReturn,
            out uint maskReturn);

        private static IntPtr GetDisplay()
        {
            if (x11Display == IntPtr.Zero)
            {
                lock (displayLock)
                {
                    if (x11Display == IntPtr.Zero)
                    {
                        x11Display = XOpenDisplay(null);
                    }
                }
            }
            return x11Display;
        }

        public static bool IsKeyPressedAndNotTimeout(VK key)
            => IsKeyPressedAndNotTimeout(key, 250);

        public static bool IsKeyPressedAndNotTimeout(VK key, int timeout)
        {
            if (IsKeyPressed(key))
            {
                var now = DateTime.UtcNow;
                if (!KeyCooldowns.TryGetValue(key, out var last) || (now - last).TotalMilliseconds > timeout)
                {
                    KeyCooldowns[key] = now;
                    return true;
                }
            }
            return false;
        }

        public static bool IsKeyPressed(VK key)
        {
            var dpy = GetDisplay();
            if (dpy == IntPtr.Zero)
            {
                return false;
            }

            // Mouse button checks via XQueryPointer
            if (key == VK.LBUTTON || key == VK.RBUTTON || key == VK.MBUTTON)
            {
                var root = XDefaultRootWindow(dpy);
                XQueryPointer(dpy, root, out _, out _, out _, out _, out _, out _, out uint mask);
                return key switch
                {
                    VK.LBUTTON => (mask & 0x0100) != 0, // Button1Mask
                    VK.MBUTTON => (mask & 0x0200) != 0, // Button2Mask
                    VK.RBUTTON => (mask & 0x0400) != 0, // Button3Mask
                    _ => false
                };
            }

            // Keyboard checks via XQueryKeymap
            ulong keysym = VkToKeysym(key);
            if (keysym == 0)
            {
                return false;
            }

            byte keycode = XKeysymToKeycode(dpy, keysym);
            if (keycode == 0)
            {
                return false;
            }

            byte[] keys = new byte[32];
            XQueryKeymap(dpy, keys);
            return (keys[keycode / 8] & (1 << (keycode % 8))) != 0;
        }

        private static ulong VkToKeysym(VK vk)
        {
            if (vk >= VK.F1 && vk <= VK.F12)
            {
                return 0xFFBE + (ulong)(vk - VK.F1); // XK_F1 to XK_F12
            }

            if (vk >= VK.KEY_0 && vk <= VK.KEY_9)
            {
                return 0x0030 + (ulong)(vk - VK.KEY_0); // '0' to '9'
            }

            if (vk >= VK.KEY_A && vk <= VK.KEY_Z)
            {
                return 0x0061 + (ulong)(vk - VK.KEY_A); // 'a' to 'z'
            }

            return vk switch
            {
                VK.BACK => 0xFF08,
                VK.TAB => 0xFF09,
                VK.RETURN => 0xFF0D,
                VK.ESCAPE => 0xFF1B,
                VK.SPACE => 0x0020,
                VK.PRIOR => 0xFF55, // Page Up
                VK.NEXT => 0xFF56,  // Page Down
                VK.END => 0xFF57,
                VK.HOME => 0xFF50,
                VK.LEFT => 0xFF51,
                VK.UP => 0xFF52,
                VK.RIGHT => 0xFF53,
                VK.DOWN => 0xFF54,
                VK.DELETE => 0xFFFF,
                VK.SHIFT => 0xFFE1,   // Shift_L
                VK.CONTROL => 0xFFE3, // Control_L
                VK.MENU => 0xFFE9,    // Alt_L
                _ => 0
            };
        }
    }
}
