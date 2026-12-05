using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Dendrite.Audio;

/// <summary>
/// Plays the sound being worked on. The whole file is held in memory as
/// floats, so looping is seamless and starting is instant. Pitch preview is
/// live: a phase-vocoder pitch shifter sits between the sound and the output,
/// and changing it never touches the file. At zero semitones the shifter is
/// bypassed entirely, so the sound you hear by default is the file itself.
/// </summary>
public sealed class Player : IDisposable
{
    private readonly object _gate = new();
    private WasapiOut? _out;
    private float[] _samples = Array.Empty<float>();
    private WaveFormat _format = WaveFormat.CreateIeeeFloatWaveFormat(44100, 2);
    private Source? _source;
    private SmbPitchShiftingSampleProvider? _shifter;
    private double _semitones;

    /// <summary>Raised on the audio thread when a non-looping play reaches the end.</summary>
    public event Action? Ended;

    /// <summary>Raised on the audio thread when playback fails, with a sentence fit to speak.</summary>
    public event Action<string>? Failed;

    public bool IsPlaying { get; private set; }
    public bool IsLooping { get; private set; }
    public WaveFormat Format => _format;
    public double Seconds => _samples.Length / (double)Math.Max(1, _format.Channels) / _format.SampleRate;

    /// <summary>Where the last play stopped, in seconds; auditions start here.</summary>
    public double LastPosition { get; private set; }

    /// <summary>The live pitch preview, in semitones. Applies at once, even mid-play.</summary>
    public double Semitones
    {
        get => _semitones;
        set
        {
            _semitones = Math.Clamp(value, -24, 24);
            var s = _shifter;
            if (s != null) s.PitchFactor = (float)Math.Pow(2, _semitones / 12.0);
        }
    }

    /// <summary>Reads a file into memory. Stops any playback first.</summary>
    public void Load(string path)
    {
        Stop();
        var (samples, format) = Read(path);
        lock (_gate)
        {
            _samples = samples;
            _format = format;
            LastPosition = 0;
            Peak = PeakOf(samples, out var broken);
            BrokenSamples = broken;
            _gain = SafeGain(Peak);
        }
    }

    /// <summary>
    /// The loaded sound's loudest sample. CDP writes float files, which can go
    /// far past full scale (1.0): a resonator at full feedback easily does.
    /// </summary>
    public float Peak { get; private set; }

    /// <summary>How far the loaded sound is turned down for playback, in decibels; 0 when it's safe as it is.</summary>
    public double SafetyCutDb => _gain >= 1 ? 0 : -20 * Math.Log10(_gain);

    private float _gain = 1;

    /// <summary>
    /// Ear protection, not taste: anything peaking over full scale plays with
    /// its peak brought down to just under it. The file is never changed, so
    /// the slag stays slag; only what reaches your ears is limited.
    /// </summary>
    private static float SafeGain(float peak) => peak > 1f ? 0.95f / peak : 1f;

    /// <summary>How many samples of the loaded sound aren't numbers at all (NaN or infinity). They play as silence.</summary>
    public int BrokenSamples { get; private set; }

    /// <summary>
    /// The loudest real sample. Broken ones (NaN, infinity) are left out: they
    /// play as silence anyway, and one infinity counted here once turned a
    /// whole Grain reverb version silent.
    /// </summary>
    private static float PeakOf(float[] samples) => PeakOf(samples, out _);

    private static float PeakOf(float[] samples, out int broken)
    {
        var peak = 0f;
        broken = 0;
        foreach (var s in samples)
        {
            if (!float.IsFinite(s)) { broken++; continue; }
            var a = Math.Abs(s);
            if (a > peak) peak = a;
        }
        return peak;
    }

    public static (float[] Samples, WaveFormat Format) Read(string path)
    {
        using var reader = new AudioFileReader(path);
        var list = new List<float>((int)Math.Min(int.MaxValue, reader.Length / 4));
        var buf = new float[reader.WaveFormat.SampleRate * reader.WaveFormat.Channels];
        int n;
        while ((n = reader.Read(buf, 0, buf.Length)) > 0)
            for (var i = 0; i < n; i++) list.Add(buf[i]);
        return (list.ToArray(), reader.WaveFormat);
    }

    /// <summary>
    /// Writes up to <paramref name="seconds"/> of the loaded sound, from where
    /// the last play stopped, to a float WAV: the material auditions work on.
    /// If less than a second is left after that point, it starts from the top.
    /// </summary>
    public void WriteExcerpt(string path, double seconds)
    {
        float[] data;
        WaveFormat format;
        double start;
        lock (_gate) { data = _samples; format = _format; start = LastPosition; }
        if (Seconds - start < 1) start = 0;
        var ch = format.Channels;
        var from = (int)(start * format.SampleRate) * ch;
        var count = Math.Min(data.Length - from, (int)(seconds * format.SampleRate) * ch);
        using var w = new WaveFileWriter(path, WaveFormat.CreateIeeeFloatWaveFormat(format.SampleRate, ch));
        w.WriteSamples(data, from, Math.Max(0, count));
    }

    /// <summary>Plays the loaded sound from the start, once or round and round.</summary>
    public void Play(bool loop) => PlayRange(0, Seconds, loop);

    /// <summary>
    /// Plays part of the loaded sound, from and to in seconds, once or looped
    /// within that part. Position follows it, so marks can be set while it plays.
    /// </summary>
    public void PlayRange(double from, double to, bool loop) =>
        PlayBuffer(_samples, _format, loop, trackPosition: true, from, to, _gain);

    /// <summary>
    /// A short listen to part of the loaded sound (after nudging a mark) that
    /// leaves Position alone, so the next mark you set isn't moved by it.
    /// </summary>
    public void Preview(double from, double to) =>
        PlayBuffer(_samples, _format, loop: false, trackPosition: false, from, to, _gain);

    /// <summary>
    /// Scrubbing: plays a slice starting at a point and leaves the cursor
    /// (LastPosition) at that point, not at the slice's end, so each arrow
    /// press steps on from where you are and a mark set next lands right there.
    /// </summary>
    public void Scrub(double at, double length)
    {
        at = Math.Clamp(at, 0, Seconds);
        Preview(at, Math.Min(Seconds, at + length));
        LastPosition = at;
    }

    /// <summary>Moves the cursor without touching what's sounding (a scrub slice keeps playing).</summary>
    public void MoveCursor(double at)
    {
        lock (_gate)
        {
            if (_source != null) return; // a real play owns the position; Stop it first
            LastPosition = Math.Clamp(at, 0, Seconds);
        }
    }

    private double _playFrom, _playTo;
    private bool _playLoop;

    /// <summary>
    /// Where you are in the sound, in seconds. While playing, it's the point
    /// the speakers have actually reached, asked of the device, so it trails
    /// the samples already handed to the output buffer just as your ear does.
    /// When stopped, it's where the last play stopped.
    /// </summary>
    public double Position
    {
        get
        {
            lock (_gate)
            {
                var o = _out;
                var s = _source;
                if (o == null || s == null) return LastPosition;
                double played;
                try { played = o.GetPosition() / (double)o.OutputWaveFormat.AverageBytesPerSecond; }
                catch { return s.PositionSeconds; }
                var len = _playTo - _playFrom;
                if (len <= 0) return _playFrom;
                return _playLoop ? _playFrom + played % len : Math.Min(_playFrom + played, _playTo);
            }
        }
    }

    /// <summary>Plays some other file once (an audition), leaving the loaded sound as it is.</summary>
    public void PlayFile(string path)
    {
        var (samples, format) = Read(path);
        PlayBuffer(samples, format, loop: false, trackPosition: false, 0, double.MaxValue, SafeGain(PeakOf(samples)));
    }

    private void PlayBuffer(float[] samples, WaveFormat format, bool loop, bool trackPosition, double from, double to, float gain)
    {
        Stop();
        lock (_gate)
        {
            if (samples.Length == 0) return;
            var ch = format.Channels;
            var frames = samples.Length / ch;
            var fromFrame = (int)Math.Clamp(from * format.SampleRate, 0, frames);
            var toFrame = (int)Math.Clamp(Math.Min(to * format.SampleRate, frames), fromFrame, frames);
            if (toFrame - fromFrame < 1) return;
            var source = new Source(samples, format, loop, fromFrame * ch, toFrame * ch, gain);
            _playFrom = fromFrame / (double)format.SampleRate;
            _playTo = toFrame / (double)format.SampleRate;
            _playLoop = loop;
            var shifter = new SmbPitchShiftingSampleProvider(source) { PitchFactor = (float)Math.Pow(2, _semitones / 12.0) };
            ISampleProvider chain = new Bypass(source, shifter, () => _semitones == 0);

            // Match the speakers' own format before WasapiOut sees the sound. Left
            // to itself, WasapiOut in shared mode played silence when the file's
            // rate (often 44100) differed from the device's (often 48000).
            var device = new MMDeviceEnumerator().GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            var mix = device.AudioClient.MixFormat;
            if (chain.WaveFormat.Channels == 1 && mix.Channels >= 2) chain = new MonoToStereoSampleProvider(chain);
            else if (chain.WaveFormat.Channels == 2 && mix.Channels == 1) chain = new StereoToMonoSampleProvider(chain);
            if (chain.WaveFormat.SampleRate != mix.SampleRate) chain = new WdlResamplingSampleProvider(chain, mix.SampleRate);

            var output = new WasapiOut(device, AudioClientShareMode.Shared, useEventSync: true, latency: 100);
            output.Init(chain);
            Log.Write($"play: loop={loop} file {format} -> device '{device.FriendlyName}' {mix}, chain {chain.WaveFormat}, semitones {_semitones}");
            // WasapiOut stops by itself when the source returns 0 samples.
            output.PlaybackStopped += (_, e) =>
            {
                Log.Write($"playback stopped: finished={source.Finished} pos={source.PositionSeconds:0.00}s exception={e.Exception?.ToString() ?? "none"}");
                if (e.Exception != null) Failed?.Invoke("Playback stopped: " + e.Exception.Message);
                if (!loop && source.Finished) OnEnded();
            };
            output.Play();
            // A second in, say where playback has got to: 0 means no sound reached the device.
            _ = Task.Delay(1000).ContinueWith(_ =>
                Log.Write($"one second in: state={output.PlaybackState} pos={source.PositionSeconds:0.00}s"));

            _out = output;
            _source = trackPosition ? source : null;
            _shifter = shifter;
            IsPlaying = true;
            IsLooping = loop;
        }
    }

    private void OnEnded()
    {
        lock (_gate)
        {
            IsPlaying = false;
            IsLooping = false;
        }
        Ended?.Invoke();
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (_source != null)
                LastPosition = _source.Finished ? 0 : Position; // lock is re-entrant on this thread
            var o = _out;
            _out = null;
            _source = null;
            _shifter = null;
            IsPlaying = false;
            IsLooping = false;
            if (o != null)
            {
                try { o.Stop(); } catch { }
                o.Dispose();
            }
        }
    }

    public void Dispose() => Stop();

    /// <summary>The in-memory sound, read once or looped with no gap at the seam.</summary>
    private sealed class Source : ISampleProvider
    {
        private readonly float[] _data;
        private readonly bool _loop;
        private readonly int _from, _to;
        private readonly float _gain;
        private int _pos;

        /// <summary>from and to index the interleaved samples, on frame boundaries.</summary>
        public Source(float[] data, WaveFormat format, bool loop, int from, int to, float gain)
        {
            _gain = gain;
            _data = data;
            WaveFormat = format;
            _loop = loop;
            _from = from;
            _to = to;
            _pos = from;
        }
        public WaveFormat WaveFormat { get; }
        public bool Finished { get; private set; }
        public double PositionSeconds => _pos / (double)WaveFormat.Channels / WaveFormat.SampleRate;

        public int Read(float[] buffer, int offset, int count)
        {
            var filled = 0;
            while (filled < count)
            {
                var n = Math.Min(count - filled, _to - _pos);
                if (n <= 0)
                {
                    if (!_loop) break;
                    _pos = _from;
                    continue;
                }
                // Element by element, never Array.Copy or Array.Clear: when no
                // converter sits between this and WasapiOut, "buffer" is
                // NAudio's WaveBuffer, a byte[] posing as a float[]. Bulk array
                // calls see the byte[] and throw (Copy) or clear a quarter of
                // the samples (Clear); indexing goes through the float view.
                for (var i = 0; i < n; i++)
                {
                    // Safety gain, then a hard ceiling: NaN or infinity from a blown-up process becomes silence, never a blast.
                    var s = _data[_pos + i] * _gain;
                    buffer[offset + filled + i] = float.IsFinite(s) ? Math.Clamp(s, -1f, 1f) : 0f;
                }
                _pos += n;
                filled += n;
            }
            if (filled < count && !Finished)
            {
                // Pad with silence so the last block plays out, then say we're done.
                for (var i = offset + filled; i < offset + count; i++) buffer[i] = 0f;
                Finished = true;
                return count;
            }
            return Finished ? 0 : filled;
        }
    }

    /// <summary>Reads straight from the source at zero semitones, through the shifter otherwise.</summary>
    private sealed class Bypass : ISampleProvider
    {
        private readonly ISampleProvider _direct, _shifted;
        private readonly Func<bool> _useDirect;
        public Bypass(ISampleProvider direct, ISampleProvider shifted, Func<bool> useDirect)
        { _direct = direct; _shifted = shifted; _useDirect = useDirect; }
        public WaveFormat WaveFormat => _direct.WaveFormat;
        public int Read(float[] buffer, int offset, int count) =>
            _useDirect() ? _direct.Read(buffer, offset, count) : _shifted.Read(buffer, offset, count);
    }
}
