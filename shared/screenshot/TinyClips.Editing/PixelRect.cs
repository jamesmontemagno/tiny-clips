namespace TinyClips.Core.Capture;

/// <summary>A rectangle in physical pixels, relative to the top-left of an image or monitor.</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height);
