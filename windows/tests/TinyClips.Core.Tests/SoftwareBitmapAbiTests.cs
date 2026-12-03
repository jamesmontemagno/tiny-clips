using System.Runtime.InteropServices.WindowsRuntime;
using TinyClips.Core.Capture;
using Windows.Graphics.Imaging;
using WinRT;

namespace TinyClips.Core.Tests;

public sealed class SoftwareBitmapAbiTests
{
    [Fact]
    public void CopiesBgraPixelsPackedWithoutProjectingTheBitmap()
    {
        // An odd width so a driver-style padded stride, if any, has to be packed away.
        const int width = 37;
        const int height = 5;
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i++)
        {
            pixels[i] = (byte)(i * 7);
        }

        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Premultiplied);
        var pointer = ((IWinRTObject)bitmap).NativeObject.ThisPtr;

        Assert.True(SoftwareBitmapAbi.TryDescribe(pointer, out var format, out var alpha, out var describedWidth, out var describedHeight));
        Assert.Equal(BitmapPixelFormat.Bgra8, format);
        Assert.Equal(BitmapAlphaMode.Premultiplied, alpha);
        Assert.Equal(width, describedWidth);
        Assert.Equal(height, describedHeight);

        var copy = new byte[pixels.Length];
        Assert.True(SoftwareBitmapAbi.TryCopyBgra(pointer, copy, width, height));
        Assert.Equal(pixels, copy);

        // The read lock is closed, so the bitmap can be written again.
        using var writable = bitmap.LockBuffer(BitmapBufferAccessMode.Write);
    }

    [Fact]
    public void ReportsOtherFormatsAndRefusesShortDestinations()
    {
        using var gray = new SoftwareBitmap(BitmapPixelFormat.Gray8, 8, 4);
        var pointer = ((IWinRTObject)gray).NativeObject.ThisPtr;

        Assert.True(SoftwareBitmapAbi.TryDescribe(pointer, out var format, out _, out _, out _));
        Assert.Equal(BitmapPixelFormat.Gray8, format);

        using var bgra = new SoftwareBitmap(BitmapPixelFormat.Bgra8, 8, 4);
        Assert.False(SoftwareBitmapAbi.TryCopyBgra(((IWinRTObject)bgra).NativeObject.ThisPtr, new byte[(8 * 4 * 4) - 1], 8, 4));
    }

    [Theory]
    [InlineData(int.MaxValue, 1)]
    [InlineData(8, 5)]
    [InlineData(9, 4)]
    [InlineData(0, 4)]
    public void RefusesDimensionsOutsideTheBitmap(int width, int height)
    {
        using var bitmap = new SoftwareBitmap(BitmapPixelFormat.Bgra8, 8, 4);
        Assert.False(SoftwareBitmapAbi.TryCopyBgra(((IWinRTObject)bitmap).NativeObject.ThisPtr, new byte[1024], width, height));
        using var writable = bitmap.LockBuffer(BitmapBufferAccessMode.Write);
    }
}
