using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Dendrite.Audio;

/// <summary>
/// Plays a sound file straight from disk for the Places browser. Unlike
/// <see cref="Player"/>, which holds a whole sound in memory for editing,
/// this streams, so landing on a ten-minute recording starts at once.
/// Same output chain as Player: channels and rate matched to the speakers
/// before WasapiOut sees them (shared mode played silence otherwise).
/// </summary>
public sealed class PreviewPlayer : IDisposable
{
    private WasapiOut? _out;
    private AudioFileReader? _reader;

    public bool Playing => _out?.PlaybackState == PlaybackState.Playing;

    /// <summary>Starts a file from the beginning, stopping whatever was playing. Throws if the file can't be read.</summary>
    public void Play(string path)
    {
        Stop();
        var reader = new AudioFileReader(path);
        try
        {
            ISampleProvider chain = new Guard(reader);
            var device = new MMDeviceEnumerator().GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            var mix = device.AudioClient.MixFormat;
            if (chain.WaveFormat.Channels > 2) chain = new MultiplexingSampleProvider(new[] { chain }, 2); // first two channels
            if (chain.WaveFormat.Channels == 1 && mix.Channels >= 2) chain = new MonoToStereoSampleProvider(chain);
            else if (chain.WaveFormat.Channels == 2 && mix.Channels == 1) chain = new StereoToMonoSampleProvider(chain);
            if (chain.WaveFormat.SampleRate != mix.SampleRate) chain = new WdlResamplingSampleProvider(chain, mix.SampleRate);

            var output = new WasapiOut(device, AudioClientShareMode.Shared, useEventSync: true, latency: 100);
            output.Init(chain);
            output.Play();
            _reader = reader;
            _out = output;
            Log.Write($"preview {path}");
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    public void Stop()
    {
        var o = _out;
        var r = _reader;
        _out = null;
        _reader = null;
        try { o?.Stop(); } catch { /* already stopped */ }
        o?.Dispose();
        r?.Dispose();
    }

    public void Dispose() => Stop();

    /// <summary>
    /// Ear safety for files nobody has checked: anything past full scale is
    /// held at it, and NaN or infinity (broken float files) becomes silence.
    /// Index loops only: the buffer may be NAudio's byte[] in disguise.
    /// </summary>
    private sealed class Guard : ISampleProvider
    {
        private readonly ISampleProvider _source;
        public Guard(ISampleProvider source) => _source = source;
        public WaveFormat WaveFormat => _source.WaveFormat;

        public int Read(float[] buffer, int offset, int count)
        {
            var n = _source.Read(buffer, offset, count);
            for (var i = offset; i < offset + n; i++)
            {
                var s = buffer[i];
                buffer[i] = float.IsFinite(s) ? Math.Clamp(s, -1f, 1f) : 0f;
            }
            return n;
        }
    }
}
