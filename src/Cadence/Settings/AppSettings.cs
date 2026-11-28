using System;
using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using Cadence.Core;
using Cadence.Engine;
using Cadence.Input;

namespace Cadence.Settings;

public sealed class AppSettings : ObservableObject
{
    public const int CurrentSchema = 3;

    private string _activeProfileId = string.Empty;

    public int Schema { get; set; } = CurrentSchema;

    public string ActiveProfileId
    {
        get => _activeProfileId;
        set => Set(ref _activeProfileId, value);
    }

    public ObservableCollection<ClickProfile> Profiles { get; set; } = new();
    public HudSettings Hud { get; set; } = new();
    public GeneralSettings General { get; set; } = new();
    public WindowSettings Window { get; set; } = new();

    public static AppSettings CreateDefault()
    {
        var settings = new AppSettings();
        foreach (var preset in ClickProfile.CreatePresets()) settings.Profiles.Add(preset);
        settings.ActiveProfileId = settings.Profiles[0].Id;
        return settings;
    }
}

public sealed class ClickProfile : ObservableObject
{
    private string _id = Guid.NewGuid().ToString("N");
    private string _name = "Profile";
    private double _cps = 15;
    private bool _randomize = true;
    private double _jitterPercent = 12;
    private ClickOutput _output = ClickOutput.Left;
    private Hotkey _outputKey = new(0x46, HotkeyModifiers.None); // F
    private double _pressMs;
    private ActivationMode _mode = ActivationMode.Toggle;
    private Hotkey _trigger = new(0x75, HotkeyModifiers.None);  // F6
    private bool _restrictToTarget;
    private string _targetProcess = "RobloxPlayerBeta";
    private string _color = "#7C8CFF";

    public string Id { get => _id; set => Set(ref _id, value); }
    public string Name { get => _name; set => Set(ref _name, value); }
    /// <summary>Accent used for this profile's card and the window tint while it is active.</summary>
    public string Color { get => _color; set => Set(ref _color, ColorUtil.NormalizeHex(value, "#7C8CFF")); }

    public double Cps
    {
        get => _cps;
        set
        {
            value = Math.Round(Math.Clamp(value, ClickConfig.MinCps, ClickConfig.MaxCps), 2);
            if (Set(ref _cps, value)) OnPropertyChanged(nameof(IntervalMs));
        }
    }

    /// <summary>Same setting as <see cref="Cps"/>, expressed as milliseconds between clicks.</summary>
    [JsonIgnore]
    public double IntervalMs
    {
        get => Math.Round(1000.0 / _cps, 2);
        set { if (value > 0) Cps = 1000.0 / value; }
    }

    public bool Randomize { get => _randomize; set => Set(ref _randomize, value); }
    public double JitterPercent { get => _jitterPercent; set => Set(ref _jitterPercent, Math.Round(Math.Clamp(value, 0, 40))); }
    public ClickOutput Output { get => _output; set => Set(ref _output, value); }
    public Hotkey OutputKey { get => _outputKey; set => Set(ref _outputKey, value with { Modifiers = HotkeyModifiers.None }); }
    public double PressMs { get => _pressMs; set => Set(ref _pressMs, Math.Round(Math.Clamp(value, 0, 500))); }
    public ActivationMode Mode { get => _mode; set => Set(ref _mode, value); }
    public Hotkey Trigger { get => _trigger; set => Set(ref _trigger, value); }
    public bool RestrictToTarget { get => _restrictToTarget; set => Set(ref _restrictToTarget, value); }
    public string TargetProcess { get => _targetProcess; set => Set(ref _targetProcess, (value ?? string.Empty).Trim().Replace(".exe", "", StringComparison.OrdinalIgnoreCase)); }

    public ClickConfig ToConfig() => new(
        Cps, Randomize, JitterPercent, Output,
        OutputKey.IsEmpty ? 0x46 : OutputKey.Vk,
        PressMs, RestrictToTarget && TargetProcess.Length > 0, TargetProcess);

    public ClickProfile Clone(string name)
    {
        var copy = new ClickProfile();
        SettingsCopier.CopyScalars(this, copy);
        copy.Id = Guid.NewGuid().ToString("N");
        copy.Name = name;
        return copy;
    }

    public static ClickProfile CreateDefault(string name) => new() { Name = name };

    public const string LegitId = "preset-legit", MidId = "preset-mid", UltraId = "preset-ultra";

    /// <summary>
    /// The three built-in Blade Ball configurations. They are ordinary profiles (editable, deletable);
    /// stable ids let a settings upgrade add any that are missing without duplicating them.
    /// </summary>
    public static ClickProfile[] CreatePresets() =>
    [
        // Human-like: a fast but believable rate, wide variation, a real press duration.
        new() { Id = LegitId, Name = "Legit", Color = "#34D399", Cps = 11, Randomize = true, JitterPercent = 25, PressMs = 18, RestrictToTarget = true },
        // Spam-parry speed while still varying the rhythm.
        new() { Id = MidId, Name = "Mid Legit", Color = "#FBBF24", Cps = 28, Randomize = true, JitterPercent = 14, PressMs = 6, RestrictToTarget = true },
        // As fast as Roblox can take: 100 CPS (10 ms), perfectly regular, instant press/release.
        new() { Id = UltraId, Name = "Ultra Hard", Color = "#F43F5E", Cps = 100, Randomize = false, JitterPercent = 0, PressMs = 0, RestrictToTarget = true },
    ];

    public override string ToString() => Name;
}

public enum HudImagePlacement { Top, Bottom }
public enum HudAlignment { Left, Center, Right }
public enum HudLayout { Expanded, Compact }
public enum HudBorder { None, Subtle, Accent, Animated }
public enum HudFont { Modern, Gaming, Mono, Classic }

public sealed class HudSettings : ObservableObject
{
    private bool _enabled = true;
    private bool _clickThrough = true;
    private HudLayout _layout = HudLayout.Expanded;
    private double _width = 168;
    private double _height = 240;
    private bool _autoHeight = true;
    private double _opacity = 1.0;
    private double _backgroundOpacity = 0.62;
    private bool _blur = true;
    private double _cornerRadius = 16;
    private string _accentColor = "#7C8CFF";
    private string _textColor = "#F3F5FA";
    private double _animationIntensity = 0.7;
    private bool _showStatus = true;
    private bool _showCps = true;
    private bool _showTarget = true;
    private bool _showClicks = true;
    private bool _showTimer = true;
    private bool _showFps = true;
    private bool _showImage = true;
    private string? _imagePath;
    private double _imageSize = 72;
    private HudImagePlacement _imagePlacement = HudImagePlacement.Top;
    private HudAlignment _imageAlignment = HudAlignment.Center;
    private string _secondaryColor = "#FF5DA2";
    private bool _gradient = true;
    private string _backgroundColor = "#0C0E15";
    private HudBorder _border = HudBorder.Subtle;
    private double _glowStrength = 0.5;
    private HudFont _font = HudFont.Modern;
    private double _textScale = 1.0;
    private bool _coloredValues;
    private bool _showLabels = true;
    private bool _textShadow;
    private bool _showGauge = true;
    private string? _monitorDevice;
    private int _offsetX = -1;
    private int _offsetY = -1;

    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }
    public bool ClickThrough { get => _clickThrough; set => Set(ref _clickThrough, value); }
    public HudLayout Layout { get => _layout; set => Set(ref _layout, value); }
    public double Width { get => _width; set => Set(ref _width, Math.Round(Math.Clamp(value, 110, 420))); }
    public double Height { get => _height; set => Set(ref _height, Math.Round(Math.Clamp(value, 48, 720))); }
    public bool AutoHeight { get => _autoHeight; set => Set(ref _autoHeight, value); }
    public double Opacity { get => _opacity; set => Set(ref _opacity, Math.Round(Math.Clamp(value, 0.2, 1.0), 2)); }
    public double BackgroundOpacity { get => _backgroundOpacity; set => Set(ref _backgroundOpacity, Math.Round(Math.Clamp(value, 0, 1), 2)); }
    public bool Blur { get => _blur; set => Set(ref _blur, value); }
    public double CornerRadius { get => _cornerRadius; set => Set(ref _cornerRadius, Math.Round(Math.Clamp(value, 0, 32))); }
    public string AccentColor { get => _accentColor; set => Set(ref _accentColor, value); }
    public string TextColor { get => _textColor; set => Set(ref _textColor, value); }
    public double AnimationIntensity { get => _animationIntensity; set => Set(ref _animationIntensity, Math.Round(Math.Clamp(value, 0, 1), 2)); }

    /// <summary>Second colour of the accent gradient (gauge, border, coloured values).</summary>
    public string SecondaryColor { get => _secondaryColor; set => Set(ref _secondaryColor, value); }
    public bool Gradient { get => _gradient; set => Set(ref _gradient, value); }
    public string BackgroundColor { get => _backgroundColor; set => Set(ref _backgroundColor, value); }
    public HudBorder Border { get => _border; set => Set(ref _border, value); }
    public double GlowStrength { get => _glowStrength; set => Set(ref _glowStrength, Math.Round(Math.Clamp(value, 0, 1), 2)); }
    public HudFont Font { get => _font; set => Set(ref _font, value); }
    public double TextScale { get => _textScale; set => Set(ref _textScale, Math.Round(Math.Clamp(value, 0.8, 1.6), 2)); }
    public bool ColoredValues { get => _coloredValues; set => Set(ref _coloredValues, value); }
    public bool ShowLabels { get => _showLabels; set => Set(ref _showLabels, value); }
    public bool TextShadow { get => _textShadow; set => Set(ref _textShadow, value); }
    public bool ShowGauge { get => _showGauge; set => Set(ref _showGauge, value); }

    public bool ShowStatus { get => _showStatus; set => Set(ref _showStatus, value); }
    public bool ShowCps { get => _showCps; set => Set(ref _showCps, value); }
    public bool ShowTarget { get => _showTarget; set => Set(ref _showTarget, value); }
    public bool ShowClicks { get => _showClicks; set => Set(ref _showClicks, value); }
    public bool ShowTimer { get => _showTimer; set => Set(ref _showTimer, value); }
    public bool ShowFps { get => _showFps; set => Set(ref _showFps, value); }
    public bool ShowImage { get => _showImage; set => Set(ref _showImage, value); }

    public string? ImagePath { get => _imagePath; set => Set(ref _imagePath, value); }
    public double ImageSize { get => _imageSize; set => Set(ref _imageSize, Math.Round(Math.Clamp(value, 24, 280))); }
    public HudImagePlacement ImagePlacement { get => _imagePlacement; set => Set(ref _imagePlacement, value); }
    public HudAlignment ImageAlignment { get => _imageAlignment; set => Set(ref _imageAlignment, value); }

    /// <summary>Device name of the monitor the HUD lives on (e.g. \\.\DISPLAY2).</summary>
    public string? MonitorDevice { get => _monitorDevice; set => Set(ref _monitorDevice, value); }
    /// <summary>Physical-pixel offset from that monitor's top-left corner. Negative = not positioned yet.</summary>
    public int OffsetX { get => _offsetX; set => Set(ref _offsetX, value); }
    public int OffsetY { get => _offsetY; set => Set(ref _offsetY, value); }
}

public sealed class GeneralSettings : ObservableObject
{
    private bool _startWithWindows;
    private bool _startMinimized;
    private bool _closeToTray = true;
    private bool _minimizeToTray;
    private bool _trayNotifications = true;
    private bool _safeLimit = true;
    private double _safeLimitCps = 120;
    private string _language = "auto";
    private Hotkey _emergencyStop = new(0x23, HotkeyModifiers.None);                          // End
    private Hotkey _toggleHud = new(0x4F, HotkeyModifiers.Ctrl | HotkeyModifiers.Shift);      // Ctrl+Shift+O
    private Hotkey _editHud = new(0x48, HotkeyModifiers.Ctrl | HotkeyModifiers.Shift);        // Ctrl+Shift+H

    public bool StartWithWindows { get => _startWithWindows; set => Set(ref _startWithWindows, value); }
    public bool StartMinimized { get => _startMinimized; set => Set(ref _startMinimized, value); }
    public bool CloseToTray { get => _closeToTray; set => Set(ref _closeToTray, value); }
    public bool MinimizeToTray { get => _minimizeToTray; set => Set(ref _minimizeToTray, value); }
    public bool TrayNotifications { get => _trayNotifications; set => Set(ref _trayNotifications, value); }
    /// <summary>Caps the real click rate (anti-crash). On by default.</summary>
    public bool SafeLimit { get => _safeLimit; set => Set(ref _safeLimit, value); }
    public double SafeLimitCps { get => _safeLimitCps; set => Set(ref _safeLimitCps, Math.Round(Math.Clamp(value, 10, ClickConfig.MaxCps))); }
    /// <summary>"auto" (follow Windows), "en" or "fr".</summary>
    public string Language { get => _language; set => Set(ref _language, value is "en" or "fr" ? value : "auto"); }
    public Hotkey EmergencyStop { get => _emergencyStop; set => Set(ref _emergencyStop, value); }
    public Hotkey ToggleHud { get => _toggleHud; set => Set(ref _toggleHud, value); }
    public Hotkey EditHud { get => _editHud; set => Set(ref _editHud, value); }
}

public sealed class WindowSettings : ObservableObject
{
    private double _left = double.NaN;
    private double _top = double.NaN;
    private double _width = 1080;
    private double _height = 700;
    private string _page = "Dashboard";

    public double Left { get => _left; set => Set(ref _left, value); }
    public double Top { get => _top; set => Set(ref _top, value); }
    public double Width { get => _width; set => Set(ref _width, value); }
    public double Height { get => _height; set => Set(ref _height, value); }
    public string Page { get => _page; set => Set(ref _page, value); }
}
