using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Dendrite.Speech;

/// <summary>
/// Speaks via JAWS' COM automation interface (ProgID "FreedomSci.JawsApi").
/// We refuse to attach unless jfw.exe is already running — we don't want
/// Dendrite to inadvertently launch JAWS for a user who closed it.
/// </summary>
public sealed class JawsBackend : ISpeechBackend
{
    private object? _jaws;

    public string Name => "JAWS";

    public bool Initialize()
    {
        if (Process.GetProcessesByName("jfw").Length == 0) return false;

        var type = Type.GetTypeFromProgID("FreedomSci.JawsApi");
        if (type == null) return false;

        try
        {
            _jaws = Activator.CreateInstance(type);
            return _jaws != null;
        }
        catch
        {
            _jaws = null;
            return false;
        }
    }

    public void Speak(string text, bool interrupt)
    {
        var j = _jaws;
        if (j == null) return;
        try
        {
            j.GetType().InvokeMember(
                "SayString",
                BindingFlags.InvokeMethod,
                binder: null,
                target: j,
                args: new object[] { text, interrupt });
        }
        catch { /* don't let speech crash the app */ }
    }

    public void Silence()
    {
        var j = _jaws;
        if (j == null) return;
        try
        {
            j.GetType().InvokeMember(
                "SayString",
                BindingFlags.InvokeMethod,
                binder: null,
                target: j,
                args: new object[] { " ", true });
        }
        catch { /* ignore */ }
    }

    public void Dispose()
    {
        var j = _jaws;
        _jaws = null;
        if (j != null)
        {
            try { Marshal.ReleaseComObject(j); } catch { /* ignore */ }
        }
    }
}
