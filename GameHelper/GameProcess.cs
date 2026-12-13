// <copyright file="GameProcess.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace GameHelper
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Drawing;
    using System.IO;
    using System.Runtime.InteropServices;
    using System.Text;
    using Coroutine;
    using CoroutineEvents;
    using Utils;

    /// <summary>
    ///     Linux implementation of GameProcess.
    ///     Finds Path of Exile 2 through /proc and manages memory handles and X11 window bounds.
    /// </summary>
    public class GameProcess
    {
        private int pid = 0;
        private IntPtr baseAddress = IntPtr.Zero;
        private int imageSize = 0;
        private string exeName = string.Empty;

        private IntPtr x11Display = IntPtr.Zero;
        private IntPtr x11Root = IntPtr.Zero;
        private IntPtr atomNetActiveWindow = IntPtr.Zero;
        private IntPtr atomNetWmName = IntPtr.Zero;
        private IntPtr atomUtf8String = IntPtr.Zero;
        private IntPtr poeX11Window = IntPtr.Zero;

        [DllImport("libX11.so.6")]
        private static extern IntPtr XOpenDisplay(string? displayName);

        [DllImport("libX11.so.6")]
        private static extern IntPtr XDefaultRootWindow(IntPtr display);

        [DllImport("libX11.so.6")]
        private static extern IntPtr XInternAtom(IntPtr display, string atomName, bool onlyIfExists);

        [DllImport("libX11.so.6")]
        private static extern int XGetWindowProperty(
            IntPtr display, IntPtr window, IntPtr property, long offset, long length,
            bool delete, IntPtr reqType, out IntPtr actualType, out int actualFormat,
            out ulong nitems, out ulong bytesAfter, out IntPtr prop);

        [DllImport("libX11.so.6")]
        private static extern int XFree(IntPtr data);

        [DllImport("libX11.so.6")]
        private static extern int XGetInputFocus(IntPtr display, out IntPtr focusReturn, out int revertToReturn);

        [DllImport("libX11.so.6")]
        private static extern int XQueryTree(
            IntPtr display, IntPtr window, out IntPtr rootReturn, out IntPtr parentReturn,
            out IntPtr childrenReturn, out uint nchildrenReturn);

        [DllImport("libX11.so.6")]
        private static extern int XGetGeometry(
            IntPtr display, IntPtr drawable, out IntPtr rootReturn,
            out int xReturn, out int yReturn, out uint widthReturn, out uint heightReturn,
            out uint borderWidthReturn, out uint depthReturn);

        [DllImport("libX11.so.6")]
        private static extern int XTranslateCoordinates(
            IntPtr display, IntPtr srcWin, IntPtr destWin, int srcX, int srcY,
            out int destXReturn, out int destYReturn, out IntPtr childReturn);

        /// <summary>
        ///     Initializes a new instance of the <see cref="GameProcess" /> class.
        /// </summary>
        internal GameProcess()
        {
            CoroutineHandler.Start(this.FindAndOpen());
            CoroutineHandler.Start(this.FindStaticAddresses());
        }

        /// <summary>
        ///     Gets the Pid of the game or zero in case game isn't running.
        /// </summary>
        public uint Pid => (uint)this.pid;

        /// <summary>
        ///     Gets the X11 window handle for Path of Exile.
        /// </summary>
        public IntPtr PoeX11Window => this.poeX11Window;

        /// <summary>
        ///     Gets a value indicating whether the game is foreground or not.
        /// </summary>
        public bool Foreground { get; private set; } = true;

        /// <summary>
        ///     Gets the game size and position with respect to the monitor screen.
        /// </summary>
        public Rectangle WindowArea { get; private set; } = Rectangle.Empty;

        /// <summary>
        ///     Gets the Base Address of the game.
        /// </summary>
        internal IntPtr Address => this.baseAddress;

        /// <summary>
        ///     Gets the PE image size of the game module.
        /// </summary>
        internal int ImageSize => this.imageSize;

        /// <summary>
        ///     Gets the static addresses (along with their names) found in the GameProcess.
        /// </summary>
        internal Dictionary<string, IntPtr> StaticAddresses { get; } = new();

        /// <summary>
        ///     Gets the event which is triggered when GameProcess has found all static offset patterns.
        /// </summary>
        internal Event OnStaticAddressFound { get; } = new();

        /// <summary>
        ///     Gets the game diagnostics information.
        /// </summary>
        internal Process? Information { get; private set; }

        /// <summary>
        ///     Gets the game handle.
        /// </summary>
        internal SafeMemoryHandle Handle { get; private set; } = null!;

        /// <summary>
        ///     Closes the handle for the game and releases all the resources.
        /// </summary>
        internal void Close(bool monitorForNewGame = true)
        {
            this.pid = 0;
            this.baseAddress = IntPtr.Zero;
            this.imageSize = 0;
            this.poeX11Window = IntPtr.Zero;
            this.WindowArea = Rectangle.Empty;
            this.Foreground = false;
            this.Handle?.Dispose();
            this.Information?.Dispose();
            this.Information = null;
            CoroutineHandler.RaiseEvent(GameHelperEvents.OnClose);
            if (monitorForNewGame)
            {
                CoroutineHandler.Start(this.FindAndOpen());
            }
        }

        private void EnsureX11()
        {
            if (this.x11Display == IntPtr.Zero)
            {
                this.x11Display = XOpenDisplay(null);
                if (this.x11Display != IntPtr.Zero)
                {
                    this.x11Root = XDefaultRootWindow(this.x11Display);
                    this.atomNetActiveWindow = XInternAtom(this.x11Display, "_NET_ACTIVE_WINDOW", false);
                    this.atomNetWmName = XInternAtom(this.x11Display, "_NET_WM_NAME", false);
                    this.atomUtf8String = XInternAtom(this.x11Display, "UTF8_STRING", false);
                }
            }
        }

        private string GetWindowTitle(IntPtr win)
        {
            if (win == IntPtr.Zero)
            {
                return string.Empty;
            }

            if (XGetWindowProperty(this.x11Display, win, this.atomNetWmName, 0, 1024, false, this.atomUtf8String,
                out _, out _, out ulong nitems, out _, out IntPtr prop) == 0 && prop != IntPtr.Zero)
            {
                try
                {
                    if (nitems > 0)
                    {
                        byte[] bytes = new byte[(int)nitems];
                        Marshal.Copy(prop, bytes, 0, (int)nitems);
                        return Encoding.UTF8.GetString(bytes);
                    }
                }
                finally
                {
                    XFree(prop);
                }
            }

            return string.Empty;
        }

        private static bool IsPoEWindowTitle(string title)
        {
            return string.Equals(title, "Path of Exile 2", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(title, "Path of Exile", StringComparison.OrdinalIgnoreCase);
        }

        private IntPtr GetActiveWindow()
        {
            if (XGetWindowProperty(this.x11Display, this.x11Root, this.atomNetActiveWindow, 0, 1, false, (IntPtr)33 /* XA_WINDOW */,
                out _, out _, out ulong nitems, out _, out IntPtr prop) == 0 && prop != IntPtr.Zero)
            {
                try
                {
                    if (nitems > 0)
                    {
                        return Marshal.ReadIntPtr(prop);
                    }
                }
                finally
                {
                    XFree(prop);
                }
            }

            return IntPtr.Zero;
        }

        private IntPtr FindPoEWindow(IntPtr root)
        {
            if (IsPoEWindowTitle(this.GetWindowTitle(root)))
            {
                return root;
            }

            if (XQueryTree(this.x11Display, root, out _, out _, out IntPtr childrenPtr, out uint nchildren) != 0 && childrenPtr != IntPtr.Zero)
            {
                try
                {
                    for (int i = 0; i < (int)nchildren; i++)
                    {
                        IntPtr child = Marshal.ReadIntPtr(childrenPtr, i * IntPtr.Size);
                        IntPtr found = this.FindPoEWindow(child);
                        if (found != IntPtr.Zero)
                        {
                            return found;
                        }
                    }
                }
                finally
                {
                    XFree(childrenPtr);
                }
            }

            return IntPtr.Zero;
        }

        private IEnumerator<Wait> FindAndOpen()
        {
            while (true)
            {
                yield return new Wait(2d);
                var found = LinuxProcessFinder.FindPoEProcess();
                if (found != null)
                {
                    var (p, b, s, name) = found.Value;
                    this.pid = p;
                    this.baseAddress = b;
                    this.imageSize = s;
                    this.exeName = name;

                    if (this.Open())
                    {
                        break;
                    }
                }
            }
        }

        private IEnumerator<Wait> Monitor()
        {
            while (true)
            {
                if (this.pid <= 0 || !Directory.Exists($"/proc/{this.pid}"))
                {
                    this.Close();
                    break;
                }

                this.EnsureX11();
                bool isForeground = false;
                Rectangle area = this.WindowArea;

                if (this.x11Display != IntPtr.Zero)
                {
                    IntPtr activeWin = this.GetActiveWindow();
                    if (activeWin != IntPtr.Zero && IsPoEWindowTitle(this.GetWindowTitle(activeWin)))
                    {
                        this.poeX11Window = activeWin;
                        isForeground = true;
                    }
                    else if (this.poeX11Window != IntPtr.Zero && activeWin == this.poeX11Window)
                    {
                        isForeground = true;
                    }
                    else
                    {
                        XGetInputFocus(this.x11Display, out IntPtr focusWin, out _);
                        if (Core.Overlay != null && Core.Overlay.X11WindowHandle != IntPtr.Zero && focusWin == Core.Overlay.X11WindowHandle)
                        {
                            isForeground = true;
                        }
                    }

                    if (this.poeX11Window == IntPtr.Zero)
                    {
                        this.poeX11Window = this.FindPoEWindow(this.x11Root);
                    }

                    if (this.poeX11Window != IntPtr.Zero)
                    {
                        if (XGetGeometry(this.x11Display, this.poeX11Window, out _, out _, out _, out uint w, out uint h, out _, out _) != 0 && w > 0 && h > 0)
                        {
                            XTranslateCoordinates(this.x11Display, this.poeX11Window, this.x11Root, 0, 0, out int x, out int y, out _);
                            area = new Rectangle(x, y, (int)w, (int)h);
                        }
                        else
                        {
                            this.poeX11Window = IntPtr.Zero;
                        }
                    }
                }

                if (area != this.WindowArea && area.Size != Size.Empty)
                {
                    this.WindowArea = area;
                    CoroutineHandler.RaiseEvent(GameHelperEvents.OnMoved);
                }

                if (isForeground != this.Foreground)
                {
                    this.Foreground = isForeground;
                    CoroutineHandler.RaiseEvent(GameHelperEvents.OnForegroundChanged);
                }

                yield return new Wait(0.25d);
            }
        }

        private IEnumerator<Wait> FindStaticAddresses()
        {
            while (true)
            {
                yield return new Wait(GameHelperEvents.OnOpened);
                var baseAddr = this.Address;
                if (baseAddr == IntPtr.Zero || this.imageSize <= 0)
                {
                    continue;
                }

                Console.WriteLine($"[GameProcess] Searching patterns in {this.exeName} (Base: 0x{baseAddr.ToInt64():X}, Size: 0x{this.imageSize:X})...");
                var patternsInfo = PatternFinder.Find(this.Handle, baseAddr, this.imageSize);
                foreach (var patternInfo in patternsInfo)
                {
                    var offsetDataValue = this.Handle.ReadMemory<int>(baseAddr + patternInfo.Value);
                    var address = baseAddr + patternInfo.Value + offsetDataValue + 0x04;
                    this.StaticAddresses[patternInfo.Key] = address;
                    Console.WriteLine($"[GameProcess] Pattern '{patternInfo.Key}' -> 0x{address.ToInt64():X}");
                }

                CoroutineHandler.RaiseEvent(this.OnStaticAddressFound);
            }
        }

        private bool Open()
        {
            this.Handle?.Dispose();
            this.Handle = new SafeMemoryHandle(this.pid);
            if (this.Handle.IsInvalid)
            {
                return false;
            }

            try
            {
                this.Information = Process.GetProcessById(this.pid);
            }
            catch
            {
                this.Information = null;
            }

            Console.WriteLine($"[GameProcess] Successfully opened PoE Process PID {this.pid} ({this.exeName})");
            Core.CoroutinesRegistrar.Add(CoroutineHandler.Start(
                this.Monitor(), "[GameProcess] Monitoring Game Process"));
            CoroutineHandler.RaiseEvent(GameHelperEvents.OnOpened);
            return true;
        }
    }
}
