using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Cadence.Core;

namespace Cadence.Stats;

public enum GameFpsState { Off, Running, NeedsAdmin, Unavailable }

/// <summary>
/// Measures the real frame rate of the game by listening to the DXGI "Present" events Windows
/// emits for every frame (the technique PresentMon uses). Nothing is injected into, or read from,
/// the game: it is a read-only Event Tracing for Windows session. Real-time ETW sessions require
/// administrator rights; without them <see cref="State"/> is <see cref="GameFpsState.NeedsAdmin"/>.
/// The session only runs while an FPS readout is visible (ref-counted).
/// </summary>
public sealed unsafe class GameFrameRate : IDisposable
{
    private const string SessionName = "Cadence-GameFps";
    private static readonly Guid DxgiProvider = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private const ushort PresentStart = 42;
    private const int PropsSize = 120;                 // sizeof(EVENT_TRACE_PROPERTIES) on x64
    private const int PropsBuffer = PropsSize + 512;   // + room for the session name
    private const int LogfileSize = 448;               // sizeof(EVENT_TRACE_LOGFILEW) on x64
    private const int Capacity = 1024;                 // power of two; > 1 s at any real frame rate
    private static readonly long Freq = Stopwatch.Frequency;

    private static GameFrameRate? _instance;

    private readonly long[] _ring = new long[Capacity];
    private readonly object _gate = new();
    private long _head;
    private volatile int _pid;
    private int _refs;
    private ulong _session;
    private ulong _consumer = ulong.MaxValue;
    private Thread? _thread;

    public GameFpsState State { get; private set; } = GameFpsState.Off;

    public GameFrameRate() => _instance = this;

    /// <summary>Process whose frames are counted (the focused game). Changing it clears the history.</summary>
    public int TrackedPid
    {
        get => _pid;
        set
        {
            if (_pid == value) return;
            lock (_gate) { _pid = value; _head = 0; }
        }
    }

    public void Acquire()
    {
        if (++_refs == 1) Start();
    }

    public void Release()
    {
        if (_refs == 0) return;
        if (--_refs == 0) Stop();
    }

    /// <summary>Frames per second over the last second of presents; 0 when the game stopped presenting.</summary>
    public double Fps()
    {
        lock (_gate)
        {
            long available = Math.Min(_head, Capacity);
            if (available < 2) return 0;
            long newest = _ring[(_head - 1) & (Capacity - 1)];
            // Events arrive in ~200 ms batches; allow for that before calling the game idle.
            if (Stopwatch.GetTimestamp() - newest > Freq * 3 / 2) return 0;
            long windowStart = newest - Freq;
            long oldest = newest;
            int count = 0;
            for (long i = 0; i < available; i++)
            {
                long ts = _ring[(_head - 1 - i) & (Capacity - 1)];
                if (ts < windowStart) break;
                oldest = ts;
                count++;
            }
            return count < 2 || newest == oldest ? 0 : (count - 1) / ((newest - oldest) / (double)Freq);
        }
    }

    // ───────────────────────────── Session ─────────────────────────────

    private void Start()
    {
        byte* props = stackalloc byte[PropsBuffer];
        InitProperties(props);
        uint err = StartTraceW(out _session, SessionName, props);
        if (err == ErrorAlreadyExists)
        {
            // Left over from a previous run that didn't shut down cleanly.
            InitProperties(props);
            ControlTraceW(0, SessionName, props, ControlStop);
            InitProperties(props);
            err = StartTraceW(out _session, SessionName, props);
        }
        if (err != 0)
        {
            State = err == ErrorAccessDenied ? GameFpsState.NeedsAdmin : GameFpsState.Unavailable;
            if (err != ErrorAccessDenied) ErrorLog.Write($"Game FPS: StartTrace failed ({err})");
            _session = 0;
            return;
        }

        Guid provider = DxgiProvider;
        err = EnableTraceEx2(_session, &provider, EnableProvider, 4 /* information */, 0, 0, 0, null);
        if (err != 0)
        {
            ErrorLog.Write($"Game FPS: EnableTraceEx2 failed ({err})");
            State = GameFpsState.Unavailable;
            StopSession();
            return;
        }

        byte* logfile = (byte*)NativeMemory.AllocZeroed(LogfileSize);
        nint name = Marshal.StringToHGlobalUni(SessionName);
        try
        {
            *(nint*)(logfile + 8) = name;                                                        // LoggerName
            *(uint*)(logfile + 28) = ModeRealTime | ModeEventRecord | ModeRawTimestamp;          // ProcessTraceMode
            *(nint*)(logfile + 424) = (nint)(delegate* unmanaged<byte*, void>)&OnEvent;          // EventRecordCallback
            _consumer = OpenTraceW(logfile);
        }
        finally
        {
            NativeMemory.Free(logfile);
            Marshal.FreeHGlobal(name);
        }
        if (_consumer == ulong.MaxValue)
        {
            ErrorLog.Write($"Game FPS: OpenTrace failed ({Marshal.GetLastWin32Error()})");
            State = GameFpsState.Unavailable;
            StopSession();
            return;
        }

        ulong consumer = _consumer;
        _thread = new Thread(() => { ulong h = consumer; ProcessTrace(&h, 1, null, null); })
        {
            IsBackground = true,
            Name = "Cadence game FPS",
        };
        _thread.Start();
        State = GameFpsState.Running;
    }

    private void Stop()
    {
        if (State != GameFpsState.Running) { State = GameFpsState.Off; return; }
        StopSession();                       // ProcessTrace returns once the session is gone
        if (_consumer != ulong.MaxValue) { CloseTrace(_consumer); _consumer = ulong.MaxValue; }
        _thread?.Join(1000);
        _thread = null;
        lock (_gate) _head = 0;
        State = GameFpsState.Off;
    }

    private void StopSession()
    {
        if (_session == 0) return;
        byte* props = stackalloc byte[PropsBuffer];
        InitProperties(props);
        ControlTraceW(_session, null, props, ControlStop);
        _session = 0;
    }

    private static void InitProperties(byte* p)
    {
        new Span<byte>(p, PropsBuffer).Clear();
        *(uint*)(p + 0) = PropsBuffer;                   // Wnode.BufferSize
        *(uint*)(p + 40) = 1;                            // Wnode.ClientContext = QPC timestamps
        *(uint*)(p + 44) = 0x00020000;                   // Wnode.Flags = WNODE_FLAG_TRACED_GUID
        *(uint*)(p + 48) = 64;                           // BufferSize (KB)
        *(uint*)(p + 64) = 0x00000100 | 0x00000010;      // LogFileMode = REAL_TIME | USE_MS_FLUSH_TIMER
        *(uint*)(p + 68) = 200;                          // FlushTimer (ms)
        *(uint*)(p + 116) = PropsSize;                   // LoggerNameOffset
    }

    [UnmanagedCallersOnly]
    private static void OnEvent(byte* record)
    {
        // EVENT_RECORD.EventHeader: ProcessId @12, TimeStamp @16, ProviderId @24, EventDescriptor.Id @40.
        var self = _instance;
        if (self == null || *(ushort*)(record + 40) != PresentStart) return;
        if (*(int*)(record + 12) != self._pid || *(Guid*)(record + 24) != DxgiProvider) return;
        long ts = *(long*)(record + 16);
        lock (self._gate)
        {
            self._ring[self._head & (Capacity - 1)] = ts;
            self._head++;
        }
    }

    public void Dispose()
    {
        _refs = 0;
        Stop();
        if (ReferenceEquals(_instance, this)) _instance = null;
    }

    // ───────────────────────────── Native ─────────────────────────────

    private const uint ErrorAccessDenied = 5;
    private const uint ErrorAlreadyExists = 183;
    private const uint ControlStop = 1;
    private const uint EnableProvider = 1;
    private const uint ModeRealTime = 0x00000100;
    private const uint ModeRawTimestamp = 0x00001000;
    private const uint ModeEventRecord = 0x10000000;

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint StartTraceW(out ulong handle, string name, byte* properties);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint ControlTraceW(ulong handle, string? name, byte* properties, uint controlCode);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint EnableTraceEx2(ulong handle, Guid* provider, uint controlCode, byte level,
        ulong matchAnyKeyword, ulong matchAllKeyword, uint timeout, void* parameters);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern ulong OpenTraceW(byte* logfile);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint ProcessTrace(ulong* handles, uint count, void* start, void* end);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint CloseTrace(ulong handle);
}
