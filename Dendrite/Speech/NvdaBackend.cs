using System;
using System.Runtime.InteropServices;

namespace Dendrite.Speech;

/// <summary>
/// Speaks via the NVDA Controller Client DLL. The DLL is published by
/// NV Access (LGPL) and must sit alongside Dendrite.exe; if it's missing,
/// Initialize() returns false and we fall through to another backend.
///
/// The controller client's testIfRunning() returns 0 iff NVDA is the active
/// screen reader, so we use that as our liveness check.
/// </summary>
public sealed class NvdaBackend : ISpeechBackend
{
    private const string Dll = "nvdaControllerClient64.dll";

    [DllImport(Dll)]
    private static extern uint nvdaController_testIfRunning();

    [DllImport(Dll, CharSet = CharSet.Unicode)]
    private static extern uint nvdaController_speakText([MarshalAs(UnmanagedType.LPWStr)] string text);

    [DllImport(Dll)]
    private static extern uint nvdaController_cancelSpeech();

    private bool _ready;

    public string Name => "NVDA";

    public bool Initialize()
    {
        try
        {
            _ready = nvdaController_testIfRunning() == 0;
            return _ready;
        }
        catch (DllNotFoundException)
        {
            return false;
        }
        catch
        {
            return false;
        }
    }

    public void Speak(string text, bool interrupt)
    {
        if (!_ready) return;
        try
        {
            if (interrupt) nvdaController_cancelSpeech();
            nvdaController_speakText(text);
        }
        catch { /* ignore */ }
    }

    public void Silence()
    {
        if (!_ready) return;
        try { nvdaController_cancelSpeech(); } catch { /* ignore */ }
    }

    public void Dispose()
    {
        _ready = false;
    }
}
