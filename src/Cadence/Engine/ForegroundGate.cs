using System;
using System.IO;
using static Cadence.Native.NativeMethods;

namespace Cadence.Engine;

/// <summary>
/// Decides whether a click may be sent right now, based on the foreground window.
/// Clicks never land on Cadence's own windows, and can optionally be limited to one target process.
/// Only touched from the click thread; the process-name lookup is cached per PID.
/// </summary>
internal sealed unsafe class ForegroundGate
{
    private readonly uint _ownPid = GetCurrentProcessId();
    private uint _cachedPid;
    private string _cachedName = string.Empty;

    public EngineState Check(ClickConfig config)
    {
        nint hwnd = GetForegroundWindow();
        if (hwnd == 0) return config.RestrictToTarget ? EngineState.PausedTargetNotFocused : EngineState.Clicking;

        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == _ownPid) return EngineState.PausedSelfFocused;
        if (!config.RestrictToTarget) return EngineState.Clicking;

        string name = ResolveName(pid);
        return string.Equals(name, config.TargetProcess, StringComparison.OrdinalIgnoreCase)
            ? EngineState.Clicking
            : EngineState.PausedTargetNotFocused;
    }

    private string ResolveName(uint pid)
    {
        if (pid == _cachedPid) return _cachedName;

        string name = string.Empty;
        nint process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process != 0)
        {
            try
            {
                char* buffer = stackalloc char[1024];
                uint size = 1024;
                if (QueryFullProcessImageName(process, 0, buffer, ref size))
                    name = Path.GetFileNameWithoutExtension(new string(buffer, 0, (int)size));
            }
            finally
            {
                CloseHandle(process);
            }
        }

        _cachedPid = pid;
        _cachedName = name;
        return name;
    }
}
