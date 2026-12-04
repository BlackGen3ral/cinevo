using System.Runtime.InteropServices;

namespace Cinevo;

public sealed partial class VlcEngine
{
    // Keep all delegates rooted for as long as LibVLC can invoke them.
    private Native.LockCallback? browserLock;
    private Native.DisplayCallback? display;
    private Native.FormatCallback? format;
    private Native.CleanupCallback? cleanup;

    internal void UseBrowserFrames(BrowserFrames frames)
    {
        browserLock = frames.Lock;
        display = frames.Display;
        format = frames.Setup;
        cleanup = frames.Cleanup;
        Native.libvlc_video_set_callbacks(player, browserLock, IntPtr.Zero, display, IntPtr.Zero);
        Native.libvlc_video_set_format_callbacks(player, format, cleanup);
    }

    private static partial class Native
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate void DisplayCallback(IntPtr opaque, IntPtr picture);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate uint FormatCallback(IntPtr opaque, IntPtr chroma, ref uint width, ref uint height, IntPtr pitches, IntPtr lines);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate void CleanupCallback(IntPtr opaque);

        [DllImport("libvlc", CallingConvention = CallingConvention.Cdecl)]
        internal static extern void libvlc_video_set_callbacks(IntPtr player, LockCallback locked, IntPtr unlocked, DisplayCallback display, IntPtr opaque);
        [DllImport("libvlc", CallingConvention = CallingConvention.Cdecl)]
        internal static extern void libvlc_video_set_format_callbacks(IntPtr player, FormatCallback setup, CleanupCallback cleanup);
    }
}
