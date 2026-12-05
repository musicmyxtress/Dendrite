using System;
using System.Speech.Synthesis;

namespace Dendrite.Speech;

/// <summary>
/// Last-resort speech via Windows SAPI. Works on every Windows install but
/// uses the system voice rather than the user's screen reader voice.
/// </summary>
public sealed class SapiBackend : ISpeechBackend
{
    private SpeechSynthesizer? _synth;

    public string Name => "SAPI";

    public bool Initialize()
    {
        try
        {
            _synth = new SpeechSynthesizer();
            _synth.SetOutputToDefaultAudioDevice();
            return true;
        }
        catch
        {
            _synth?.Dispose();
            _synth = null;
            return false;
        }
    }

    public void Speak(string text, bool interrupt)
    {
        var s = _synth;
        if (s == null) return;
        try
        {
            if (interrupt) s.SpeakAsyncCancelAll();
            s.SpeakAsync(text);
        }
        catch { /* ignore */ }
    }

    public void Silence()
    {
        try { _synth?.SpeakAsyncCancelAll(); } catch { /* ignore */ }
    }

    public void Dispose()
    {
        _synth?.Dispose();
        _synth = null;
    }
}
