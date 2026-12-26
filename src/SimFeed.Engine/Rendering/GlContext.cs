using System.Runtime.InteropServices;
using Silk.NET.OpenGL;
using Silk.NET.Windowing;

namespace SimFeed.Engine.Rendering;

/// <summary>
/// An OpenGL 4.5 context without a visible window. Windows uses a hidden window. Linux uses EGL, which needs no
/// desktop and no X server, so it also works on a bare server.
/// </summary>
public abstract partial class GlContext : IDisposable
{
    public abstract GL Gl { get; }
    public abstract void Dispose();

    /// <summary>Whether the processor does the drawing, because there is no graphics card. These are the names of Mesa's and Windows' own renderers.</summary>
    public bool IsSoftware => (Gl.GetStringS(StringName.Renderer) ?? "") is var name &&
        new[] { "llvmpipe", "softpipe", "swrast", "SwiftShader", "GDI Generic", "Basic Render" }.Any(s => name.Contains(s, StringComparison.OrdinalIgnoreCase));

    public static GlContext Create() => OperatingSystem.IsLinux() ? new EglContext() : new WindowContext();

    sealed class WindowContext : GlContext
    {
        readonly IWindow _window;
        public override GL Gl { get; }

        public WindowContext()
        {
            var o = WindowOptions.Default;
            o.IsVisible = false;
            o.Size = new(64, 64);
            o.VSync = false;
            o.API = new(ContextAPI.OpenGL, ContextProfile.Core, ContextFlags.Default, new(4, 5));
            _window = Window.Create(o);
            _window.Initialize();
            Gl = GL.GetApi(_window);
        }

        public override void Dispose() => _window.Dispose();
    }

    sealed partial class EglContext : GlContext
    {
        const string Lib = "libEGL.so.1";
        const int None = 0x3038, SurfaceType = 0x3033, PbufferBit = 1, RenderableType = 0x3040, OpenGlBit = 8, 
            OpenGlApi = 0x30A2;
        const int MajorVersion = 0x3098, MinorVersion = 0x30FB, ProfileMask = 0x30FD, CoreProfile = 1;
        const int PlatformDevice = 0x313F, PlatformSurfaceless = 0x31DD;

        [LibraryImport(Lib)] private static partial nint eglGetProcAddress([MarshalAs(UnmanagedType.LPStr)] string name);
        [LibraryImport(Lib)] private static partial nint eglGetDisplay(nint native);
        [LibraryImport(Lib)] private static partial uint eglInitialize(nint display, out int major, out int minor);
        [LibraryImport(Lib)] private static partial uint eglBindAPI(int api);
        [LibraryImport(Lib)] private static partial uint eglChooseConfig(nint display, int[] attributes, out nint config, int size, out int count);
        [LibraryImport(Lib)] private static partial nint eglCreateContext(nint display, nint config, nint share, int[] attributes);
        [LibraryImport(Lib)] private static partial uint eglMakeCurrent(nint display, nint draw, nint read, nint context);
        [LibraryImport(Lib)] private static partial uint eglDestroyContext(nint display, nint context);
        [LibraryImport(Lib)] private static partial uint eglTerminate(nint display);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate uint QueryDevices(int max, [Out] nint[]? devices, out int count);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate nint GetPlatformDisplay(int platform, nint native, nint attributes);

        nint _display, _context;
        public override GL Gl { get; }

        public EglContext()
        {
            var tried = Displays().Any(TryDisplay);
            if (!tried) throw new InvalidOperationException("No OpenGL 4.5 device was found through EGL. Install the graphics driver, or Mesa for software rendering (libegl1 and libgl1-mesa-dri).");
            Gl = GL.GetApi(eglGetProcAddress);
        }

        static IEnumerable<nint> Displays()
        {
            var platform = eglGetProcAddress("eglGetPlatformDisplayEXT");
            if (platform != 0)
            {
                var get = Marshal.GetDelegateForFunctionPointer<GetPlatformDisplay>(platform);
                var query = eglGetProcAddress("eglQueryDevicesEXT");
                if (query != 0)
                {
                    var devices = new nint[16];
                    // Graphics cards come first in this list, and software rendering last.
                    if (Marshal.GetDelegateForFunctionPointer<QueryDevices>(query)(devices.Length, devices, out var count) != 0)
                        for (var i = 0; i < count; i++) yield return get(PlatformDevice, devices[i], 0);
                }
                yield return get(PlatformSurfaceless, 0, 0);
            }
            yield return eglGetDisplay(0);
        }

        bool TryDisplay(nint display)
        {
            if (display == 0 || eglInitialize(display, out _, out _) == 0) return false;
            if (eglBindAPI(OpenGlApi) != 0 &&
                eglChooseConfig(display, [SurfaceType, PbufferBit, RenderableType, OpenGlBit, None], out var config, 1, out var count) != 0)
            {
                if (count == 0) config = 0;   // EGL_NO_CONFIG_KHR, for drivers without any surface type
                var context = eglCreateContext(display, config, 0, [MajorVersion, 4, MinorVersion, 5, ProfileMask, CoreProfile, None]);
                if (context != 0 && eglMakeCurrent(display, 0, 0, context) != 0)
                {
                    (_display, _context) = (display, context);
                    return true;
                }
                if (context != 0) eglDestroyContext(display, context);
            }
            eglTerminate(display);
            return false;
        }

        public override void Dispose()
        {
            eglMakeCurrent(_display, 0, 0, 0);
            eglDestroyContext(_display, _context);
            eglTerminate(_display);
        }
    }
}
