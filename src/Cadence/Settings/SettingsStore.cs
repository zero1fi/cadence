using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Threading;
using Cadence.Core;

namespace Cadence.Settings;

/// <summary>
/// Loads and persists <see cref="AppSettings"/> as JSON in %APPDATA%\Cadence. Every nested
/// settings object is observed; changes are coalesced and written atomically after a short delay.
/// </summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly DispatcherTimer _debounce;
    private readonly HashSet<INotifyPropertyChanged> _observed = new();

    /// <summary>CADENCE_DATA_DIR redirects all data (used by the developer harness to stay isolated).</summary>
    public static string DataDirectory =>
        Environment.GetEnvironmentVariable("CADENCE_DATA_DIR") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Cadence");

    public static bool IsIsolated => Environment.GetEnvironmentVariable("CADENCE_DATA_DIR") is { Length: > 0 };

    public static string MediaDirectory => Path.Combine(DataDirectory, "media");
    public static string LogDirectory => Path.Combine(DataDirectory, "logs");
    public string FilePath { get; } = Path.Combine(DataDirectory, "settings.json");

    public AppSettings Settings { get; }

    /// <summary>Raised (UI thread) for any change anywhere in the settings tree.</summary>
    public event Action<object, string?>? Changed;

    public SettingsStore()
    {
        Settings = Load();
        _debounce = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(600) };
        _debounce.Tick += (_, _) => { _debounce.Stop(); Save(); };
        Observe(Settings);
        Observe(Settings.Hud);
        Observe(Settings.General);
        Observe(Settings.Window);
        foreach (var p in Settings.Profiles) Observe(p);
        Settings.Profiles.CollectionChanged += OnProfilesChanged;
        if (_upgraded) Save(); // persist migrations right away
    }

    private bool _upgraded;

    private AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Options);
                if (loaded != null)
                {
                    _upgraded = loaded.Schema < AppSettings.CurrentSchema;
                    return Sanitize(loaded);
                }
            }
        }
        catch (Exception ex)
        {
            // Corrupt file: keep a copy for inspection and start fresh rather than crash.
            ErrorLog.Write("Settings load failed", ex);
            try { File.Copy(FilePath, FilePath + ".corrupt", overwrite: true); } catch { /* best effort */ }
        }
        return AppSettings.CreateDefault();
    }

    private static AppSettings Sanitize(AppSettings s)
    {
        s.Profiles ??= new();
        s.Hud ??= new();
        s.General ??= new();
        s.Window ??= new();
        var unique = s.Profiles.Where(p => p != null).GroupBy(p => p.Id).Select(g => g.First()).ToList();
        s.Profiles = new(unique);
        if (s.Schema < 2)
        {
            // v2 introduced the built-in presets: add them in front of the user's own profiles.
            var presets = ClickProfile.CreatePresets();
            for (int i = presets.Length - 1; i >= 0; i--)
                if (s.Profiles.All(p => p.Id != presets[i].Id)) s.Profiles.Insert(0, presets[i]);
            s.Schema = AppSettings.CurrentSchema;
        }
        if (s.Schema < 3)
        {
            // v3: the 1000 CPS Ultra preset could crash the Roblox client; bring it to a safe rate.
            var ultra = s.Profiles.FirstOrDefault(p => p.Id == ClickProfile.UltraId);
            if (ultra != null && ultra.Cps > 100) ultra.Cps = 100;
            s.Schema = AppSettings.CurrentSchema;
        }
        if (s.Profiles.Count == 0) s.Profiles.Add(ClickProfile.CreateDefault("Default"));
        if (s.Profiles.All(p => p.Id != s.ActiveProfileId)) s.ActiveProfileId = s.Profiles[0].Id;
        foreach (var p in s.Profiles)
        {
            if (string.IsNullOrWhiteSpace(p.Name)) p.Name = "Profile";
            p.TargetProcess ??= "RobloxPlayerBeta";
        }
        if (s.Hud.ImagePath is { } path && !File.Exists(path)) s.Hud.ImagePath = null;
        s.Hud.AccentColor = ColorUtil.NormalizeHex(s.Hud.AccentColor, "#7C8CFF");
        s.Hud.TextColor = ColorUtil.NormalizeHex(s.Hud.TextColor, "#F3F5FA");
        s.Hud.SecondaryColor = ColorUtil.NormalizeHex(s.Hud.SecondaryColor, "#FF5DA2");
        s.Hud.BackgroundColor = ColorUtil.NormalizeHex(s.Hud.BackgroundColor, "#0C0E15");
        return s;
    }

    public void Save()
    {
        _debounce.Stop();
        try
        {
            Directory.CreateDirectory(DataDirectory);
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Settings, Options));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            ErrorLog.Write("Settings save failed", ex);
        }
    }

    /// <summary>Restores every setting to its default while keeping object identity (bindings stay intact).</summary>
    public void ResetToDefaults()
    {
        var defaults = AppSettings.CreateDefault();
        SettingsCopier.CopyScalars(defaults.Hud, Settings.Hud);
        SettingsCopier.CopyScalars(defaults.General, Settings.General);
        Settings.Profiles.Clear();
        foreach (var p in defaults.Profiles) Settings.Profiles.Add(p);
        Settings.ActiveProfileId = defaults.ActiveProfileId;
        Save();
    }

    private void Observe(INotifyPropertyChanged source)
    {
        if (_observed.Add(source)) source.PropertyChanged += OnChanged;
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender == null) return;
        _debounce.Stop();
        _debounce.Start();
        Changed?.Invoke(sender, e.PropertyName);
    }

    private void OnProfilesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems != null)
            foreach (ClickProfile p in e.NewItems) Observe(p);
        if (e.OldItems != null)
            foreach (ClickProfile p in e.OldItems)
                if (_observed.Remove(p)) p.PropertyChanged -= OnChanged;
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            foreach (var stale in _observed.OfType<ClickProfile>().Where(p => !Settings.Profiles.Contains(p)).ToList())
            {
                _observed.Remove(stale);
                stale.PropertyChanged -= OnChanged;
            }
        }
        _debounce.Stop();
        _debounce.Start();
        Changed?.Invoke(Settings.Profiles, nameof(AppSettings.Profiles));
    }
}

internal static class SettingsCopier
{
    /// <summary>Copies every public read/write property that isn't a collection or nested settings object.</summary>
    public static void CopyScalars<T>(T from, T to) where T : ObservableObject
    {
        foreach (PropertyInfo prop in typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!prop.CanRead || !prop.CanWrite) continue;
            if (prop.GetCustomAttribute<JsonIgnoreAttribute>() != null) continue;
            Type t = prop.PropertyType;
            if (typeof(ObservableObject).IsAssignableFrom(t) || typeof(System.Collections.IEnumerable).IsAssignableFrom(t) && t != typeof(string))
                continue;
            prop.SetValue(to, prop.GetValue(from));
        }
    }
}
