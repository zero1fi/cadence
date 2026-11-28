namespace Cadence.Engine;

public enum ClickOutput
{
    Left,
    Right,
    Middle,
    Key,
}

public enum ActivationMode
{
    Toggle,
    Hold,
}

/// <summary>Immutable snapshot of everything the click thread needs. Swapped atomically on change.</summary>
public sealed record ClickConfig(
    double Cps,
    bool Randomize,
    double JitterPercent,
    ClickOutput Output,
    int KeyVk,
    double PressMs,
    bool RestrictToTarget,
    string TargetProcess)
{
    public const double MinCps = 1;
    public const double MaxCps = 1000; // 1 ms interval

    public static ClickConfig Default { get; } = new(15, true, 12, ClickOutput.Left, 0x46 /* F */, 0, false, "RobloxPlayerBeta");
}

/// <summary>What the click thread is doing right now.</summary>
public enum EngineState
{
    Idle,
    Clicking,
    PausedSelfFocused,
    PausedTargetNotFocused,
}
