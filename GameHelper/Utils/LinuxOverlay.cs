// Linux drop-in replacement for ClickableTransparentOverlay.
// Uses Silk.NET (SDL2) + OpenGL + ImGui.NET + X11 for transparent, click-through overlay on Linux / XWayland.

namespace ClickableTransparentOverlay
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Drawing;
    using System.IO;
    using System.Numerics;
    using System.Runtime.InteropServices;
    using System.Threading;
    using System.Threading.Tasks;
    using ImGuiNET;
    using Silk.NET.Input;
    using Silk.NET.Input.Sdl;
    using Silk.NET.Maths;
    using Silk.NET.OpenGL;
    using Silk.NET.OpenGL.Extensions.ImGui;
    using Silk.NET.SDL;
    using Silk.NET.Windowing;
    using Silk.NET.Windowing.Sdl;
    using SixLabors.ImageSharp;
    using SixLabors.ImageSharp.PixelFormats;

    public enum FontGlyphRangeType
    {
        English,
        ChineseSimplifiedCommon,
        ChineseFull,
        Japanese,
        Korean,
        Thai,
        Vietnamese,
        Cyrillic
    }

    public abstract class Overlay : IDisposable
    {
        private IWindow window;
        private GL gl = null!;
        private ImGuiController controller = null!;
        private readonly string title;
        private System.Drawing.Point position = new(0, 0);
        private System.Drawing.Size size = new(1920, 1080);
        private bool vsync = true;
        private readonly ConcurrentDictionary<string, uint> loadedTextures = new();
        private readonly ConcurrentDictionary<string, (int width, int height)> textureDimensions = new();

        private IntPtr x11Display = IntPtr.Zero;
        private IntPtr x11Window = IntPtr.Zero;
        private IntPtr x11Root = IntPtr.Zero;
        private bool isClickThrough = false;
        private bool isOverlayMapped = true;
        private bool hasKeyboardFocus = false;
        private int glThreadId = -1;
        private string? lastShapeKey = null;

        private sealed class PendingTextureUpload
        {
            public byte[] Pixels = Array.Empty<byte>();
            public int Width;
            public int Height;
            public TaskCompletionSource<uint> Tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private readonly ConcurrentQueue<PendingTextureUpload> pendingTextures = new();
        private static readonly List<XRectangle> FrameInteractiveRects = new();

        public static void RegisterInteractiveRect(Vector2 pos, Vector2 size)
        {
            if (size.X <= 0 || size.Y <= 0) return;
            FrameInteractiveRects.Add(new XRectangle
            {
                x = (short)Math.Clamp((int)Math.Floor(pos.X), short.MinValue, short.MaxValue),
                y = (short)Math.Clamp((int)Math.Floor(pos.Y), short.MinValue, short.MaxValue),
                width = (ushort)Math.Clamp((int)Math.Ceiling(size.X), 1, ushort.MaxValue),
                height = (ushort)Math.Clamp((int)Math.Ceiling(size.Y), 1, ushort.MaxValue),
            });
        }

        public IntPtr X11WindowHandle => this.x11Window;
        public Func<bool>? IsInteractivePredicate { get; set; }
        public Func<bool>? ShouldShowPredicate { get; set; }
        public Func<IntPtr>? TargetWindowHandleProvider { get; set; }

        #region X11 and GLX Native P/Invokes
        [DllImport("libc")]
        private static extern int setenv(string name, string value, int overwrite);

        [DllImport("libX11.so.6")]
        private static extern IntPtr XOpenDisplay(string? displayName);

        [DllImport("libX11.so.6")]
        private static extern int XCloseDisplay(IntPtr display);

        [DllImport("libX11.so.6")]
        private static extern int XDefaultScreen(IntPtr display);

        [DllImport("libX11.so.6")]
        private static extern int XFree(IntPtr data);

        [DllImport("libX11.so.6")]
        private static extern int XMatchVisualInfo(IntPtr display, int screen, int depth, int klass, out XVisualInfo vinfo);

        [DllImport("libX11.so.6")]
        private static extern int XGetWindowAttributes(IntPtr display, IntPtr window, out XWindowAttributes attrs);

        [DllImport("libX11.so.6")]
        private static extern int XMapRaised(IntPtr display, IntPtr window);

        [DllImport("libX11.so.6")]
        private static extern int XUnmapWindow(IntPtr display, IntPtr window);

        [DllImport("libX11.so.6")]
        private static extern int XSetInputFocus(IntPtr display, IntPtr focus, int revertTo, ulong time);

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

        [DllImport("libX11.so.6")]
        private static extern int XChangeWindowAttributes(IntPtr display, IntPtr window, ulong valuemask, ref XSetWindowAttributes attributes);

        [DllImport("libX11.so.6")]
        private static extern int XMoveResizeWindow(IntPtr display, IntPtr window, int x, int y, uint width, uint height);

        [DllImport("libX11.so.6")]
        private static extern int XMoveWindow(IntPtr display, IntPtr window, int x, int y);

        [DllImport("libX11.so.6")]
        private static extern int XResizeWindow(IntPtr display, IntPtr window, uint width, uint height);

        [DllImport("libX11.so.6")]
        private static extern int XRaiseWindow(IntPtr display, IntPtr window);

        [DllImport("libX11.so.6")]
        private static extern int XFlush(IntPtr display);

        [DllImport("libXext.so.6")]
        private static extern int XShapeCombineRectangles(IntPtr display, IntPtr window, int destKind, int xOff, int yOff, IntPtr rectangles, int n_rects, int op, int ordering);

        [DllImport("libXext.so.6")]
        private static extern int XShapeCombineMask(IntPtr display, IntPtr window, int destKind, int xOff, int yOff, IntPtr pixmap, int op);

        private const int ShapeInput = 2;
        private const int ShapeSet = 0;
        private const ulong CWOverrideRedirect = 0x0200;

        [StructLayout(LayoutKind.Sequential)]
        private struct XRectangle
        {
            public short x;
            public short y;
            public ushort width;
            public ushort height;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct XVisualInfo
        {
            public IntPtr visual;
            public ulong visualid;
            public int screen;
            public int depth;
            public int klass;
            public ulong red_mask, green_mask, blue_mask;
            public int colormap_size, bits_per_rgb;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct XSetWindowAttributes
        {
            public IntPtr background_pixmap;
            public ulong background_pixel;
            public IntPtr border_pixmap;
            public ulong border_pixel;
            public int bit_gravity, win_gravity, backing_store;
            public ulong backing_planes, backing_pixel;
            public int save_under;
            public long event_mask, do_not_propagate_mask;
            public int override_redirect;
            public IntPtr colormap;
            public IntPtr cursor;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct XWindowAttributes
        {
            public int x, y, width, height, border_width, depth;
            public IntPtr visual;
            public IntPtr root;
            public int c_class;
            public int bit_gravity, win_gravity, backing_store;
            public ulong backing_planes, backing_pixel;
            public int save_under;
            public IntPtr colormap;
            public int map_installed, map_state;
            public long all_event_masks, your_event_mask, do_not_propagate_mask;
            public int override_redirect;
            public IntPtr screen;
        }

        private static string? Find32BitArgbVisualId()
        {
            var dpy = XOpenDisplay(null);
            if (dpy == IntPtr.Zero) return null;
            int screen = XDefaultScreen(dpy);
            string? foundId = null;
            if (XMatchVisualInfo(dpy, screen, 32, 4 /* TrueColor */, out var vinfo) != 0)
            {
                foundId = $"0x{vinfo.visualid:x}";
            }
            XCloseDisplay(dpy);
            return foundId;
        }
        #endregion

        public Overlay(string windowTitle, bool dpiAware, int windowWidth = 1920, int windowHeight = 1080, int windowX = 0, int windowY = 0)
        {
            this.title = windowTitle;
            this.size = new System.Drawing.Size(windowWidth, windowHeight);
            this.position = new System.Drawing.Point(windowX, windowY);

            // Force X11 backend under XWayland / X11 for true overlay capabilities
            setenv("SDL_VIDEODRIVER", "x11", 1);
            Environment.SetEnvironmentVariable("SDL_VIDEODRIVER", "x11");

            SdlWindowing.RegisterPlatform();
            SdlInput.RegisterPlatform();

            // Find matching 32-bit ARGB visual and force EGL so SDL2 attaches a real alpha-composited visual
            string? visualId = Find32BitArgbVisualId();
            if (visualId != null)
            {
                Console.WriteLine($"[LinuxOverlay] Selected 32-bit ARGB VisualID: {visualId}");
                SdlProvider.SDL.Value.SetHint("SDL_VIDEO_X11_NET_WM_BYPASS_COMPOSITOR", "0");
                SdlProvider.SDL.Value.SetHint("SDL_VIDEO_X11_WINDOW_VISUALID", visualId);
                SdlProvider.SDL.Value.SetHint("SDL_VIDEO_X11_FORCE_EGL", "1");
            }

            var options = WindowOptions.Default;
            options.Title = this.title;
            options.Position = new Vector2D<int>(this.position.X, this.position.Y);
            options.Size = new Vector2D<int>(this.size.Width, this.size.Height);
            options.PreferredBitDepth = new Vector4D<int>(8, 8, 8, 8);
            options.TransparentFramebuffer = true;
            options.WindowBorder = WindowBorder.Hidden;
            options.TopMost = true;
            options.IsVisible = false; // Keep unmapped until override_redirect is applied in OnLoad
            options.VSync = this.vsync;

            this.window = Silk.NET.Windowing.Window.Create(options);
            this.window.Load += this.OnLoad;
            this.window.Render += this.OnRenderFrame;
            this.window.Closing += this.OnClose;
        }

        public System.Drawing.Point Position
        {
            get => this.position;
            set
            {
                this.position = value;
                if (this.x11Display != IntPtr.Zero && this.x11Window != IntPtr.Zero)
                {
                    try
                    {
                        XMoveWindow(this.x11Display, this.x11Window, value.X, value.Y);
                        XFlush(this.x11Display);
                    }
                    catch { }
                }
            }
        }

        public System.Drawing.Size Size
        {
            get => this.size;
            set
            {
                if (value.Width <= 0 || value.Height <= 0) return;
                this.size = value;
                if (this.x11Display != IntPtr.Zero && this.x11Window != IntPtr.Zero)
                {
                    try
                    {
                        XResizeWindow(this.x11Display, this.x11Window, (uint)value.Width, (uint)value.Height);
                        XFlush(this.x11Display);
                    }
                    catch { }
                }
            }
        }

        public int FPSLimit { get; set; }

        public bool VSync
        {
            get => this.vsync;
            set
            {
                this.vsync = value;
                if (this.window != null)
                {
                    this.window.VSync = value;
                }
            }
        }

        public void SetClickThrough(bool clickThrough)
        {
            if (this.x11Display == IntPtr.Zero || this.x11Window == IntPtr.Zero)
            {
                return;
            }

            if (this.isClickThrough == clickThrough)
            {
                return;
            }

            this.isClickThrough = clickThrough;
            try
            {
                if (clickThrough)
                {
                    // Empty rectangle list: mouse clicks pass straight through to Path of Exile
                    XShapeCombineRectangles(this.x11Display, this.x11Window, ShapeInput, 0, 0, IntPtr.Zero, 0, ShapeSet, 0);
                }
                else
                {
                    // Default shape mask: window accepts mouse clicks for ImGui UI interaction
                    XShapeCombineMask(this.x11Display, this.x11Window, ShapeInput, 0, 0, IntPtr.Zero, ShapeSet);
                }
                XFlush(this.x11Display);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[LinuxOverlay] SetClickThrough error: {ex.Message}");
            }
        }

        public void SetOverlayVisible(bool visible)
        {
            if (this.x11Display == IntPtr.Zero || this.x11Window == IntPtr.Zero)
            {
                return;
            }

            if (this.isOverlayMapped == visible)
            {
                return;
            }

            this.isOverlayMapped = visible;
            try
            {
                if (visible)
                {
                    XMapRaised(this.x11Display, this.x11Window);
                }
                else
                {
                    this.hasKeyboardFocus = false;
                    XUnmapWindow(this.x11Display, this.x11Window);
                }
                XFlush(this.x11Display);
            }
            catch { }
        }

        public virtual Task Run()
        {
            this.window.Run();
            return Task.CompletedTask;
        }

        public void Close()
        {
            this.window?.Close();
        }

        public virtual void Dispose()
        {
            this.Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (disposing)
            {
                try
                {
                    this.window?.Dispose();
                }
                catch { }
            }
        }

        protected virtual Task PostInitialized() => Task.CompletedTask;

        protected abstract void Render();

        public void ReplaceFont(string fontPathName, int fontSize, ushort[] glyphRange)
        {
            // Handled when needed by ImGuiController or fallback to default
        }

        public void ReplaceFont(string fontPathName, int fontSize, FontGlyphRangeType fontLanguage)
        {
            // Handled when needed by ImGuiController or fallback to default
        }

        public void ReplaceFont(Action<IntPtr> config)
        {
            // Handled when needed by ImGuiController or fallback to default
        }

        public bool AddOrGetImagePointer(string pathname, bool flip, out IntPtr handle, out int width, out int height)
        {
            if (this.loadedTextures.TryGetValue(pathname, out var texId))
            {
                handle = new IntPtr(texId);
                var dims = this.textureDimensions[pathname];
                width = dims.width;
                height = dims.height;
                return true;
            }

            if (!File.Exists(pathname))
            {
                handle = IntPtr.Zero;
                width = 0;
                height = 0;
                return false;
            }

            try
            {
                using var image = SixLabors.ImageSharp.Image.Load<Rgba32>(pathname);
                width = image.Width;
                height = image.Height;
                texId = this.CreateTextureFromImage(image);
                this.loadedTextures[pathname] = texId;
                this.textureDimensions[pathname] = (width, height);
                handle = new IntPtr(texId);
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[LinuxOverlay] Failed to load texture '{pathname}': {ex}");
                handle = IntPtr.Zero;
                width = 0;
                height = 0;
                return false;
            }
        }

        public bool AddOrGetImagePointer(string key, SixLabors.ImageSharp.Image<Rgba32> image, bool flip, out IntPtr handle)
        {
            if (this.loadedTextures.TryGetValue(key, out var texId))
            {
                handle = new IntPtr(texId);
                return true;
            }

            try
            {
                texId = this.CreateTextureFromImage(image);
                this.loadedTextures[key] = texId;
                this.textureDimensions[key] = (image.Width, image.Height);
                handle = new IntPtr(texId);
                return true;
            }
            catch
            {
                handle = IntPtr.Zero;
                return false;
            }
        }

        public bool RemoveImage(string pathname)
        {
            if (this.loadedTextures.TryRemove(pathname, out var texId))
            {
                this.textureDimensions.TryRemove(pathname, out _);
                if (this.gl != null)
                {
                    this.gl.DeleteTexture(texId);
                }
                return true;
            }
            return false;
        }

        private uint CreateTextureFromImage(SixLabors.ImageSharp.Image<Rgba32> image)
        {
            var pixels = new byte[image.Width * image.Height * 4];
            image.CopyPixelDataTo(pixels);

            if (Environment.CurrentManagedThreadId == this.glThreadId && this.gl != null)
            {
                return this.UploadTextureOnGlThread(pixels, image.Width, image.Height);
            }

            var job = new PendingTextureUpload
            {
                Pixels = pixels,
                Width = image.Width,
                Height = image.Height
            };
            this.pendingTextures.Enqueue(job);
            return job.Tcs.Task.Wait(5000) ? job.Tcs.Task.Result : 0;
        }

        private unsafe uint UploadTextureOnGlThread(byte[] pixels, int width, int height)
        {
            if (this.gl == null) return 0;
            uint texId = 0;
            this.gl.GenTextures(1, &texId);
            this.gl.BindTexture(TextureTarget.Texture2D, texId);

            this.gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)GLEnum.Linear);
            this.gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)GLEnum.Linear);
            this.gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)GLEnum.ClampToEdge);
            this.gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)GLEnum.ClampToEdge);

            fixed (byte* p = pixels)
            {
                this.gl.TexImage2D(
                    TextureTarget.Texture2D,
                    0,
                    InternalFormat.Rgba,
                    (uint)width,
                    (uint)height,
                    0,
                    Silk.NET.OpenGL.PixelFormat.Rgba,
                    Silk.NET.OpenGL.PixelType.UnsignedByte,
                    p);
            }

            this.gl.BindTexture(TextureTarget.Texture2D, 0);
            return texId;
        }

        private unsafe void ApplyInteractiveShape()
        {
            if (this.x11Display == IntPtr.Zero || this.x11Window == IntPtr.Zero) return;

            bool wantsKeyboard = this.isOverlayMapped && ImGui.GetIO().WantTextInput;
            if (wantsKeyboard != this.hasKeyboardFocus)
            {
                this.hasKeyboardFocus = wantsKeyboard;
                if (wantsKeyboard)
                {
                    XSetInputFocus(this.x11Display, this.x11Window, 2 /* RevertToParent */, 0 /* CurrentTime */);
                    XFlush(this.x11Display);
                }
                else
                {
                    IntPtr targetWin = this.TargetWindowHandleProvider?.Invoke() ?? IntPtr.Zero;
                    if (targetWin != IntPtr.Zero)
                    {
                        XSetInputFocus(this.x11Display, targetWin, 2 /* RevertToParent */, 0 /* CurrentTime */);
                        XFlush(this.x11Display);
                    }
                }
            }

            bool hasPopup = ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopupId);
            bool isDragging = ImGui.IsMouseDown(ImGuiMouseButton.Left) && ImGui.IsAnyItemActive();

            if (hasPopup || isDragging)
            {
                if (this.lastShapeKey != "FULL")
                {
                    this.lastShapeKey = "FULL";
                    XShapeCombineMask(this.x11Display, this.x11Window, ShapeInput, 0, 0, IntPtr.Zero, ShapeSet);
                    XFlush(this.x11Display);
                }
                return;
            }

            if (FrameInteractiveRects.Count == 0)
            {
                if (this.lastShapeKey != "EMPTY")
                {
                    this.lastShapeKey = "EMPTY";
                    XShapeCombineRectangles(this.x11Display, this.x11Window, ShapeInput, 0, 0, IntPtr.Zero, 0, ShapeSet, 0);
                    XFlush(this.x11Display);
                }
                return;
            }

            // Build deterministic key to avoid redundant X11 Shape calls every frame
            var keyBuilder = new System.Text.StringBuilder();
            foreach (var r in FrameInteractiveRects)
            {
                keyBuilder.Append(r.x).Append(',').Append(r.y).Append(',').Append(r.width).Append(',').Append(r.height).Append(';');
            }
            string key = keyBuilder.ToString();
            if (key == this.lastShapeKey) return;

            this.lastShapeKey = key;
            var arr = FrameInteractiveRects.ToArray();
            fixed (XRectangle* pRects = arr)
            {
                XShapeCombineRectangles(this.x11Display, this.x11Window, ShapeInput, 0, 0, (IntPtr)pRects, arr.Length, ShapeSet, 0);
            }
            XFlush(this.x11Display);
        }

        private void OnLoad()
        {
            this.glThreadId = Environment.CurrentManagedThreadId;
            this.gl = this.window.CreateOpenGL();
            var input = this.window.CreateInput();
            this.controller = new ImGuiController(this.gl, this.window, input);

            this.gl.Enable(EnableCap.Blend);
            this.gl.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);

            // Configure X11 window for overlay behavior BEFORE mapping
            if (this.window.Native?.X11 != null)
            {
                this.x11Display = this.window.Native.X11.Value.Display;
                this.x11Window = (IntPtr)this.window.Native.X11.Value.Window;
                this.x11Root = XDefaultRootWindow(this.x11Display);

                // Set override_redirect before mapping so KWin never manages/decorates/constrains it
                var attrs = new XSetWindowAttributes { override_redirect = 1 };
                XChangeWindowAttributes(this.x11Display, this.x11Window, CWOverrideRedirect, ref attrs);

                // Move and resize to target monitor, then map raised
                XMoveResizeWindow(this.x11Display, this.x11Window, this.position.X, this.position.Y, (uint)this.size.Width, (uint)this.size.Height);
                this.window.IsVisible = true;
                XMapRaised(this.x11Display, this.x11Window);
                XFlush(this.x11Display);

                XGetWindowAttributes(this.x11Display, this.x11Window, out var winAttrs);
                Console.WriteLine($"[LinuxOverlay] Configured X11 Window 0x{this.x11Window.ToInt64():x} (Depth: {winAttrs.depth}) at ({this.position.X}, {this.position.Y}, {this.size.Width}x{this.size.Height})");
            }
            else
            {
                this.window.IsVisible = true;
            }

            // Run PostInitialized on background task so OnRenderFrame can service GL texture uploads on glThreadId
            Task.Run(this.PostInitialized);
        }

        private void OnRenderFrame(double delta)
        {
            // Upload any textures requested from background plugin initialization threads
            while (this.pendingTextures.TryDequeue(out var job))
            {
                job.Tcs.TrySetResult(this.UploadTextureOnGlThread(job.Pixels, job.Width, job.Height));
            }

            if (this.ShouldShowPredicate != null)
            {
                this.SetOverlayVisible(this.ShouldShowPredicate());
            }

            var fb = this.window.FramebufferSize;
            if (fb.X > 0 && fb.Y > 0)
            {
                this.gl.Viewport(0, 0, (uint)fb.X, (uint)fb.Y);
            }

            this.controller.Update((float)delta);

            this.gl.ClearColor(0f, 0f, 0f, 0f);
            this.gl.Clear(ClearBufferMask.ColorBufferBit);

            FrameInteractiveRects.Clear();
            this.Render();

            this.controller.Render();

            if (this.isOverlayMapped)
            {
                this.ApplyInteractiveShape();
            }
        }

        private void OnClose()
        {
            foreach (var kv in this.loadedTextures)
            {
                this.gl?.DeleteTexture(kv.Value);
            }
            this.loadedTextures.Clear();
            this.controller?.Dispose();
            this.gl?.Dispose();
        }
    }
}
