using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("TinyClips.Core.Tests")]

// The Studio check tools (windows\tools) read counters that pixels cannot show, force the preview's
// players mute, and simulate a lost device. None of that belongs in the public surface.
[assembly: InternalsVisibleTo("StudioRenderCheck")]
[assembly: InternalsVisibleTo("StudioPreviewCheck")]
[assembly: InternalsVisibleTo("StudioWindowCheck")]

// HdrCaptureCheck compares the 8-bit WGC capture with ScreenCaptureService on an HDR display, using
// WgcInterop and the display HDR query directly.
[assembly: InternalsVisibleTo("HdrCaptureCheck")]

// RecordingBenchmark --force-fp16 overrides the display HDR query to measure the HDR recording path
// on an SDR display.
[assembly: InternalsVisibleTo("RecordingBenchmark")]
