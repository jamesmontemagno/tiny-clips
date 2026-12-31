using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Runtime.Versioning;
using SharpGen.Runtime;
using TinyClips.Core.Capture;
using Vortice;
using Vortice.DCommon;
using Vortice.Direct2D1;
using Vortice.Direct2D1.Effects;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using D2DAlphaMode = Vortice.DCommon.AlphaMode;
using D2DInterpolationMode = Vortice.Direct2D1.InterpolationMode;
using D2DPixelFormat = Vortice.DCommon.PixelFormat;

namespace TinyClips.Core.Studio.Rendering;

/// <summary>
/// A video frame in a texture on the renderer's device: B8G8R8A8_UNorm or B8G8R8X8_UNorm, one
/// mip level, alpha ignored. <paramref name="Width"/> and <paramref name="Height"/> are the size
/// of the picture, which starts at the texture's top-left corner. A frame that fills its texture
/// is drawn straight from it, without a copy. A texture padded beyond the picture (1088 rows for
/// a 1080-line video) is allowed; its picture is copied out on the GPU first, so that sampling at
/// the picture's edge never reaches the padding.
/// </summary>
public readonly record struct StudioGpuVideoFrame(ID3D11Texture2D Texture, uint Subresource, int Width, int Height)
{
    /// <summary>
    /// Names the picture, for work on it that is worth keeping from one draw to the next: two
    /// frames with the same texture, slice and stamp hold the same picture. 0 says nothing, and
    /// such a frame is looked at afresh every time it is drawn.
    /// </summary>
    public long Stamp { get; init; }

    public int RotationDegrees { get; init; }
}

/// <summary>What to draw for one Studio frame, and where.</summary>
/// <param name="ProjectDirectory">The project folder, where a background image is looked for.</param>
/// <param name="SourceTimeSeconds">The source time of the frame: it picks the scene, the click rings and the annotations.</param>
/// <param name="Screen">The screen picture for that time, or null when it is not there yet; the screen card and its shadow are then left out.</param>
/// <param name="Camera">The camera picture, or null. It is drawn only when the resolved frame has a camera that is showing at that time.</param>
/// <param name="Target">
/// The texture to draw into: B8G8R8A8_UNorm with render-target binding, <paramref name="CanvasWidth"/> by
/// <paramref name="CanvasHeight"/> pixels. Every pixel of the canvas is written, opaque.
/// </param>
/// <param name="ResolvedFrame">The layout for this frame when the caller already has it; otherwise it is resolved here.</param>
/// <param name="OverlayFrames">
/// The picture of each video annotation showing at this time, by the annotation's index in the
/// project's annotations. A video annotation with no picture here is left out.
/// </param>
/// <param name="UnfadedAnnotationId">
/// The id of an annotation drawn without its fades: the one the editor has selected while it is paused.
/// Null for playback and every export.
/// </param>
public readonly record struct StudioRenderRequest(
    StudioProject Project,
    StudioEvents Events,
    string ProjectDirectory,
    double SourceTimeSeconds,
    int CanvasWidth,
    int CanvasHeight,
    StudioGpuVideoFrame? Screen,
    StudioGpuVideoFrame? Camera,
    ID3D11Texture2D Target,
    StudioResolvedFrame? ResolvedFrame = null,
    StudioRenderQuality Quality = StudioRenderQuality.Preview,
    IReadOnlyDictionary<int, StudioGpuVideoFrame>? OverlayFrames = null,
    string? UnfadedAnnotationId = null);

/// <summary>How the screen and camera pictures are scaled.</summary>
public enum StudioRenderQuality
{
    /// <summary>Linear sampling, which is what a live preview can afford. It aliases when a picture is drawn at less than half its size.</summary>
    Preview,

    /// <summary>Direct2D's high-quality cubic sampling, which filters a picture before shrinking it. For exports and posters.</summary>
    Export,
}

/// <summary>
/// Draws one Tiny Clips Studio frame with Direct2D on the caller's Direct3D 11 device, following
/// sections 6.5, 6.7 and 6.10 of the project format: background, screen shadow, screen, click rings,
/// camera shadow, camera, camera border, annotations, branding. A camera whose background is to be blurred or
/// removed is drawn that way when the renderer has something that finds the people in it
/// (<see cref="IStudioPersonFinder"/>), and with its background kept when it has not.
/// </summary>
/// <remarks>
/// Not thread-safe, and it draws through the device's immediate context: create it, call it and
/// dispose it while holding the lock that guards that context (<see cref="StudioGraphicsDevice.Gate"/>).
/// It keeps a Direct2D wrapper for every source and target texture it has seen, which keeps
/// those textures alive: call <see cref="ForgetSources"/> or <see cref="ForgetTarget"/> before
/// releasing or resizing them, and dispose the renderer before the device.
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed partial class StudioSceneRenderer : IDisposable
{
    private const int MaxCanvasSide = 16384;
    private const int MaxCachedSources = 64;
    private const int MaxCachedTargets = 16;
    private const int MaxCachedSquircles = 32;
    private const int SquirclePointCount = 96;
    private const int ScreenSlot = 0;
    private const int CameraSlot = 1;

    /// <summary>The first picture-copy slot of a video annotation's frame; each one showing gets its own.</summary>
    private const int FirstOverlaySlot = 2;

    /// <summary>A background image is decoded no larger than this on its long side, as on the Mac.</summary>
    private const int BackgroundImageMaxSide = 3840;

    /// <summary>How often the background image file is looked at for a change, in milliseconds.</summary>
    private const long BackgroundImageCheckInterval = 500;

    /// <summary>How often a still overlay's path and file stamp are checked again.</summary>
    private const long OverlayImageCheckInterval = 500;

    /// <summary>The widest blur Direct2D's shadow effect takes.</summary>
    private const double MaxShadowBlur = 250;

    private static readonly Color4 Black = new(0, 0, 0, 1);
    private static readonly Color4 White = new(1, 1, 1, 1);
    private static readonly Color4 Transparent = new(0, 0, 0, 0);

    private readonly ID3D11Device _d3dDevice;
    private readonly ID3D11DeviceContext _d3dContext;
    private readonly ID2D1Factory1 _factory;
    private readonly ID2D1Device _device;
    private readonly ID2D1DeviceContext _context;
    private readonly ID2D1SolidColorBrush _brush;
    private readonly Dictionary<nint, ID2D1Bitmap1> _targets = new();
    private readonly Dictionary<(nint Texture, uint Subresource), Source> _sources = new();
    private Source?[] _pictureCopies = new Source?[FirstOverlaySlot];

    // The brush and picture of each video annotation drawn in the current frame, by annotation index.
    private readonly Dictionary<int, (ID2D1BitmapBrush1 Brush, StudioGpuVideoFrame Frame)> _overlayVideos = [];
    private readonly Dictionary<(float Width, float Height), ID2D1PathGeometry> _squircles = new();
    private readonly List<StudioClickPrimitive> _clickPrimitives = new();
    private readonly CachedShadow _screenShadow = new();
    private readonly CachedShadow _cameraShadow = new();
    private readonly Dictionary<string, (long Stamp, long CheckedAt, Source? Picture)> _overlayPictures = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Source?> _preparedOverlayPictures = new(StringComparer.Ordinal);
    private readonly BrandingOverlayCompositor _branding = new();

    private ID2D1Bitmap1? _underlay;
    private UnderlayKey _underlayKey;
    private ID2D1Bitmap1? _badge;
    private int _badgeBuiltForHeight = -1;
    private int _badgeWidth;
    private int _badgeHeight;
    private int _badgeMargin;
    private ID2D1Bitmap1? _backgroundImage;
    private string? _backgroundImagePath;
    private long _backgroundImageStamp;
    private int _backgroundImageWidth;
    private int _backgroundImageHeight;
    private string? _stampPath;
    private long _stampCheckedAt;
    private long _stamp;
    private bool _disposed;

    /// <param name="d3dDevice">A device created with BGRA support. It must outlive the renderer.</param>
    /// <param name="personFinderFactory">
    /// Makes what finds the people in a camera frame. It is called once at most, at the first
    /// frame whose camera background is to be blurred or removed, and the renderer disposes
    /// what it returns. Null for the app's own (<see cref="StudioPersonFinders.CreateDefault"/>).
    /// A factory that returns null leaves every background kept.
    /// </param>
    /// <exception cref="StudioDeviceLostException">The device has been lost and must be rebuilt.</exception>
    public StudioSceneRenderer(ID3D11Device d3dDevice, Func<IStudioPersonFinder?>? personFinderFactory = null)
    {
        ArgumentNullException.ThrowIfNull(d3dDevice);
        _personFinderFactory = personFinderFactory;
        try
        {
            _d3dDevice = d3dDevice.QueryInterface<ID3D11Device>();
            _d3dContext = _d3dDevice.ImmediateContext;
            _factory = D2D1.D2D1CreateFactory<ID2D1Factory1>(FactoryType.MultiThreaded);
            using var dxgi = d3dDevice.QueryInterface<IDXGIDevice>();
            _device = _factory.CreateDevice(dxgi);
            _context = _device.CreateDeviceContext(DeviceContextOptions.None);
            _context.AntialiasMode = AntialiasMode.PerPrimitive;
            _context.UnitMode = UnitMode.Pixels;

            // A video is looked at on any screen, so its text cannot be fitted to one's subpixels.
            _context.TextAntialiasMode = TextAntialiasMode.Grayscale;
            _brush = _context.CreateSolidColorBrush(Black);
        }
        catch (Exception ex)
        {
            Dispose();
            if (StudioMediaFoundation.IsDeviceLost(ex))
            {
                throw Lost(ex);
            }

            throw;
        }
    }

    /// <summary>How many times a background image has been decoded from its file. A layout change must not add to it.</summary>
    public int BackgroundImageDecodeCount { get; private set; }

    /// <summary>Draws the frame. Decoding and encoding are the caller's business.</summary>
    /// <exception cref="ArgumentException">The target or a source texture has a format the renderer does not draw.</exception>
    /// <exception cref="StudioDeviceLostException">The device has been lost; rebuild it and the renderer.</exception>
    public void Render(in StudioRenderRequest request) => Render(request, suppressSourceCaptions: false);

    internal void Render(in StudioRenderRequest request, bool suppressSourceCaptions)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(request.Project);
        ArgumentNullException.ThrowIfNull(request.Events);
        ArgumentNullException.ThrowIfNull(request.ProjectDirectory);
        ArgumentNullException.ThrowIfNull(request.Target);
        var width = request.CanvasWidth;
        var height = request.CanvasHeight;
        if (width is < 1 or > MaxCanvasSide || height is < 1 or > MaxCanvasSide)
        {
            throw new ArgumentOutOfRangeException(nameof(request), $"A {width}×{height} canvas cannot be drawn.");
        }

        try
        {
            var project = request.Project;
            var target = GetTarget(request.Target);
            var frame = request.ResolvedFrame ?? StudioLayoutResolver.Resolve(project, request.Events, request.SourceTimeSeconds, width, height);

            // Every picture this frame draws gets a cached source. Letting the cache go part way
            // through would release a brush that was already prepared for this frame.
            var overlayCount = request.OverlayFrames?.Count ?? 0;
            if (_sources.Count + FirstOverlaySlot + overlayCount > MaxCachedSources)
            {
                ForgetSources();
            }

            // A layer is drawn when the frame has it, it is not wholly see-through, and its
            // picture is here: the layout is not asked, because while a scene is being entered
            // the frame can have a layer its layout does not (section 6.9). Whole-pixel edges
            // keep a layer, its shadow and its border exactly on top of each other.
            StudioResolvedScreen screen = default;
            StudioFrameRect screenRect = default;
            ID2D1BitmapBrush1? screenBrush = null;
            float screenOpacity = 0;
            if (frame.Screen is { Opacity: > 0 } resolvedScreen && request.Screen is { } screenPicture && IsDrawable(resolvedScreen.Rect, resolvedScreen.Source))
            {
                screen = resolvedScreen;
                screenRect = PixelAlign(resolvedScreen.Rect);
                screenBrush = PrepareSource(screenPicture, ScreenSlot).Brush!;
                screenOpacity = (float)Math.Min(1, resolvedScreen.Opacity);
            }

            StudioResolvedCamera camera = default;
            StudioFrameRect cameraRect = default;
            ID2D1BitmapBrush1? cameraBrush = null;
            float cameraOpacity = 0;

            // What is done to the camera's background in this frame. It stays None, whatever the
            // project asks for, when the people in the frame could not be found.
            var cameraCutout = StudioCameraCutout.None;
            if (frame.Camera is { Visible: true, Opacity: > 0 } resolvedCamera && request.Camera is { } cameraPicture && IsDrawable(resolvedCamera.Rect, resolvedCamera.Source))
            {
                camera = resolvedCamera;
                cameraRect = PixelAlign(resolvedCamera.Rect);
                var cameraSource = PrepareSource(cameraPicture, CameraSlot);
                cameraBrush = cameraSource.Brush!;
                cameraOpacity = (float)Math.Min(1, resolvedCamera.Opacity);
                if (project.Camera.Cutout is StudioCameraCutout.Blur or StudioCameraCutout.Remove
                    && PreparePeople(cameraSource.Bitmap!, cameraPicture, project.Camera.Cutout) is { } peopleBrush)
                {
                    cameraBrush = peopleBrush;
                    cameraCutout = project.Camera.Cutout;
                }
            }

            // The shadow of a screen that is whole is kept with the background. One that is
            // fading is drawn with its screen, so the two fade as one.
            var screenShape = screen.CornerRadius > 0 ? StudioCameraShape.RoundedRectangle : StudioCameraShape.Rectangle;
            var screenFades = screenBrush is not null && screenOpacity < 1;
            EnsureUnderlay(project.Canvas.Background, request.ProjectDirectory, width, height, screenBrush is null || screenFades ? null : new Card(screenRect, screen.CornerRadius, screen.Shadow));
            var screenShadow = screenFades ? EnsureShadow(_screenShadow, screenRect.Width, screenRect.Height, screen.CornerRadius, screenShape, screen.Shadow) : null;

            // People without their background stand in no frame, so nothing casts a shadow and nothing has a border.
            var cameraFramed = cameraCutout != StudioCameraCutout.Remove;
            var cameraShadow = cameraBrush is null || !cameraFramed ? null : EnsureShadow(_cameraShadow, cameraRect.Width, cameraRect.Height, camera.CornerRadius, camera.Shape, camera.Shadow);

            var caption = suppressSourceCaptions ? null : StudioCaptionTrack.DrawnTextAt(project, request.SourceTimeSeconds);
            if (caption is not null)
            {
                PrepareCaption(caption, project.Overlays.Captions, project.Captions.Language, width, height);
            }

            PrepareOverlayVideos(request.OverlayFrames);
            var hasLenses = PrepareAnnotations(project, frame, request.SourceTimeSeconds, width, height, request.UnfadedAnnotationId);
            PrepareOverlayPictures(project, request.ProjectDirectory);

            _context.Target = target;
            var began = false;
            try
            {
                _context.BeginDraw();
                began = true;
                _context.Transform = Matrix3x2.Identity;

                // The background and the screen's shadow, which change only when the layout does.
                _context.DrawImage(_underlay!, null, null, D2DInterpolationMode.NearestNeighbor, CompositeMode.SourceCopy);

                if (screenBrush is not null)
                {
                    var picture = request.Screen!.Value;
                    var fades = BeginFade(screenOpacity, screenRect, screenShadow);
                    try
                    {
                        if (screenShadow is not null)
                        {
                            DrawShadow(screenShadow, screenRect);
                        }

                        DrawLayer(screenBrush, picture.Width, picture.Height, screenRect, screen.Source, screen.CornerRadius, screenShape, mirror: false, request.Quality, picture.RotationDegrees);
                        DrawClickEffects(project, request.Events, request.SourceTimeSeconds, screen, screenRect);
                        DrawPointer(project, request.Events, request.SourceTimeSeconds, screen, screenRect);
                    }
                    finally
                    {
                        EndFade(fades);
                    }
                }

                if (cameraBrush is not null)
                {
                    var picture = request.Camera!.Value;
                    var fades = BeginFade(cameraOpacity, cameraRect, cameraShadow);
                    try
                    {
                        if (cameraShadow is not null)
                        {
                            DrawShadow(cameraShadow, cameraRect);
                        }

                        DrawLayer(cameraBrush, picture.Width, picture.Height, cameraRect, camera.Source, camera.CornerRadius, camera.Shape, camera.Mirror, request.Quality);
                        if (cameraFramed)
                        {
                            DrawCameraBorder(project.Camera.BorderColor, camera, cameraRect);
                        }
                    }
                    finally
                    {
                        EndFade(fades);
                    }
                }

                var spotlight = _annotations.FindIndex(annotation => annotation.IsSpotlight);
                if (spotlight >= 0)
                {
                    if (hasLenses)
                    {
                        // Lenses magnify the picture as it was before the spotlight darkened it.
                        _context.EndDraw().CheckError();
                        began = false;
                        _context.Target = null;
                        PrepareLensSource(target, width, height);
                        _context.Target = target;
                        _context.BeginDraw();
                        began = true;
                    }

                    var spotlightMask = new SpotlightMask(
                        screenBrush is not null, screenRect, screen.CornerRadius,
                        cameraBrush is not null, cameraRect, camera.CornerRadius, camera.Shape,
                        cameraFramed ? camera.BorderWidth : 0);
                    DrawSpotlight(_annotations[spotlight], width, height, spotlightMask);
                }

                if (hasLenses)
                {
                    // Hand the composed picture to D3D only after all Direct2D layers are closed.
                    _context.EndDraw().CheckError();
                    began = false;
                    _context.Target = null;
                    DrawLenses(target, request.Target, width, height, sourceReady: spotlight >= 0);
                    _context.Target = target;
                    _context.BeginDraw();
                    began = true;
                }
                DrawAnnotations(width, height, target, project, request.ProjectDirectory, request.Quality, ref began);

                if (project.Overlays.Branding)
                {
                    DrawBranding(width, height);
                }

                if (caption is not null)
                {
                    DrawCaption();
                }

                _context.EndDraw().CheckError();
                began = false;
            }
            finally
            {
                if (began)
                {
                    EndDrawQuietly();
                }

                _context.Target = null;
            }
        }
        catch (Exception ex) when (ex is not StudioDeviceLostException && StudioMediaFoundation.IsDeviceLost(ex))
        {
            throw Lost(ex);
        }
        finally
        {
            _overlayVideos.Clear();
        }
    }

    private void PrepareOverlayVideos(IReadOnlyDictionary<int, StudioGpuVideoFrame>? frames)
    {
        _overlayVideos.Clear();
        if (frames is null || frames.Count == 0)
        {
            return;
        }

        if (_pictureCopies.Length < FirstOverlaySlot + frames.Count)
        {
            Array.Resize(ref _pictureCopies, FirstOverlaySlot + frames.Count);
        }

        var slot = FirstOverlaySlot;
        foreach (var (index, picture) in frames.OrderBy(pair => pair.Key))
        {
            var source = PrepareSource(picture, slot++);
            _overlayVideos[index] = (source.Brush!, picture);
        }
    }

    internal void BlendTimeline(ID3D11Texture2D target, ID3D11Texture2D outgoing, ID3D11Texture2D? incoming,
        int width, int height, double incomingOpacity, double colorOpacity, bool white)
    {
        var first = PrepareSource(new StudioGpuVideoFrame(outgoing, 0, width, height), ScreenSlot).Bitmap!;
        var second = incoming is null ? null
            : PrepareSource(new StudioGpuVideoFrame(incoming, 0, width, height), CameraSlot).Bitmap!;
        _context.Target = GetTarget(target);
        var began = false;
        try
        {
            _context.BeginDraw();
            began = true;
            _context.Transform = Matrix3x2.Identity;
            var rect = new RawRectF(0, 0, width, height);
            _context.DrawBitmap(first, rect, 1, BitmapInterpolationMode.NearestNeighbor, null);
            if (second is not null)
                _context.DrawBitmap(second, rect, (float)incomingOpacity, BitmapInterpolationMode.NearestNeighbor, null);
            if (colorOpacity > 0)
            {
                _brush.Color = white ? White : Black;
                _brush.Opacity = (float)colorOpacity;
                _context.FillRectangle(rect, _brush);
                _brush.Opacity = 1;
            }
            _context.EndDraw().CheckError();
            began = false;
        }
        finally
        {
            if (began) EndDrawQuietly();
            _context.Target = null;
        }
    }

    /// <summary>Lets go of every source texture. Call it before source textures are released or replaced.</summary>
    public void ForgetSources()
    {
        foreach (var source in _sources.Values)
        {
            source.Dispose();
        }

        _sources.Clear();
        for (var slot = 0; slot < _pictureCopies.Length; slot++)
        {
            _pictureCopies[slot]?.Dispose();
            _pictureCopies[slot] = null;
        }

        ForgetPeopleFrame();
    }

    /// <summary>Lets go of a target texture. Call it before the texture is released, or a swap chain that owns it is resized.</summary>
    public void ForgetTarget(ID3D11Texture2D texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        if (_targets.Remove(texture.NativePointer, out var bitmap))
        {
            bitmap.Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var target in _targets.Values)
        {
            target.Dispose();
        }

        _targets.Clear();
        ForgetSources();
        foreach (var squircle in _squircles.Values)
        {
            squircle.Dispose();
        }

        _squircles.Clear();
        _screenShadow.Dispose();
        _cameraShadow.Dispose();
        foreach (var shadow in _imageShadows) shadow.Dispose();
        _imageShadows.Clear();
        _preparedImageShadows.Clear();
        foreach (var picture in _overlayPictures.Values) picture.Picture?.Dispose();
        _overlayPictures.Clear();
        DisposePeople();
        DisposeAnnotations();
        DisposeCaption();
        DisposePointerImages();
        _badge?.Dispose();
        _underlay?.Dispose();
        _backgroundImage?.Dispose();
        _brush?.Dispose();
        _context?.Dispose();
        _device?.Dispose();
        _factory?.Dispose();
        _d3dContext?.Dispose();
        _d3dDevice?.Dispose();
    }

    // Targets and sources

    private ID2D1Bitmap1 GetTarget(ID3D11Texture2D target)
    {
        var key = target.NativePointer;
        if (_targets.TryGetValue(key, out var bitmap))
        {
            return bitmap;
        }

        var description = target.Description;
        if (description.Format != Format.B8G8R8A8_UNorm)
        {
            throw new ArgumentException($"The Studio renderer draws into B8G8R8A8_UNorm textures only; this target is {description.Format}.", "request");
        }

        if ((description.BindFlags & BindFlags.RenderTarget) == 0 || description.ArraySize != 1 || description.MipLevels != 1 || description.SampleDescription.Count != 1)
        {
            throw new ArgumentException("The Studio renderer needs a target with render-target binding, one mip level, one array slice and no multisampling.", "request");
        }

        if (_targets.Count >= MaxCachedTargets)
        {
            foreach (var cached in _targets.Values)
            {
                cached.Dispose();
            }

            _targets.Clear();
        }

        using var surface = target.QueryInterface<IDXGISurface>();
        bitmap = _context.CreateBitmapFromDxgiSurface(
            surface,
            new BitmapProperties1(new D2DPixelFormat(Format.B8G8R8A8_UNorm, D2DAlphaMode.Premultiplied), 96, 96, BitmapOptions.Target | BitmapOptions.CannotDraw));
        _targets[key] = bitmap;
        return bitmap;
    }

    /// <summary>
    /// The picture in <paramref name="frame"/> as a bitmap of exactly its size, with the brush
    /// that paints it in the picture's own pixel coordinates.
    /// </summary>
    private Source PrepareSource(in StudioGpuVideoFrame frame, int slot)
    {
        ArgumentNullException.ThrowIfNull(frame.Texture);
        var key = (frame.Texture.NativePointer, frame.Subresource);
        if (!_sources.TryGetValue(key, out var source))
        {
            var description = frame.Texture.Description;
            if (description.Format is not (Format.B8G8R8A8_UNorm or Format.B8G8R8X8_UNorm) || description.MipLevels != 1)
            {
                throw new ArgumentException($"A Studio video frame must be a B8G8R8A8_UNorm or B8G8R8X8_UNorm texture with one mip level; this one is {description.Format} with {description.MipLevels}.", "request");
            }

            if (frame.Subresource >= description.ArraySize)
            {
                throw new ArgumentException($"A Studio video frame names slice {frame.Subresource} of a texture that has {description.ArraySize}.", "request");
            }

            if (_sources.Count >= MaxCachedSources)
            {
                ForgetSources();
            }

            source = new Source((int)description.Width, (int)description.Height, description.Format, description.ArraySize > 1);
            _sources[key] = source;
        }

        if (frame.Width < 1 || frame.Height < 1 || frame.Width > source.Width || frame.Height > source.Height)
        {
            throw new ArgumentException($"A {frame.Width}×{frame.Height} picture does not fit its {source.Width}×{source.Height} texture.", "request");
        }

        if (frame.Width == source.Width && frame.Height == source.Height)
        {
            if (source.Brush is null)
            {
                Wrap(source, frame.Texture, frame.Subresource);
            }

            return source;
        }

        // Padded: copy the picture out, or sampling at its right and bottom edges would blend the padding in.
        var copy = _pictureCopies[slot];
        if (copy is null || copy.Width != frame.Width || copy.Height != frame.Height || copy.Format != source.Format)
        {
            copy?.Dispose();
            _pictureCopies[slot] = null;
            copy = new Source(frame.Width, frame.Height, source.Format, false)
            {
                OwnTexture = _d3dDevice.CreateTexture2D(new Texture2DDescription
                {
                    Width = (uint)frame.Width,
                    Height = (uint)frame.Height,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = source.Format,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.ShaderResource,
                    CPUAccessFlags = CpuAccessFlags.None,
                    MiscFlags = ResourceOptionFlags.None,
                }),
            };
            try
            {
                Wrap(copy, copy.OwnTexture, 0);
            }
            catch
            {
                copy.Dispose();
                throw;
            }

            _pictureCopies[slot] = copy;
        }

        _d3dContext.CopySubresourceRegion(copy.OwnTexture!, 0, 0, 0, 0, frame.Texture, frame.Subresource, new Box(0, 0, 0, frame.Width, frame.Height, 1));
        return copy;
    }

    private void Wrap(Source source, ID3D11Texture2D texture, uint subresource)
    {
        IDXGISurface surface;
        if (source.IsArray)
        {
            using var resource = texture.QueryInterface<IDXGIResource1>();
            surface = resource.CreateSubresourceSurface(subresource);
        }
        else
        {
            surface = texture.QueryInterface<IDXGISurface>();
        }

        using (surface)
        {
            source.Bitmap = _context.CreateBitmapFromDxgiSurface(
                surface,
                new BitmapProperties1(new D2DPixelFormat(source.Format, D2DAlphaMode.Ignore), 96, 96, BitmapOptions.None));
            source.Brush = _context.CreateBitmapBrush(source.Bitmap, new BitmapBrushProperties1(ExtendMode.Clamp, ExtendMode.Clamp, D2DInterpolationMode.Linear), null);
        }
    }

    // Background and shadows

    private void EnsureUnderlay(StudioBackground background, string projectDirectory, int width, int height, Card? card)
    {
        string? imagePath = null;
        long imageStamp = 0;
        if (background.Style == StudioBackgroundStyle.Image && StudioProjectJson.IsPlainFileName(background.Image))
        {
            imagePath = Path.Combine(projectDirectory, background.Image!);
            imageStamp = BackgroundImageStamp(imagePath);
        }

        var key = new UnderlayKey(width, height, background.Style, background.Primary, background.Secondary, background.GradientDirectionDegrees, imagePath, imageStamp, card);
        if (_underlay is not null && _underlayKey == key)
        {
            return;
        }

        var shadow = card is { } shadowed
            ? EnsureShadow(_screenShadow, shadowed.Rect.Width, shadowed.Rect.Height, shadowed.Radius, shadowed.Radius > 0 ? StudioCameraShape.RoundedRectangle : StudioCameraShape.Rectangle, shadowed.Shadow)
            : null;

        if (_underlay is null || _underlayKey.Width != width || _underlayKey.Height != height)
        {
            _underlay?.Dispose();
            _underlay = null;
            _underlay = CreateLayerBitmap(width, height);
        }

        try
        {
            DrawInto(_underlay, () =>
            {
                FillBackground(background, imagePath, imageStamp, width, height);
                if (shadow is not null && card is { } under)
                {
                    DrawShadow(shadow, under.Rect);
                }
            });
        }
        catch
        {
            // Half-drawn: never show it for the old key.
            _underlay.Dispose();
            _underlay = null;
            throw;
        }

        _underlayKey = key;
    }

    private void FillBackground(StudioBackground background, string? imagePath, long imageStamp, int width, int height)
    {
        switch (background.Style)
        {
            case StudioBackgroundStyle.None:
                _context.Clear(Black);
                return;

            case StudioBackgroundStyle.Gradient:
                var endpoints = StudioRenderingMath.GradientEndpoints(width, height, background.GradientDirectionDegrees);
                using (var stops = _context.CreateGradientStopCollection(new[]
                {
                    new GradientStop(0, OverBlack(ParseColor(background.Primary, Black))),
                    new GradientStop(1, OverBlack(ParseColor(background.Secondary ?? background.Primary, Black))),
                }))
                using (var gradient = _context.CreateLinearGradientBrush(new LinearGradientBrushProperties(new Vector2((float)endpoints.StartX, (float)endpoints.StartY), new Vector2((float)endpoints.EndX, (float)endpoints.EndY)), stops))
                {
                    _context.FillRectangle(new RawRectF(0, 0, width, height), gradient);
                }

                return;

            case StudioBackgroundStyle.Image when imagePath is not null && imageStamp != 0 && GetBackgroundImage(imagePath, imageStamp) is { } image:
                // Aspect-filled and centred. A transparent image shows black, as on the Mac.
                var scale = Math.Max(width / (double)_backgroundImageWidth, height / (double)_backgroundImageHeight);
                var drawWidth = _backgroundImageWidth * scale;
                var drawHeight = _backgroundImageHeight * scale;
                _context.Clear(Black);
                _context.DrawBitmap(
                    image,
                    new RawRectF((float)((width - drawWidth) / 2), (float)((height - drawHeight) / 2), (float)((width + drawWidth) / 2), (float)((height + drawHeight) / 2)),
                    1f,
                    D2DInterpolationMode.HighQualityCubic,
                    null,
                    null);
                return;

            default:
                // A solid colour, and what an image background falls back to when its file is missing or unreadable.
                _context.Clear(OverBlack(ParseColor(background.Primary, Black)));
                return;
        }
    }

    /// <summary>
    /// A number that changes when the image file does, or 0 when there is no file. The file is
    /// looked at twice a second at most, so a replaced image shows up within that time.
    /// </summary>
    private long BackgroundImageStamp(string path)
    {
        var now = Stopwatch.GetTimestamp();
        if (string.Equals(path, _stampPath, StringComparison.OrdinalIgnoreCase)
            && Stopwatch.GetElapsedTime(_stampCheckedAt, now).TotalMilliseconds < BackgroundImageCheckInterval)
        {
            return _stamp;
        }

        _stampPath = path;
        _stampCheckedAt = now;
        try
        {
            var file = new FileInfo(path);
            _stamp = file.Exists ? Math.Max(1, unchecked((file.LastWriteTimeUtc.Ticks * 31) + file.Length) & long.MaxValue) : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            _stamp = 0;
        }

        return _stamp;
    }

    private ID2D1Bitmap1? GetBackgroundImage(string path, long stamp)
    {
        if (string.Equals(_backgroundImagePath, path, StringComparison.OrdinalIgnoreCase) && _backgroundImageStamp == stamp)
        {
            // Null for a file that would not decode: it is not tried again until it changes.
            return _backgroundImage;
        }

        _backgroundImage?.Dispose();
        _backgroundImage = null;
        _backgroundImagePath = path;
        _backgroundImageStamp = stamp;
        if (StudioBackgroundImage.TryDecode(path, BackgroundImageMaxSide, out var pixels, out var width, out var height))
        {
            BackgroundImageDecodeCount++;
            _backgroundImage = CreateBitmap(pixels, width, height, D2DAlphaMode.Ignore);
            _backgroundImageWidth = width;
            _backgroundImageHeight = height;
        }

        return _backgroundImage;
    }

    /// <summary>
    /// The layer's shape, blurred, in black at the shadow's opacity, in a bitmap with a margin
    /// around the shape. Kept by size, so a layer that moves reuses it.
    /// </summary>
    private CachedShadow? EnsureShadow(CachedShadow cache, double width, double height, double radius, StudioCameraShape shape, StudioResolvedShadow shadow)
    {
        if (!(shadow.Opacity > 0) || !double.IsFinite(shadow.Blur) || !double.IsFinite(shadow.OffsetY))
        {
            return null;
        }

        var key = new ShadowKey(width, height, radius, shape, shadow);
        if (cache.Bitmap is not null && cache.Key == key)
        {
            return cache;
        }

        cache.Dispose();
        var blur = Math.Clamp(shadow.Blur, 0, MaxShadowBlur);
        var margin = (float)Math.Ceiling((blur * 3) + Math.Abs(shadow.OffsetY) + 2);
        var bitmapWidth = (int)Math.Ceiling(width + (2 * margin));
        var bitmapHeight = (int)Math.Ceiling(height + (2 * margin));
        var limit = _context.MaximumBitmapSize;
        if (bitmapWidth > limit || bitmapHeight > limit)
        {
            return null;
        }

        var bitmap = CreateLayerBitmap(bitmapWidth, bitmapHeight);
        try
        {
            using var outline = RecordShape(margin, width, height, radius, shape);
            DrawInto(bitmap, () =>
            {
                _context.Clear(Transparent);
                using var effect = new Shadow(_context);
                effect.SetInput(0, outline, true);
                effect.BlurStandardDeviation = (float)blur;
                effect.Optimization = ShadowOptimization.Quality;
                effect.Color = new Vector4(0, 0, 0, (float)Math.Clamp(shadow.Opacity, 0, 1));
                _context.DrawImage(effect, new Vector2(0, (float)shadow.OffsetY), D2DInterpolationMode.Linear, CompositeMode.SourceOver);
            });
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }

        cache.Bitmap = bitmap;
        cache.Key = key;
        cache.Margin = margin;
        return cache;
    }

    private ID2D1CommandList RecordShape(float margin, double width, double height, double radius, StudioCameraShape shape)
    {
        var list = _context.CreateCommandList();
        try
        {
            DrawInto(list, () =>
            {
                _brush.Color = Black;
                _context.Transform = Matrix3x2.CreateTranslation(margin, margin);
                FillShape(width, height, radius, shape, _brush);
            });
            list.Close().CheckError();
            return list;
        }
        catch
        {
            list.Dispose();
            throw;
        }
    }

    private void DrawShadow(CachedShadow shadow, StudioFrameRect rect)
    {
        var size = shadow.Bitmap!.PixelSize;
        var x = (float)rect.X - shadow.Margin;
        var y = (float)rect.Y - shadow.Margin;
        _context.DrawBitmap(shadow.Bitmap, new RawRectF(x, y, x + size.Width, y + size.Height), 1f, BitmapInterpolationMode.Linear, null);
    }

    // Layers

    /// <summary>
    /// For a layer that is fading, starts a group: what is drawn until <see cref="EndFade"/> is
    /// put together by itself and then laid on the frame at the layer's opacity, so its shadow,
    /// its picture, its border and its click rings fade as one (section 6.7). Returns false,
    /// and does nothing, for a layer that is whole.
    /// </summary>
    private bool BeginFade(float opacity, StudioFrameRect rect, CachedShadow? shadow)
    {
        if (!(opacity < 1))
        {
            return false;
        }

        // The shadow's bitmap reaches further than the layer on every side, and the border and
        // the click rings stay inside the layer. One pixel more for an antialiased edge.
        var margin = (shadow?.Margin ?? 0) + 1;
        var parameters = new LayerParameters1
        {
            ContentBounds = new RawRectF((float)rect.X - margin, (float)rect.Y - margin, (float)(rect.X + rect.Width) + margin, (float)(rect.Y + rect.Height) + margin),
            GeometricMask = null,
            MaskAntialiasMode = AntialiasMode.PerPrimitive,
            MaskTransform = Matrix3x2.Identity,
            Opacity = opacity,
            OpacityBrush = null,
            LayerOptions = LayerOptions1.None,
        };
        _context.PushLayer(parameters, null!);
        return true;
    }

    private void EndFade(bool fades)
    {
        if (fades)
        {
            _context.PopLayer();
        }
    }

    /// <summary>
    /// Fills the layer's shape with the part of the picture <paramref name="crop"/> names. The
    /// shape is drawn at the origin and moved into place by the world transform, which the
    /// brush follows.
    /// </summary>
    private void DrawLayer(ID2D1BitmapBrush1 brush, int pictureWidth, int pictureHeight, StudioFrameRect destination, StudioFrameRect crop, double radius, StudioCameraShape shape, bool mirror, StudioRenderQuality quality, int rotationDegrees = 0, bool preserveTransform = false)
    {
        var previousTransform = _context.Transform;
        var orientation = StudioVideoOrientation.Transform(pictureWidth, pictureHeight, rotationDegrees);
        if (rotationDegrees is 90 or 270)
        {
            (pictureWidth, pictureHeight) = (pictureHeight, pictureWidth);
        }
        var cropX = (float)(crop.X * pictureWidth);
        var cropY = (float)(crop.Y * pictureHeight);
        var cropWidth = crop.Width * pictureWidth;
        var cropHeight = crop.Height * pictureHeight;
        var scaleX = (float)(destination.Width / cropWidth);
        var scaleY = (float)(destination.Height / cropHeight);

        brush.InterpolationMode1 = quality == StudioRenderQuality.Export ? D2DInterpolationMode.HighQualityCubic : D2DInterpolationMode.Linear;
        brush.Transform = orientation * (mirror
            ? Matrix3x2.CreateTranslation(-cropX - (float)cropWidth, -cropY) * Matrix3x2.CreateScale(-scaleX, scaleY)
            : Matrix3x2.CreateTranslation(-cropX, -cropY) * Matrix3x2.CreateScale(scaleX, scaleY));

        _context.Transform = Matrix3x2.CreateTranslation((float)destination.X, (float)destination.Y) * previousTransform;
        FillShape(destination.Width, destination.Height, radius, shape, brush);
        _context.Transform = preserveTransform ? previousTransform : Matrix3x2.Identity;
    }

    private Source? GetOverlayPicture(StudioProject project, string projectDirectory, string? sourceId)
    {
        _ = project;
        _ = projectDirectory;
        return sourceId is not null && _preparedOverlayPictures.TryGetValue(sourceId, out var picture)
            ? picture
            : null;
    }

    private void PrepareOverlayPictures(StudioProject project, string projectDirectory)
    {
        _preparedOverlayPictures.Clear();
        var activePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var safeProjectDirectory = !StudioProjectFolder.IsLink(projectDirectory);
        foreach (var resolved in _annotations)
        {
            if (resolved.Kind != StudioAnnotationKinds.Image)
            {
                continue;
            }

            if (resolved.MediaSourceId is not { } sourceId)
            {
                continue;
            }

            var source = project.OverlaySources?.FirstOrDefault(candidate => candidate.Id == sourceId);
            if (!safeProjectDirectory || source is null || !StudioProjectJson.IsPlainFileName(source.File))
            {
                _preparedOverlayPictures[sourceId] = null;
                continue;
            }

            var path = Path.Combine(projectDirectory, source.File);
            activePaths.Add(path);
            _preparedOverlayPictures[sourceId] = GetOverlayPicture(path);
        }

        foreach (var path in GetOverlayPictureEvictions(_overlayPictures.Keys.ToArray(), activePaths))
        {
            _overlayPictures[path].Picture?.Dispose();
            _overlayPictures.Remove(path);
        }
    }

    private Source? GetOverlayPicture(string path)
    {
        var now = Environment.TickCount64;
        if (_overlayPictures.TryGetValue(path, out var cached)
            && now - cached.CheckedAt < OverlayImageCheckInterval)
        {
            return cached.Picture;
        }

        long stamp;
        try
        {
            if (StudioProjectFolder.IsLink(path) || !File.Exists(path))
            {
                cached.Picture?.Dispose();
                _overlayPictures[path] = (0, now, null);
                return null;
            }

            var file = new FileInfo(path);
            stamp = Math.Max(1, unchecked(file.LastWriteTimeUtc.Ticks * 31 + file.Length) & long.MaxValue);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            cached.Picture?.Dispose();
            _overlayPictures[path] = (0, now, null);
            return null;
        }
        if (cached.Picture is not null && cached.Stamp == stamp)
        {
            _overlayPictures[path] = (stamp, now, cached.Picture);
            return cached.Picture;
        }
        cached.Picture?.Dispose();

        Source? picture = null;
        if (StudioBackgroundImage.TryDecode(path, 4096, out var pixels, out var width, out var height))
        {
            var bitmap = CreateBitmap(pixels, width, height, D2DAlphaMode.Premultiplied);
            picture = new Source(width, height, Format.B8G8R8A8_UNorm, isArray: false)
            {
                Bitmap = bitmap,
                Brush = _context.CreateBitmapBrush(
                    bitmap,
                    new BitmapBrushProperties1(ExtendMode.Clamp, ExtendMode.Clamp, D2DInterpolationMode.Linear),
                    null),
            };
        }
        _overlayPictures[path] = (stamp, now, picture);
        return picture;
    }

    internal static string[] GetOverlayPictureEvictions(IReadOnlyCollection<string> cachedPaths, IReadOnlySet<string> activePaths)
    {
        var removeCount = Math.Max(0, cachedPaths.Count - Math.Max(8, activePaths.Count));
        return cachedPaths.Where(path => !activePaths.Contains(path)).Take(removeCount).ToArray();
    }

    /// <summary>Fills a shape whose bounding box is (0, 0, width, height).</summary>
    private void FillShape(double width, double height, double radius, StudioCameraShape shape, ID2D1Brush brush)
    {
        var w = (float)width;
        var h = (float)height;
        switch (shape)
        {
            case StudioCameraShape.Circle:
                _context.FillEllipse(new Ellipse(new Vector2(w / 2, h / 2), w / 2, h / 2), brush);
                break;
            case StudioCameraShape.Squircle:
                _context.FillGeometry(GetSquircle(w, h), brush);
                break;
            case StudioCameraShape.RoundedRectangle when radius > 0:
                var r = (float)Math.Min(radius, Math.Min(width, height) / 2);
                _context.FillRoundedRectangle(new RoundedRectangle(new RawRectF(0, 0, w, h), r, r), brush);
                break;
            default:
                _context.FillRectangle(new RawRectF(0, 0, w, h), brush);
                break;
        }
    }

    /// <summary>
    /// A stroke of the border's width (at least one pixel) just inside the camera's shape: the
    /// shape drawn smaller by half the stroke on every side, as the Mac compositor does.
    /// </summary>
    private void DrawCameraBorder(string borderColor, StudioResolvedCamera camera, StudioFrameRect rect)
    {
        if (!(camera.BorderWidth > 0))
        {
            return;
        }

        var stroke = (float)Math.Max(1, camera.BorderWidth);
        var inset = stroke / 2;
        var w = Math.Max(0, (float)rect.Width - stroke);
        var h = Math.Max(0, (float)rect.Height - stroke);
        _brush.Color = ParseColor(borderColor, White);
        _context.Transform = Matrix3x2.CreateTranslation((float)rect.X + inset, (float)rect.Y + inset);
        switch (camera.Shape)
        {
            case StudioCameraShape.Circle:
                _context.DrawEllipse(new Ellipse(new Vector2(w / 2, h / 2), w / 2, h / 2), _brush, stroke);
                break;
            case StudioCameraShape.Squircle:
                _context.DrawGeometry(GetSquircle(w, h), _brush, stroke);
                break;
            case StudioCameraShape.RoundedRectangle when camera.CornerRadius - inset > 0:
                var r = (float)Math.Min(camera.CornerRadius - inset, Math.Min(w, h) / 2);
                _context.DrawRoundedRectangle(new RoundedRectangle(new RawRectF(0, 0, w, h), r, r), _brush, stroke);
                break;
            default:
                _context.DrawRectangle(new RawRectF(0, 0, w, h), _brush, stroke, null!);
                break;
        }

        _context.Transform = Matrix3x2.Identity;
    }

    /// <summary>The superellipse |x/a|^5 + |y/b|^5 = 1 inscribed in (0, 0, width, height), as the 96-point polygon the Mac draws.</summary>
    private ID2D1PathGeometry GetSquircle(float width, float height)
    {
        if (_squircles.TryGetValue((width, height), out var cached))
        {
            return cached;
        }

        if (_squircles.Count >= MaxCachedSquircles)
        {
            foreach (var old in _squircles.Values)
            {
                old.Dispose();
            }

            _squircles.Clear();
        }

        var geometry = _factory.CreatePathGeometry();
        try
        {
            using (var sink = geometry.Open())
            {
                var a = width / 2.0;
                var b = height / 2.0;
                for (var index = 0; index < SquirclePointCount; index++)
                {
                    var theta = Math.PI * 2 * index / SquirclePointCount;
                    var cos = Math.Cos(theta);
                    var sin = Math.Sin(theta);
                    var point = new Vector2(
                        (float)(a + (a * Math.Sign(cos) * Math.Pow(Math.Abs(cos), 2.0 / 5.0))),
                        (float)(b + (b * Math.Sign(sin) * Math.Pow(Math.Abs(sin), 2.0 / 5.0))));
                    if (index == 0)
                    {
                        sink.BeginFigure(point, FigureBegin.Filled);
                    }
                    else
                    {
                        sink.AddLine(point);
                    }
                }

                sink.EndFigure(FigureEnd.Closed);
                sink.Close();
            }

            _squircles[(width, height)] = geometry;
            return geometry;
        }
        catch
        {
            geometry.Dispose();
            throw;
        }
    }

    // Overlays

    /// <summary>
    /// What the clicks showing at <paramref name="time"/> draw, in the project's click style,
    /// clipped to the screen card. A clip is set up only when an effect reaches the card's
    /// edge, and the costly kind, a layer with the card's rounded outline as its mask, only
    /// when the card has round corners.
    /// </summary>
    private void DrawClickEffects(StudioProject project, StudioEvents events, double time, StudioResolvedScreen screen, StudioFrameRect card)
    {
        var overlay = project.Overlays.Clicks;
        if (!overlay.Enabled || events.Clicks is not { Length: > 0 } clicks)
        {
            return;
        }

        _clickPrimitives.Clear();
        foreach (var click in clicks)
        {
            StudioRenderingMath.TryComputeClickEffect(click, time, events, project, screen, _clickPrimitives);
        }

        if (_clickPrimitives.Count == 0)
        {
            return;
        }

        float left = float.MaxValue, top = float.MaxValue, right = float.MinValue, bottom = float.MinValue;
        foreach (var primitive in _clickPrimitives)
        {
            primitive.GetReach(out var reachLeft, out var reachTop, out var reachRight, out var reachBottom);
            left = Math.Min(left, (float)reachLeft);
            top = Math.Min(top, (float)reachTop);
            right = Math.Max(right, (float)reachRight);
            bottom = Math.Max(bottom, (float)reachBottom);
        }

        var cardRect = new RawRectF((float)card.X, (float)card.Y, (float)(card.X + card.Width), (float)(card.Y + card.Height));
        var radius = (float)Math.Min(screen.CornerRadius, Math.Min(card.Width, card.Height) / 2);

        // Inside the card and clear of its rounded corners, an effect needs no clip at all.
        var inset = Math.Max(0, radius);
        var clear = left >= cardRect.Left + inset && top >= cardRect.Top + inset && right <= cardRect.Right - inset && bottom <= cardRect.Bottom - inset;
        ID2D1RoundedRectangleGeometry? mask = null;
        var clipped = false;
        try
        {
            if (!clear && radius > 0)
            {
                mask = _factory.CreateRoundedRectangleGeometry(new RoundedRectangle(cardRect, radius, radius));
                var parameters = new LayerParameters1
                {
                    ContentBounds = new RawRectF(Math.Max(left, cardRect.Left), Math.Max(top, cardRect.Top), Math.Min(right, cardRect.Right), Math.Min(bottom, cardRect.Bottom)),
                    GeometricMask = mask,
                    MaskAntialiasMode = AntialiasMode.PerPrimitive,
                    MaskTransform = Matrix3x2.Identity,
                    Opacity = 1,
                    OpacityBrush = null,
                    LayerOptions = LayerOptions1.None,
                };
                _context.PushLayer(parameters, null!);
            }
            else if (!clear)
            {
                _context.PushAxisAlignedClip(cardRect, AntialiasMode.Aliased);
                clipped = true;
            }

            var color = ParseColor(overlay.Color, White);
            foreach (var primitive in _clickPrimitives)
            {
                DrawClickPrimitive(primitive, color);
            }
        }
        finally
        {
            if (mask is not null)
            {
                _context.PopLayer();
                mask.Dispose();
            }
            else if (clipped)
            {
                _context.PopAxisAlignedClip();
            }
        }
    }

    private void DrawClickPrimitive(in StudioClickPrimitive primitive, Color4 color)
    {
        var alpha = color.A * (float)primitive.Alpha;
        var center = new Vector2((float)primitive.X, (float)primitive.Y);
        switch (primitive.Kind)
        {
            case StudioClickPrimitiveKind.Ring:
                _brush.Color = new Color4(color.R, color.G, color.B, alpha);
                _context.DrawEllipse(new Ellipse(center, (float)primitive.Radius, (float)primitive.Radius), _brush, (float)primitive.StrokeWidth);
                break;
            case StudioClickPrimitiveKind.Disc:
                _brush.Color = new Color4(color.R, color.G, color.B, alpha);
                _context.FillEllipse(new Ellipse(center, (float)primitive.Radius, (float)primitive.Radius), _brush);
                break;
            case StudioClickPrimitiveKind.Line:
                _brush.Color = new Color4(color.R, color.G, color.B, alpha);
                _context.DrawLine(center, new Vector2((float)primitive.X2, (float)primitive.Y2), _brush, (float)primitive.StrokeWidth, GetRoundStroke());
                break;
            default:
                var (red, green, blue) = StudioClickEffects.RotateHue(color.R, color.G, color.B, primitive.HueDegrees);
                _brush.Color = new Color4((float)red, (float)green, (float)blue, alpha);
                var halfWidth = (float)(primitive.Width / 2);
                var halfHeight = (float)(primitive.Height / 2);
                _context.Transform = Matrix3x2.CreateRotation((float)primitive.Rotation, center);
                try
                {
                    _context.FillRectangle(new RawRectF(center.X - halfWidth, center.Y - halfHeight, center.X + halfWidth, center.Y + halfHeight), _brush);
                }
                finally
                {
                    _context.Transform = Matrix3x2.Identity;
                }

                break;
        }
    }

    /// <summary>The badge normal recordings get, in the same corner.</summary>
    private void DrawBranding(int width, int height)
    {
        if (_badgeBuiltForHeight != height)
        {
            _badge?.Dispose();
            _badge = null;
            _badgeBuiltForHeight = height;
            if (_branding.TryGetBadge(height, out var straight, out var badgeWidth, out var badgeHeight, out var margin))
            {
                // The compositor keeps the array it returns, so premultiply a copy.
                var premultiplied = (byte[])straight.Clone();
                for (var index = 0; index + 3 < premultiplied.Length; index += 4)
                {
                    var alpha = premultiplied[index + 3];
                    premultiplied[index] = (byte)(premultiplied[index] * alpha / 255);
                    premultiplied[index + 1] = (byte)(premultiplied[index + 1] * alpha / 255);
                    premultiplied[index + 2] = (byte)(premultiplied[index + 2] * alpha / 255);
                }

                _badge = CreateBitmap(premultiplied, badgeWidth, badgeHeight, D2DAlphaMode.Premultiplied);
                _badgeWidth = badgeWidth;
                _badgeHeight = badgeHeight;
                _badgeMargin = margin;
            }
        }

        if (_badge is not null)
        {
            _context.DrawBitmap(
                _badge,
                new RawRectF(width - _badgeWidth - _badgeMargin, height - _badgeHeight - _badgeMargin, width - _badgeMargin, height - _badgeMargin),
                1f,
                BitmapInterpolationMode.Linear,
                null);
        }
    }

    // Helpers

    /// <summary>Runs <paramref name="draw"/> between BeginDraw and EndDraw on <paramref name="target"/>. For caches, not for every frame.</summary>
    private void DrawInto(ID2D1Image target, Action draw)
    {
        _context.Target = target;
        var began = false;
        try
        {
            _context.BeginDraw();
            began = true;
            _context.Transform = Matrix3x2.Identity;
            draw();
            _context.Transform = Matrix3x2.Identity;
            _context.EndDraw().CheckError();
            began = false;
        }
        finally
        {
            if (began)
            {
                EndDrawQuietly();
            }

            _context.Target = null;
        }
    }

    private void EndDrawQuietly()
    {
        try
        {
            _context.Transform = Matrix3x2.Identity;
            _context.EndDraw();
        }
        catch (SharpGenException)
        {
            // The failure that brought us here is the one to report.
        }
    }

    private ID2D1Bitmap1 CreateLayerBitmap(int width, int height) =>
        _context.CreateBitmap(new SizeI(width, height), nint.Zero, 0, new BitmapProperties1(new D2DPixelFormat(Format.B8G8R8A8_UNorm, D2DAlphaMode.Premultiplied), 96, 96, BitmapOptions.Target));

    private unsafe ID2D1Bitmap1 CreateBitmap(byte[] bgra, int width, int height, D2DAlphaMode alpha)
    {
        fixed (byte* pixels = bgra)
        {
            return _context.CreateBitmap(new SizeI(width, height), (nint)pixels, (uint)(width * 4), new BitmapProperties1(new D2DPixelFormat(Format.B8G8R8A8_UNorm, alpha), 96, 96, BitmapOptions.None));
        }
    }

    private static bool IsDrawable(StudioFrameRect rect, StudioFrameRect source) =>
        double.IsFinite(rect.X) && double.IsFinite(rect.Y) && double.IsFinite(rect.Width) && double.IsFinite(rect.Height)
        && rect.Width > 0 && rect.Height > 0
        && double.IsFinite(source.X) && double.IsFinite(source.Y) && source.Width > 0 && source.Height > 0
        && double.IsFinite(source.Width) && double.IsFinite(source.Height);

    /// <summary>The rectangle with its edges moved to the nearest whole pixel, and at least one pixel in size.</summary>
    internal static StudioFrameRect PixelAlign(StudioFrameRect rect)
    {
        var left = Math.Round(rect.X, MidpointRounding.AwayFromZero);
        var top = Math.Round(rect.Y, MidpointRounding.AwayFromZero);
        var right = Math.Round(rect.X + rect.Width, MidpointRounding.AwayFromZero);
        var bottom = Math.Round(rect.Y + rect.Height, MidpointRounding.AwayFromZero);
        return new StudioFrameRect(left, top, Math.Max(1, right - left), Math.Max(1, bottom - top));
    }

    /// <summary>Parses <c>#RRGGBB</c> or <c>#RRGGBBAA</c> to a colour with straight alpha.</summary>
    internal static Color4 ParseColor(string? hex, Color4 fallback)
    {
        var text = hex.AsSpan().Trim();
        if (text.StartsWith("#"))
        {
            text = text[1..];
        }

        if (text.Length is not (6 or 8) || !uint.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value))
        {
            return fallback;
        }

        if (text.Length == 6)
        {
            value = (value << 8) | 0xFF;
        }

        return new Color4(((value >> 24) & 0xFF) / 255f, ((value >> 16) & 0xFF) / 255f, ((value >> 8) & 0xFF) / 255f, (value & 0xFF) / 255f);
    }

    /// <summary>A background colour with alpha is that colour over black: the video itself is opaque.</summary>
    private static Color4 OverBlack(Color4 color) => new(color.R * color.A, color.G * color.A, color.B * color.A, 1);

    private static StudioDeviceLostException Lost(Exception ex) =>
        new("The Studio rendering device was lost and must be rebuilt.", ex);

    private readonly record struct Card(StudioFrameRect Rect, double Radius, StudioResolvedShadow Shadow);

    private readonly record struct UnderlayKey(int Width, int Height, StudioBackgroundStyle Style, string? Primary, string? Secondary, double GradientDirectionDegrees, string? ImagePath, long ImageStamp, Card? Card);

    private readonly record struct ShadowKey(double Width, double Height, double Radius, StudioCameraShape Shape, StudioResolvedShadow Shadow);

    private sealed class CachedShadow : IDisposable
    {
        public ID2D1Bitmap1? Bitmap { get; set; }

        public ShadowKey Key { get; set; }

        public float Margin { get; set; }

        public void Dispose()
        {
            Bitmap?.Dispose();
            Bitmap = null;
        }
    }

    /// <summary>A texture the renderer samples: someone else's, or its own copy of a padded picture.</summary>
    private sealed class Source(int width, int height, Format format, bool isArray) : IDisposable
    {
        public int Width { get; } = width;

        public int Height { get; } = height;

        public Format Format { get; } = format;

        public bool IsArray { get; } = isArray;

        public ID3D11Texture2D? OwnTexture { get; init; }

        public ID2D1Bitmap1? Bitmap { get; set; }

        public ID2D1BitmapBrush1? Brush { get; set; }

        public void Dispose()
        {
            Brush?.Dispose();
            Bitmap?.Dispose();
            OwnTexture?.Dispose();
        }
    }
}
