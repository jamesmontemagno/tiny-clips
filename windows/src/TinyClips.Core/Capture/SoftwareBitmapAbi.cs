using System.Runtime.InteropServices;
using Windows.Graphics.Imaging;
using Windows.Media.Capture.Frames;
using WinRT;

namespace TinyClips.Core.Capture;

/// <summary>
/// Reads a camera frame's pixels through the Windows Runtime interfaces directly, without a
/// projected <see cref="SoftwareBitmap"/>.
/// </summary>
/// <remarks>
/// Every projected SoftwareBitmap reports 1.2 MB of unmanaged memory to the garbage collector,
/// and only its finalizer takes that back. One per camera frame made the runtime start a full
/// collection several times a second while recording with the camera on. Each one paused every
/// managed thread, the microphone's too, and the long ones dropped audio. The slot numbers follow
/// the interface definitions in Windows.winmd; IInspectable takes slots 0 to 5.
/// </remarks>
internal static unsafe class SoftwareBitmapAbi
{
    private static readonly Guid VideoMediaFrameIid = new("00DD4CCB-32BD-4FE1-A013-7CC13CF5DBCF");
    private static readonly Guid MemoryBufferIid = new("FBC4DD2A-245B-11E4-AF98-689423260CF8");
    private static readonly Guid MemoryBufferByteAccessIid = new("5B0D3235-4DBA-4D44-865E-8F1D0E4FD04D");
    private static readonly Guid ClosableIid = new("30D5A829-7FA4-4026-83BB-D75BAE4EA99E");

    private const int VideoMediaFrameGetSoftwareBitmap = 8;
    private const int SoftwareBitmapGetPixelFormat = 6;
    private const int SoftwareBitmapGetAlphaMode = 7;
    private const int SoftwareBitmapGetPixelWidth = 8;
    private const int SoftwareBitmapGetPixelHeight = 9;
    private const int SoftwareBitmapLockBuffer = 15;
    private const int BitmapBufferGetPlaneDescription = 7;
    private const int MemoryBufferCreateReference = 6;
    private const int ClosableClose = 6;
    private const int MemoryBufferByteAccessGetBuffer = 3;
    private const int ReadAccess = (int)BitmapBufferAccessMode.Read;

    [StructLayout(LayoutKind.Sequential)]
    private struct PlaneDescription
    {
        public int StartIndex;
        public int Width;
        public int Height;
        public int Stride;
    }

    /// <summary>
    /// The frame's bitmap as an owned ISoftwareBitmap pointer, or 0 when it has none.
    /// Release it with <see cref="Marshal.Release"/>.
    /// </summary>
    public static nint GetSoftwareBitmap(VideoMediaFrame frame)
    {
        var frameObject = ((IWinRTObject)frame).NativeObject.ThisPtr;
        var queried = Marshal.QueryInterface(frameObject, in VideoMediaFrameIid, out var videoMediaFrame);
        GC.KeepAlive(frame);
        if (queried < 0)
        {
            return 0;
        }

        try
        {
            nint bitmap = 0;
            var result = ((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(videoMediaFrame, VideoMediaFrameGetSoftwareBitmap))(videoMediaFrame, &bitmap);
            if (result < 0 && bitmap != 0)
            {
                Marshal.Release(bitmap);
                return 0;
            }

            return bitmap;
        }
        finally
        {
            Marshal.Release(videoMediaFrame);
        }
    }

    /// <summary>Reads the format and size of an ISoftwareBitmap pointer.</summary>
    public static bool TryDescribe(nint bitmap, out BitmapPixelFormat format, out BitmapAlphaMode alphaMode, out int width, out int height)
    {
        int pixelFormat = 0, alpha = 0, pixelWidth = 0, pixelHeight = 0;
        var described = bitmap != 0 && GetInt32(bitmap, SoftwareBitmapGetPixelFormat, &pixelFormat)
            && GetInt32(bitmap, SoftwareBitmapGetAlphaMode, &alpha)
            && GetInt32(bitmap, SoftwareBitmapGetPixelWidth, &pixelWidth)
            && GetInt32(bitmap, SoftwareBitmapGetPixelHeight, &pixelHeight);
        format = (BitmapPixelFormat)pixelFormat;
        alphaMode = (BitmapAlphaMode)alpha;
        width = pixelWidth;
        height = pixelHeight;
        return described && pixelWidth > 0 && pixelHeight > 0;
    }

    /// <summary>
    /// Copies a Bgra8 bitmap's pixels into <paramref name="destination"/>, packed to
    /// <paramref name="width"/> × 4 bytes a row.
    /// </summary>
    public static bool TryCopyBgra(nint bitmap, byte[] destination, int width, int height)
    {
        var packedStride = (long)width * 4;
        if (bitmap == 0 || width <= 0 || height <= 0 || destination.Length < packedStride * height)
        {
            return false;
        }

        nint buffer = 0, memoryBuffer = 0, reference = 0, access = 0;
        try
        {
            if (((delegate* unmanaged[Stdcall]<nint, int, nint*, int>)Slot(bitmap, SoftwareBitmapLockBuffer))(bitmap, ReadAccess, &buffer) < 0 || buffer == 0)
            {
                return false;
            }

            PlaneDescription plane;
            if (((delegate* unmanaged[Stdcall]<nint, int, PlaneDescription*, int>)Slot(buffer, BitmapBufferGetPlaneDescription))(buffer, 0, &plane) < 0
                || Marshal.QueryInterface(buffer, in MemoryBufferIid, out memoryBuffer) < 0
                || ((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(memoryBuffer, MemoryBufferCreateReference))(memoryBuffer, &reference) < 0
                || reference == 0
                || Marshal.QueryInterface(reference, in MemoryBufferByteAccessIid, out access) < 0)
            {
                return false;
            }

            byte* data = null;
            uint capacity = 0;
            if (((delegate* unmanaged[Stdcall]<nint, byte**, uint*, int>)Slot(access, MemoryBufferByteAccessGetBuffer))(access, &data, &capacity) < 0
                || data is null
                || plane.Width < width
                || plane.Height < height
                || plane.StartIndex < 0
                || plane.Stride < packedStride
                || (long)plane.StartIndex + ((long)(height - 1) * plane.Stride) + packedStride > capacity)
            {
                return false;
            }

            var source = data + plane.StartIndex;
            fixed (byte* target = destination)
            {
                if (plane.Stride == packedStride)
                {
                    System.Buffer.MemoryCopy(source, target, destination.Length, (long)packedStride * height);
                }
                else
                {
                    for (var row = 0; row < height; row++)
                    {
                        System.Buffer.MemoryCopy(source + ((long)row * plane.Stride), target + ((long)row * packedStride), packedStride, packedStride);
                    }
                }
            }

            return true;
        }
        finally
        {
            if (access != 0)
            {
                Marshal.Release(access);
            }

            if (reference != 0)
            {
                Close(reference);
                Marshal.Release(reference);
            }

            if (memoryBuffer != 0)
            {
                Marshal.Release(memoryBuffer);
            }

            if (buffer != 0)
            {
                Close(buffer);
                Marshal.Release(buffer);
            }
        }
    }

    private static void Close(nint instance)
    {
        if (Marshal.QueryInterface(instance, in ClosableIid, out var closable) >= 0)
        {
            ((delegate* unmanaged[Stdcall]<nint, int>)Slot(closable, ClosableClose))(closable);
            Marshal.Release(closable);
        }
    }

    private static bool GetInt32(nint instance, int slot, int* value) =>
        ((delegate* unmanaged[Stdcall]<nint, int*, int>)Slot(instance, slot))(instance, value) >= 0;

    private static nint Slot(nint instance, int index) => (*(nint**)instance)[index];
}
