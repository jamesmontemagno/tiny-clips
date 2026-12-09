using System.Buffers.Binary;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace TinyClips.Core.Capture;

public readonly record struct MicrophoneInputReading(double Level, string Status, bool Failed = false);

/// <summary>Measures microphone input without a recording writer or retained audio buffers.</summary>
public sealed class MicrophoneInputMonitor : IDisposable
{
    private readonly Func<IAudioCaptureSource> _createSource;
    private readonly TimeProvider _clock;
    private readonly object _gate = new();
    private IAudioCaptureSource? _source;
    private long _lastPacket;
    private long _lastSignal;
    private bool _receivedPacket;
    private double _level;
    private string? _error;

    public MicrophoneInputMonitor(string deviceId)
        : this(() => CreateSource(deviceId), TimeProvider.System)
    {
    }

    internal MicrophoneInputMonitor(Func<IAudioCaptureSource> createSource, TimeProvider clock)
    {
        _createSource = createSource;
        _clock = clock;
    }

    public void Start()
    {
        if (_source is not null)
        {
            throw new InvalidOperationException("Microphone preview is already started.");
        }

        var source = _createSource();
        try
        {
            ValidateFormat(source.WaveFormat);
            lock (_gate)
            {
                _lastPacket = _lastSignal = _clock.GetTimestamp();
                _receivedPacket = false;
                _level = 0;
                _error = null;
                _source = source;
            }
            source.DataAvailable += OnDataAvailable;
            source.Start(waitForStartup: true);
        }
        catch
        {
            lock (_gate)
            {
                _source = null;
            }
            source.DataAvailable -= OnDataAvailable;
            source.Dispose();
            throw;
        }
    }

    public MicrophoneInputReading Read()
    {
        lock (_gate)
        {
            var now = _clock.GetTimestamp();
            if (_error is not null)
            {
                return new(0, _error, true);
            }

            if (_source?.IsRunning != true || _clock.GetElapsedTime(_lastPacket, now).TotalSeconds >= 2)
            {
                return new(0, "Microphone unavailable. Check its connection or choose another input.", true);
            }

            if (!_receivedPacket)
            {
                return new(0, "Starting microphone…");
            }

            var quiet = _clock.GetElapsedTime(_lastSignal, now).TotalSeconds >= 3;
            var level = _level;
            _level *= 0.75;
            return new(level, quiet ? "No input detected" : "Listening");
        }
    }

    private void OnDataAvailable(byte[] data, int count, TimeSpan timestamp, bool discontinuity)
    {
        lock (_gate)
        {
            if (_source is not { } source)
            {
                return;
            }

            var format = source.WaveFormat;
            var bytesPerSample = format.BitsPerSample / 8;
            if (count < 0 || count > data.Length || count % format.BlockAlign != 0)
            {
                _error = "Microphone data couldn't be read. Choose another input.";
                return;
            }

            double squares = 0;
            // Recording keeps only channels 0 and 1 (AudioCaptureService.ToStereo48k), so measure the same.
            var measuredChannels = Math.Min(format.Channels, 2);
            var samples = 0;
            for (var frame = 0; frame < count; frame += format.BlockAlign)
            {
                for (var channel = 0; channel < measuredChannels; channel++)
                {
                    var sample = DecodeSample(data.AsSpan(frame + channel * bytesPerSample, bytesPerSample), format);
                    if (!double.IsFinite(sample))
                    {
                        _error = "Microphone data couldn't be read. Choose another input.";
                        return;
                    }

                    squares += sample * sample;
                    samples++;
                }
            }

            var rms = samples == 0 ? 0 : Math.Sqrt(squares / samples);
            var now = _clock.GetTimestamp();
            _lastPacket = now;
            _receivedPacket = true;
            if (rms > 0.00316227766) // -50 dBFS; quiet input is not a device failure.
            {
                _lastSignal = now;
            }

            var normalized = rms > 0 ? Math.Clamp((20 * Math.Log10(rms) + 60) / 60, 0, 1) : 0;
            _level = Math.Max(_level, normalized);
        }
    }

    private static double DecodeSample(ReadOnlySpan<byte> sample, WaveFormat format) =>
        format.Encoding == WaveFormatEncoding.IeeeFloat
            ? BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(sample))
            : format.BitsPerSample switch
            {
                16 => BinaryPrimitives.ReadInt16LittleEndian(sample) / 32768.0,
                24 => ((sample[0] | sample[1] << 8 | sample[2] << 16) << 8 >> 8) / 8388608.0,
                32 => BinaryPrimitives.ReadInt32LittleEndian(sample) / 2147483648.0,
                _ => throw new NotSupportedException("Unsupported microphone sample format."),
            };

    private static void ValidateFormat(WaveFormat format)
    {
        if (format.Channels < 1 || format.BlockAlign < 1
            || format.BlockAlign != format.Channels * (format.BitsPerSample / 8)
            || !(format.Encoding == WaveFormatEncoding.IeeeFloat && format.BitsPerSample == 32
                || format.Encoding == WaveFormatEncoding.Pcm && format.BitsPerSample is 16 or 24 or 32))
        {
            throw new NotSupportedException("This microphone's audio format isn't supported for input preview.");
        }
    }

    private static IAudioCaptureSource CreateSource(string deviceId)
    {
        using var enumerator = new MMDeviceEnumerator();
        var device = string.IsNullOrEmpty(deviceId)
            ? enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console)
            : enumerator.GetDevice(deviceId);
        try
        {
            return new TimestampedWasapiCapture(device, isLoopback: false);
        }
        catch
        {
            device.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        IAudioCaptureSource? source;
        lock (_gate)
        {
            source = _source;
            _source = null;
            _level = 0;
        }

        if (source is not null)
        {
            source.DataAvailable -= OnDataAvailable;
            source.Dispose();
        }
    }
}
