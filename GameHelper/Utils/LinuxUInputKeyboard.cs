namespace GameHelper.Utils
{
    using System;
    using System.Runtime.InteropServices;
    using System.Threading;

    public static class LinuxUInputKeyboard
    {
        private const int O_WRONLY = 0x0001;
        private const int O_NONBLOCK = 0x0004;
        private const uint UI_SET_EVBIT = 0x40045564;
        private const uint UI_SET_KEYBIT = 0x40045565;
        private const uint UI_DEV_SETUP = 0x405c5503;
        private const uint UI_DEV_CREATE = 0x5501;
        private const uint UI_DEV_DESTROY = 0x5502;

        private const ushort EV_KEY = 0x01;
        private const ushort EV_SYN = 0x00;

        [StructLayout(LayoutKind.Sequential)]
        private struct InputId
        {
            public ushort Bustype;
            public ushort Vendor;
            public ushort Product;
            public ushort Version;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        private struct UInputSetup
        {
            public InputId Id;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
            public string Name;
            public uint FfEffectsMax;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TimeVal
        {
            public IntPtr Seconds;
            public IntPtr Microseconds;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct InputEvent
        {
            public TimeVal Time;
            public ushort Type;
            public ushort Code;
            public int Value;
        }

        [DllImport("libc", SetLastError = true)]
        private static extern int open(string pathname, int flags);

        [DllImport("libc", SetLastError = true)]
        private static extern int close(int fd);

        [DllImport("libc", SetLastError = true)]
        private static extern int ioctl(int fd, uint request, int arg);

        [DllImport("libc", SetLastError = true)]
        private static extern int ioctl(int fd, uint request, ref UInputSetup setup);

        [DllImport("libc", SetLastError = true)]
        private static extern int ioctl(int fd, uint request);

        [DllImport("libc", SetLastError = true)]
        private static extern IntPtr write(int fd, ref InputEvent ev, IntPtr count);

        private static int uinputFd = -1;
        private static readonly object syncLock = new();

        static LinuxUInputKeyboard()
        {
            Init();
            AppDomain.CurrentDomain.ProcessExit += (_, _) => Shutdown();
        }

        private static void Init()
        {
            try
            {
                uinputFd = open("/dev/uinput", O_WRONLY | O_NONBLOCK);
                if (uinputFd < 0)
                {
                    Console.Error.WriteLine("[LinuxUInputKeyboard] Failed to open /dev/uinput (errno=" +
                        $"{Marshal.GetLastPInvokeError()}). Key simulation disabled; check udev permissions.");
                    return;
                }

                ioctl(uinputFd, UI_SET_EVBIT, EV_KEY);
                for (int key = 1; key <= 255; key++)
                {
                    ioctl(uinputFd, UI_SET_KEYBIT, key);
                }

                var setup = new UInputSetup
                {
                    Id = new InputId { Bustype = 0x03, Vendor = 0x1209, Product = 0x1f1a, Version = 1 },
                    Name = "GameHelper-VirtualKeyboard"
                };

                ioctl(uinputFd, UI_DEV_SETUP, ref setup);
                ioctl(uinputFd, UI_DEV_CREATE);
            }
            catch
            {
                uinputFd = -1;
            }
        }

        public static void KeyPress(ushort keyCode)
        {
            if (uinputFd < 0) return;

            lock (syncLock)
            {
                Emit(EV_KEY, keyCode, 1);
                Emit(EV_SYN, 0, 0);
                Thread.Sleep(30);
                Emit(EV_KEY, keyCode, 0);
                Emit(EV_SYN, 0, 0);
            }
        }

        private static void Shutdown()
        {
            lock (syncLock)
            {
                if (uinputFd >= 0)
                {
                    ioctl(uinputFd, UI_DEV_DESTROY);
                    close(uinputFd);
                    uinputFd = -1;
                }
            }
        }

        private static void Emit(ushort type, ushort code, int val)
        {
            var ev = new InputEvent
            {
                Type = type,
                Code = code,
                Value = val
            };
            var size = new IntPtr(Marshal.SizeOf<InputEvent>());
            write(uinputFd, ref ev, size);
        }
    }
}
