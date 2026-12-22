namespace TinyClips.Core.Studio.Rendering;

/// <summary>Streaming, interleaved PCM cleanup. One instance belongs to one source track.</summary>
internal sealed class StudioVoiceCleanupProcessor(int sampleRate, int channels)
{
    private readonly Denoiser[] _noise = Enumerable.Range(0, channels).Select(_ => new Denoiser(sampleRate)).ToArray();
    private readonly float _envelopeRate = Coefficient(0.05, sampleRate);
    private readonly float _attack = Coefficient(0.03, sampleRate, 64);
    private readonly float _release = Coefficient(0.4, sampleRate, 64);
    private float _power, _gainDb, _step;
    private float _gain = 1, _floor = -120, _limiter = 1;
    private int _position;
    private bool _reduce, _level;

    private static float Coefficient(double seconds, int rate, int samples = 1) =>
        (float)Math.Exp(-samples / (seconds * rate));

    public void Reset()
    {
        foreach (var channel in _noise) channel.Reset();
        _power = _gainDb = _step = 0;
        _gain = _limiter = 1;
        _floor = -120;
        _position = 0;
    }

    public void Process(ReadOnlySpan<short> input, Span<float> output, StudioVoiceCleanup? settings)
    {
        var reduce = settings?.ReduceNoise == true;
        var level = settings?.LevelVoice == true;
        if (reduce != _reduce || level != _level) Reset();
        _reduce = reduce;
        _level = level;

        for (var i = 0; i < input.Length; i += channels)
        {
            float square = 0, peak = 0;
            for (var channel = 0; channel < channels; channel++)
            {
                var sample = input[i + channel] / 32768f;
                if (reduce) sample = _noise[channel].Next(sample, (float)settings!.NoiseStrength);
                output[i + channel] = sample;
                square += sample * sample;
                peak = Math.Max(peak, Math.Abs(sample));
            }
            if (!level) continue;

            if (_position == 0)
            {
                var db = 10 * MathF.Log10(Math.Max(_power, 1e-12f));
                _floor = Math.Min(db, _floor + 64f / sampleRate);
                if (db > -55 && db > _floor + 8)
                {
                    var target = Math.Clamp(-20 - db, -10, 18) * (float)settings!.LevelStrength;
                    var rate = target < _gainDb ? _attack : _release;
                    _gainDb = rate * _gainDb + (1 - rate) * target;
                }
                _step = (MathF.Pow(10, _gainDb / 20) - _gain) / 64;
            }
            _position = (_position + 1) % 64;
            _power = _envelopeRate * _power + (1 - _envelopeRate) * square / channels;
            _gain += _step;
            var limited = peak * _gain;
            _limiter = Math.Min(limited > 0.89125f ? 0.89125f / limited : 1,
                _envelopeRate * _limiter + (1 - _envelopeRate));
            for (var channel = 0; channel < channels; channel++)
                output[i + channel] *= _gain * _limiter;
        }
    }

    private sealed class Denoiser(int sampleRate)
    {
        private const int Size = 512;
        private const int Hop = 128;
        private const int Bins = Size / 2 + 1;
        private static readonly float[] Window = Enumerable.Range(0, Size).Select(i => MathF.Sin(MathF.PI * i / Size)).ToArray();
        private static readonly float[] Cos = Enumerable.Range(0, Size / 2).Select(i => MathF.Cos(2 * MathF.PI * i / Size)).ToArray();
        private static readonly float[] Sin = Enumerable.Range(0, Size / 2).Select(i => MathF.Sin(2 * MathF.PI * i / Size)).ToArray();
        private static readonly int[] Reversed = Enumerable.Range(0, Size).Select(i =>
        {
            var reversed = 0;
            for (var bits = Size; bits > 1; bits >>= 1, i >>= 1) reversed = (reversed << 1) | (i & 1);
            return reversed;
        }).ToArray();

        private readonly float[] _input = new float[Size], _accumulator = new float[Size], _output = new float[Hop];
        private readonly float[] _real = new float[Size], _imaginary = new float[Size];
        private readonly float[] _smooth = new float[Bins], _floor = new float[Bins], _gain = new float[Bins];
        private readonly float _smoothRate = Coefficient(0.08, sampleRate, Hop);
        private readonly float _fastRise = MathF.Pow(10, 8f * Hop / sampleRate);
        private readonly float _slowRise = MathF.Pow(10, 0.3f * Hop / sampleRate);
        private int _position, _frames;

        public void Reset()
        {
            Array.Clear(_input);
            Array.Clear(_accumulator);
            Array.Clear(_output);
            _position = _frames = 0;
        }

        public float Next(float sample, float strength)
        {
            _input[Size - Hop + _position] = sample;
            var output = _output[_position++];
            if (_position == Hop)
            {
                _position = 0;
                Analyze(strength);
            }
            return output;
        }

        private void Analyze(float strength)
        {
            for (var i = 0; i < Size; i++) _real[i] = _input[i] * Window[i];
            Array.Clear(_imaginary);
            Transform(inverse: false);
            var minimumGain = MathF.Pow(10, (-6 - 18 * strength) / 20);
            var subtraction = 1.5f * (1 + 2 * strength);
            var rise = _frames < sampleRate / (4 * Hop) ? _fastRise : _slowRise;
            for (var i = 0; i < Bins; i++)
            {
                var power = _real[i] * _real[i] + _imaginary[i] * _imaginary[i];
                _smooth[i] = _frames == 0 ? power : _smoothRate * _smooth[i] + (1 - _smoothRate) * power;
                _floor[i] = _frames == 0 ? power : Math.Min(_smooth[i], Math.Max(1e-20f, _floor[i]) * rise);
                var gain = Math.Max(minimumGain, MathF.Sqrt(Math.Max(0, 1 - subtraction * _floor[i] / Math.Max(1e-20f, power))));
                var previous = _frames == 0 ? 1 : _gain[i];
                _gain[i] = gain >= previous ? gain : (gain + previous) * 0.5f;
            }
            // After a cut, sustained voiced harmonics may be present before the first noise estimate.
            for (var i = 3; i <= Math.Min(Bins - 4, 4000 * Size / sampleRate); i++)
            {
                var peak = _smooth[i];
                var neighborhood = Math.Max(_smooth[i - 3], _smooth[i + 3]);
                if (peak >= _smooth[i - 1] && peak >= _smooth[i + 1] && peak > 8 * Math.Max(neighborhood, 1e-12f))
                {
                    for (var adjacent = i - 1; adjacent <= i + 1; adjacent++)
                        _gain[adjacent] = Math.Max(0.9f, _gain[adjacent]);
                }
            }
            for (var i = 0; i < Size; i++)
            {
                var bin = Math.Min(i, Size - i);
                var gain = (_gain[Math.Max(0, bin - 1)] + 2 * _gain[bin] + _gain[Math.Min(Bins - 1, bin + 1)]) * 0.25f;
                _real[i] *= gain;
                _imaginary[i] *= gain;
            }
            Transform(inverse: true);
            for (var i = 0; i < Size; i++) _accumulator[i] += _real[i] * Window[i] / (2 * Size);
            _accumulator.AsSpan(0, Hop).CopyTo(_output);
            _accumulator.AsSpan(Hop).CopyTo(_accumulator);
            _accumulator.AsSpan(Size - Hop).Clear();
            _input.AsSpan(Hop).CopyTo(_input);
            if (_frames < int.MaxValue) _frames++;
        }

        private void Transform(bool inverse)
        {
            for (var i = 0; i < Size; i++)
            {
                var reverse = Reversed[i];
                if (reverse <= i) continue;
                (_real[i], _real[reverse]) = (_real[reverse], _real[i]);
                (_imaginary[i], _imaginary[reverse]) = (_imaginary[reverse], _imaginary[i]);
            }
            for (var width = 2; width <= Size; width *= 2)
            {
                var half = width / 2;
                for (var start = 0; start < Size; start += width)
                for (var i = 0; i < half; i++)
                {
                    var a = start + i;
                    var b = a + half;
                    var twiddle = i * (Size / width);
                    var sine = inverse ? Sin[twiddle] : -Sin[twiddle];
                    var re = _real[b] * Cos[twiddle] - _imaginary[b] * sine;
                    var im = _real[b] * sine + _imaginary[b] * Cos[twiddle];
                    _real[b] = _real[a] - re;
                    _imaginary[b] = _imaginary[a] - im;
                    _real[a] += re;
                    _imaginary[a] += im;
                }
            }
        }
    }
}
