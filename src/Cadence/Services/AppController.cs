using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using Cadence.Core;
using Cadence.Engine;
using Cadence.Input;
using Cadence.Settings;
using Cadence.Stats;

namespace Cadence.Services;

public enum StatusKind
{
    Ready,
    Clicking,
    Paused,
    Disarmed,
}

public enum ToastKind
{
    Info,
    Success,
    Warning,
}

/// <summary>
/// Composition root and single source of truth for the UI. Wires settings ↔ engine ↔ hotkeys ↔
/// statistics ↔ HUD, and owns the adaptive statistics sampler.
/// </summary>
public sealed class AppController : ObservableObject, IDisposable
{
    private const int BindTrigger = 1, BindEmergency = 2, BindToggleHud = 3, BindEditHud = 4;

    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _sampler;
    private ClickProfile _activeProfile;
    private EngineState _engineState = EngineState.Idle;
    private bool _isRunning;
    private bool _isArmed = true;
    private string _statusTitle = string.Empty;
    private string _statusDetail = string.Empty;
    private StatusKind _statusKind = StatusKind.Ready;
    private string? _shortcutWarning;
    private bool _mainWindowVisible;
    private bool _performanceVisible;
    private int _metricsCountdown;
    private int _historyCountdown;

    // Mirrored for the hook thread (read without locks).
    private volatile bool _holdMode;
    private volatile bool _armedFlag = true;

    public static AppController Current { get; private set; } = null!;

    public SettingsStore Store { get; }
    public AppSettings Settings => Store.Settings;
    public ClickStats Stats { get; } = new();
    public ClickEngine Engine { get; }
    public GlobalInputHook Input { get; }
    public ProcessMetrics Metrics { get; } = new();
    public GameFrameRate GameFps { get; } = new();
    public LiveStats Live { get; } = new();
    public HudController Hud { get; }

    public event Action<string, string, ToastKind>? Notify;
    public event Action? ShowMainWindowRequested;

    public AppController()
    {
        Current = this;
        _dispatcher = Dispatcher.CurrentDispatcher;
        Store = new SettingsStore();
        _activeProfile = ResolveActiveProfile();

        Engine = new ClickEngine(Stats) { Config = BuildConfig() };
        Engine.StateChanged += s => _dispatcher.BeginInvoke(() => OnEngineStateChanged(s));

        Input = new GlobalInputHook();
        Input.Pressed += OnHotkeyPressed;
        Input.Released += OnHotkeyReleased;

        _holdMode = _activeProfile.Mode == ActivationMode.Hold;
        Store.Changed += OnSettingsChanged;
        Settings.PropertyChanged += OnRootSettingsChanged;

        Hud = new HudController(this);

        _sampler = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(250) };
        _sampler.Tick += (_, _) => Sample();

        // Code-built text (status, warnings, power label) follows the UI language.
        Loc.Changed += () =>
        {
            RebindHotkeys();
            UpdateStatus();
            OnPropertyChanged(nameof(PowerAction));
        };
        TogglePowerCommand = new RelayCommand(TogglePower);
        EmergencyStopCommand = new RelayCommand(() => EmergencyStop(fromHotkey: false));
        ResetSessionCommand = new RelayCommand(ResetSession);
        ToggleHudCommand = new RelayCommand(() => Settings.Hud.Enabled = !Settings.Hud.Enabled);
        ToggleHudEditCommand = new RelayCommand(() => Hud.EditMode = !Hud.EditMode);
        NewProfileCommand = new RelayCommand(NewProfile);
        DuplicateProfileCommand = new RelayCommand(p => DuplicateProfile(p as ClickProfile ?? ActiveProfile));
        DeleteProfileCommand = new RelayCommand(p => DeleteProfile(p as ClickProfile), p => Settings.Profiles.Count > 1);
        ActivateProfileCommand = new RelayCommand(p => { if (p is ClickProfile cp) ActiveProfile = cp; });
        OpenDataFolderCommand = new RelayCommand(OpenDataFolder);
        ImportImageCommand = new RelayCommand(ImportImage);
        ClearImageCommand = new RelayCommand(() => Settings.Hud.ImagePath = null, () => Settings.Hud.ImagePath != null);
        ShowMainWindowCommand = new RelayCommand(() => ShowMainWindowRequested?.Invoke());
        RestartAsAdminCommand = new RelayCommand(RestartAsAdmin);
        ExitCommand = new RelayCommand(() => (Application.Current as App)?.RequestExit());

        RebindHotkeys();
        StartupManager.Apply(Settings.General.StartWithWindows);
        UpdateStatus();
    }

    /// <summary>Call once the UI exists.</summary>
    public void Initialize()
    {
        Hud.Initialize();
        UpdateSamplerState();
    }

    // ───────────────────────────── Bindable state ─────────────────────────────

    public RelayCommand TogglePowerCommand { get; }
    public RelayCommand EmergencyStopCommand { get; }
    public RelayCommand ResetSessionCommand { get; }
    public RelayCommand ToggleHudCommand { get; }
    public RelayCommand ToggleHudEditCommand { get; }
    public RelayCommand NewProfileCommand { get; }
    public RelayCommand DuplicateProfileCommand { get; }
    public RelayCommand DeleteProfileCommand { get; }
    public RelayCommand ActivateProfileCommand { get; }
    public RelayCommand OpenDataFolderCommand { get; }
    public RelayCommand ImportImageCommand { get; }
    public RelayCommand ClearImageCommand { get; }
    public RelayCommand ShowMainWindowCommand { get; }
    public RelayCommand ExitCommand { get; }
    public RelayCommand RestartAsAdminCommand { get; }

    public ClickProfile ActiveProfile
    {
        get => _activeProfile;
        set
        {
            if (value == null || ReferenceEquals(value, _activeProfile)) return;
            Engine.Stop();
            _activeProfile = value;
            Settings.ActiveProfileId = value.Id;
            ApplyProfile();
            OnPropertyChanged();
        }
    }

    public EngineState EngineState { get => _engineState; private set => Set(ref _engineState, value); }
    public bool IsRunning { get => _isRunning; private set => Set(ref _isRunning, value); }
    public bool IsClicking => _engineState == EngineState.Clicking;
    public bool IsHoldMode => _activeProfile.Mode == ActivationMode.Hold;

    public bool IsArmed
    {
        get => _isArmed;
        set
        {
            if (!Set(ref _isArmed, value)) return;
            _armedFlag = value;
            if (!value) Engine.Stop();
            UpdateStatus();
        }
    }

    public string StatusTitle { get => _statusTitle; private set => Set(ref _statusTitle, value); }
    public string StatusDetail { get => _statusDetail; private set => Set(ref _statusDetail, value); }
    public StatusKind StatusKind { get => _statusKind; private set => Set(ref _statusKind, value); }

    /// <summary>Text for the main power button's action caption.</summary>
    public string PowerAction => Loc.T(IsHoldMode ? (IsArmed ? "C.Power.Disarm" : "C.Power.Arm") : (IsRunning ? "C.Power.Stop" : "C.Power.Start"));
    /// <summary>Whether the power button should look "on".</summary>
    public bool PowerOn => IsHoldMode ? IsArmed : IsRunning;

    public string? ShortcutWarning { get => _shortcutWarning; private set => Set(ref _shortcutWarning, value); }

    public bool MainWindowVisible
    {
        get => _mainWindowVisible;
        set { if (Set(ref _mainWindowVisible, value)) UpdateSamplerState(); }
    }

    public bool PerformanceVisible
    {
        get => _performanceVisible;
        set { if (Set(ref _performanceVisible, value)) { Hud.RefreshFpsMeter(); UpdateSamplerState(); } }
    }

    // ───────────────────────────── Actions ─────────────────────────────

    public void TogglePower()
    {
        if (IsHoldMode) IsArmed = !IsArmed;
        else Engine.Toggle();
        // Engine state arrives asynchronously; reflect intent immediately for a snappy UI.
        IsRunning = Engine.IsActive;
        UpdateStatus();
    }

    public void EmergencyStop(bool fromHotkey)
    {
        Engine.Stop();
        if (IsHoldMode) IsArmed = false;
        IsRunning = false;
        UpdateStatus();
        string detail = Loc.T(IsHoldMode ? "C.Toast.Emergency.Hold" : "C.Toast.Emergency.Detail");
        Notify?.Invoke(Loc.T("C.Toast.Emergency"), detail, ToastKind.Warning);
    }

    public void ResetSession()
    {
        Stats.Reset();
        Live.ClearHistory();
        Sample(force: true);
        Notify?.Invoke(Loc.T("C.Toast.SessionReset"), Loc.T("C.Toast.SessionReset.Detail"), ToastKind.Info);
    }

    private void NewProfile()
    {
        var profile = ClickProfile.CreateDefault(UniqueName(Loc.T("C.NewProfile")));
        Settings.Profiles.Add(profile);
        ActiveProfile = profile;
        DeleteProfileCommand.RaiseCanExecuteChanged();
    }

    private void DuplicateProfile(ClickProfile source)
    {
        var copy = source.Clone(UniqueName(source.Name + " copy"));
        Settings.Profiles.Insert(Settings.Profiles.IndexOf(source) + 1, copy);
        ActiveProfile = copy;
        DeleteProfileCommand.RaiseCanExecuteChanged();
    }

    private void DeleteProfile(ClickProfile? profile)
    {
        if (profile == null || Settings.Profiles.Count <= 1) return;
        int index = Settings.Profiles.IndexOf(profile);
        if (ReferenceEquals(profile, ActiveProfile))
            ActiveProfile = Settings.Profiles[index == 0 ? 1 : index - 1];
        Settings.Profiles.Remove(profile);
        DeleteProfileCommand.RaiseCanExecuteChanged();
        Notify?.Invoke(Loc.T("C.Toast.ProfileDeleted"), Loc.F("C.Toast.ProfileDeleted.Detail", profile.Name), ToastKind.Info);
    }

    private string UniqueName(string baseName)
    {
        string name = baseName;
        for (int i = 2; Settings.Profiles.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)); i++)
            name = $"{baseName} {i}";
        return name;
    }

    public void ResetToDefaults()
    {
        Engine.Stop();
        Store.ResetToDefaults();
        _activeProfile = ResolveActiveProfile();
        ApplyProfile();
        OnPropertyChanged(nameof(ActiveProfile));
        IsArmed = true;
        StartupManager.Apply(Settings.General.StartWithWindows);
        RebindHotkeys();
        DeleteProfileCommand.RaiseCanExecuteChanged();
        Notify?.Invoke(Loc.T("C.Toast.Defaults"), Loc.T("C.Toast.Defaults.Detail"), ToastKind.Success);
    }

    private void OpenDataFolder()
    {
        try
        {
            Directory.CreateDirectory(SettingsStore.DataDirectory);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{SettingsStore.DataDirectory}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ErrorLog.Write("Open data folder failed", ex);
        }
    }

    private void ImportImage()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose a GIF or image for the HUD",
            Filter = "Images (*.gif;*.png;*.jpg;*.jpeg;*.bmp;*.webp)|*.gif;*.png;*.jpg;*.jpeg;*.bmp;*.webp|All files (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            var info = new FileInfo(dialog.FileName);
            if (info.Length > 40 * 1024 * 1024)
            {
                Notify?.Invoke(Loc.T("C.Toast.ImageTooLarge"), Loc.T("C.Toast.ImageTooLarge.Detail"), ToastKind.Warning);
                return;
            }
            Directory.CreateDirectory(SettingsStore.MediaDirectory);
            // Keep a private copy so the HUD survives the original being moved or deleted.
            string target = Path.Combine(SettingsStore.MediaDirectory, $"{Guid.NewGuid():N}{info.Extension.ToLowerInvariant()}");
            File.Copy(info.FullName, target);
            string? previous = Settings.Hud.ImagePath;
            Settings.Hud.ImagePath = target;
            Settings.Hud.ShowImage = true;
            DeleteMediaFile(previous);
            ClearImageCommand.RaiseCanExecuteChanged();
            Notify?.Invoke(Loc.T("C.Toast.ImageImported"), info.Name, ToastKind.Success);
        }
        catch (Exception ex)
        {
            ErrorLog.Write("Image import failed", ex);
            Notify?.Invoke(Loc.T("C.Toast.ImportFailed"), ex.Message, ToastKind.Warning);
        }
    }

    private static void DeleteMediaFile(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            string full = Path.GetFullPath(path);
            if (full.StartsWith(Path.GetFullPath(SettingsStore.MediaDirectory), StringComparison.OrdinalIgnoreCase) && File.Exists(full))
                File.Delete(full);
        }
        catch
        {
            // The HUD may still hold the file briefly; a leftover file is harmless.
        }
    }

    // ───────────────────────────── Wiring ─────────────────────────────

    /// <summary>
    /// The active profile as an engine config, with the anti-crash ceiling applied. Flooding Roblox
    /// with input far beyond its frame rate can crash the client, and clicks above the frame rate
    /// are not registered anyway, so the ceiling only removes risk.
    /// </summary>
    private ClickConfig BuildConfig()
    {
        var config = _activeProfile.ToConfig();
        return Settings.General.SafeLimit && config.Cps > Settings.General.SafeLimitCps
            ? config with { Cps = Settings.General.SafeLimitCps }
            : config;
    }

    private ClickProfile ResolveActiveProfile()
        => Settings.Profiles.FirstOrDefault(p => p.Id == Settings.ActiveProfileId) ?? Settings.Profiles[0];

    private void ApplyProfile()
    {
        Engine.Config = BuildConfig();
        _holdMode = _activeProfile.Mode == ActivationMode.Hold;
        RebindHotkeys();
        OnPropertyChanged(nameof(IsHoldMode));
        UpdateStatus();
    }

    private void OnRootSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppSettings.ActiveProfileId) && Settings.ActiveProfileId != _activeProfile.Id)
        {
            var profile = Settings.Profiles.FirstOrDefault(p => p.Id == Settings.ActiveProfileId);
            if (profile != null) ActiveProfile = profile;
        }
    }

    private void OnSettingsChanged(object sender, string? property)
    {
        if (ReferenceEquals(sender, _activeProfile))
        {
            Engine.Config = BuildConfig();
            switch (property)
            {
                case nameof(ClickProfile.Mode):
                    Engine.Stop();
                    _holdMode = _activeProfile.Mode == ActivationMode.Hold;
                    if (_holdMode) IsArmed = true;
                    OnPropertyChanged(nameof(IsHoldMode));
                    UpdateStatus();
                    break;
                case nameof(ClickProfile.Trigger):
                    RebindHotkeys();
                    UpdateStatus();
                    break;
                case nameof(ClickProfile.Cps):
                case nameof(ClickProfile.TargetProcess):
                case nameof(ClickProfile.RestrictToTarget):
                    UpdateStatus();
                    break;
            }
        }
        else if (ReferenceEquals(sender, Settings.General))
        {
            switch (property)
            {
                case nameof(GeneralSettings.StartWithWindows):
                    if (!StartupManager.Apply(Settings.General.StartWithWindows))
                        Notify?.Invoke(Loc.T("C.Toast.Startup"), Loc.T("C.Toast.Startup.Detail"), ToastKind.Warning);
                    break;
                case nameof(GeneralSettings.Language):
                    Loc.Apply(Settings.General.Language);
                    break;
                case nameof(GeneralSettings.SafeLimit):
                case nameof(GeneralSettings.SafeLimitCps):
                    Engine.Config = BuildConfig();
                    break;
                case nameof(GeneralSettings.EmergencyStop):
                case nameof(GeneralSettings.ToggleHud):
                case nameof(GeneralSettings.EditHud):
                    RebindHotkeys();
                    break;
            }
        }
        else if (ReferenceEquals(sender, Settings.Profiles))
        {
            DeleteProfileCommand.RaiseCanExecuteChanged();
        }
        else if (ReferenceEquals(sender, Settings.Hud) && property == nameof(HudSettings.ImagePath))
        {
            ClearImageCommand.RaiseCanExecuteChanged();
        }
    }

    private void RebindHotkeys()
    {
        var g = Settings.General;
        Input.SetBindings(new[]
        {
            (_activeProfile.Trigger, BindTrigger),
            (g.EmergencyStop, BindEmergency),
            (g.ToggleHud, BindToggleHud),
            (g.EditHud, BindEditHud),
        });

        var named = new (string name, Hotkey key)[]
        {
            (Loc.T("C.Shortcut.StartStop"), _activeProfile.Trigger),
            (Loc.T("C.Shortcut.Emergency"), g.EmergencyStop),
            (Loc.T("C.Shortcut.ToggleHud"), g.ToggleHud),
            (Loc.T("C.Shortcut.EditHud"), g.EditHud),
        };
        string? warning = _activeProfile.Trigger.IsEmpty ? Loc.T("C.Shortcut.None") : null;
        for (int i = 0; i < named.Length && warning == null; i++)
            for (int j = i + 1; j < named.Length; j++)
                if (!named[i].key.IsEmpty && named[i].key == named[j].key)
                {
                    warning = Loc.F("C.Shortcut.Clash", named[i].name, named[j].name, named[i].key);
                    break;
                }
        ShortcutWarning = warning;
    }

    // Hook thread ─ keep these tiny.
    private void OnHotkeyPressed(int id)
    {
        switch (id)
        {
            case BindTrigger:
                if (_holdMode) { if (_armedFlag) Engine.Start(); }
                else Engine.Toggle();
                break;
            case BindEmergency:
                Engine.Stop();
                _dispatcher.BeginInvoke(() => EmergencyStop(fromHotkey: true));
                break;
            case BindToggleHud:
                _dispatcher.BeginInvoke(() => Settings.Hud.Enabled = !Settings.Hud.Enabled);
                break;
            case BindEditHud:
                _dispatcher.BeginInvoke(() => Hud.EditMode = !Hud.EditMode);
                break;
        }
    }

    private void OnHotkeyReleased(int id)
    {
        if (id == BindTrigger && _holdMode) Engine.Stop();
    }

    private void OnEngineStateChanged(EngineState state)
    {
        EngineState = Engine.State; // latest, in case several transitions were queued
        IsRunning = Engine.IsActive;
        OnPropertyChanged(nameof(IsClicking));
        UpdateStatus();
        UpdateSamplerState();
        Sample(force: true);
    }

    private void UpdateStatus()
    {
        string trigger = _activeProfile.Trigger.IsEmpty ? Loc.T("C.TheButton") : _activeProfile.Trigger.ToString();
        if (IsHoldMode && !IsArmed)
        {
            StatusKind = StatusKind.Disarmed;
            StatusTitle = Loc.T("C.Status.Disarmed");
            StatusDetail = Loc.T("C.Status.Disarmed.Detail");
        }
        else if (!Engine.IsActive)
        {
            StatusKind = StatusKind.Ready;
            StatusTitle = Loc.T("C.Status.Ready");
            StatusDetail = Loc.F(IsHoldMode ? "C.Status.Ready.Hold" : "C.Status.Ready.Toggle", trigger);
        }
        else
        {
            switch (Engine.State)
            {
                case EngineState.PausedSelfFocused:
                    StatusKind = StatusKind.Paused;
                    StatusTitle = Loc.T("C.Status.Paused");
                    StatusDetail = Loc.T("C.Status.Paused.Detail");
                    break;
                case EngineState.PausedTargetNotFocused:
                    StatusKind = StatusKind.Paused;
                    StatusTitle = Loc.T("C.Status.Waiting");
                    StatusDetail = Loc.F("C.Status.Waiting.Detail", _activeProfile.TargetProcess);
                    break;
                default:
                    StatusKind = StatusKind.Clicking;
                    StatusTitle = Loc.T("C.Status.Clicking");
                    StatusDetail = Loc.F(IsHoldMode ? "C.Status.Clicking.Hold" : "C.Status.Clicking.Toggle", trigger);
                    break;
            }
        }
        OnPropertyChanged(nameof(PowerAction));
        OnPropertyChanged(nameof(PowerOn));
        TrayStateChanged?.Invoke();
    }

    public event Action? TrayStateChanged;

    // ───────────────────────────── Sampling ─────────────────────────────

    /// <summary>
    /// Runs only while something is on screen. Fast (10 Hz) while clicks are flowing so the
    /// live CPS feels immediate, slow (2 Hz) when idle — just enough for the session timer.
    /// </summary>
    public void UpdateSamplerState()
    {
        bool observed = MainWindowVisible || Hud.IsShown;
        if (!observed)
        {
            _sampler.Stop();
            return;
        }
        bool busy = Engine.IsActive || Live.LiveCps > 0;
        var interval = TimeSpan.FromMilliseconds(busy ? 100 : 500);
        if (_sampler.Interval != interval) _sampler.Interval = interval;
        if (!_sampler.IsEnabled)
        {
            _metricsCountdown = 0;
            _sampler.Start();
            Sample(force: true);
        }
    }

    private void Sample(bool force = false)
    {
        var snapshot = Stats.Snapshot();
        Live.ApplySnapshot(snapshot, _activeProfile.Cps);

        double elapsedMs = force ? 0 : _sampler.Interval.TotalMilliseconds;
        _metricsCountdown -= (int)elapsedMs;
        if (_metricsCountdown <= 0 || force)
        {
            Metrics.Sample();
            Live.CpuPercent = Math.Round(Metrics.CpuPercent, 1);
            Live.MemoryMb = Math.Round(Metrics.PrivateMb, 1);
            _metricsCountdown = 1000;
        }

        if (GameFps.State == GameFpsState.Running)
        {
            // Follow whatever is focused (the game while playing); keep the last game while Cadence has focus.
            nint fg = Cadence.Native.NativeMethods.GetForegroundWindow();
            if (fg != 0)
            {
                Cadence.Native.NativeMethods.GetWindowThreadProcessId(fg, out uint pid);
                if (pid != (uint)Environment.ProcessId) GameFps.TrackedPid = (int)pid;
            }
        }
        Live.GameFpsAvailable = GameFps.State == GameFpsState.Running;
        Live.GameFpsNeedsAdmin = GameFps.State == GameFpsState.NeedsAdmin;
        Live.GameFps = Math.Round(GameFps.Fps());

        if (!force)
        {
            // History has a fixed 250 ms cadence regardless of sampler speed.
            _historyCountdown -= (int)elapsedMs;
            for (int i = 0; _historyCountdown <= 0 && i < 4; i++)
            {
                Live.PushHistory(snapshot.LiveCps);
                _historyCountdown += 250;
            }
            if (_historyCountdown <= 0) _historyCountdown = 250;
        }

        // Drop to the slow cadence once the CPS readout has settled at zero.
        if (!Engine.IsActive && Live.LiveCps == 0 && _sampler.Interval.TotalMilliseconds < 500)
            UpdateSamplerState();
    }

    /// <summary>
    /// Relaunches Cadence elevated (UAC prompt) so the game FPS can be measured. The new instance
    /// waits for this one to exit before claiming the single-instance lock.
    /// </summary>
    private void RestartAsAdmin()
    {
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!, $"--wait-for {Environment.ProcessId}")
            {
                UseShellExecute = true,
                Verb = "runas",
            };
            Process.Start(start);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return; // UAC prompt declined
        }
        (Application.Current as App)?.RequestExit();
    }

    public void Dispose()
    {
        _sampler.Stop();
        Engine.Stop();
        Hud.Dispose();
        Input.Dispose();
        Engine.Dispose();
        GameFps.Dispose();
        Store.Save();
    }
}
