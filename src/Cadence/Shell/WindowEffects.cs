using System;
using static Cadence.Native.NativeMethods;

namespace Cadence.Shell;

/// <summary>DWM effects: dark title/frame, Windows 11 acrylic backdrop, corner rounding, blur-behind for layered windows.</summary>
public static unsafe class WindowEffects
{
    /// <summary>Windows 11 22H2+ exposes the system backdrop attribute.</summary>
    public static bool SupportsSystemBackdrop => Environment.OSVersion.Version.Build >= 22621;

    public static void UseDarkFrame(nint hwnd)
    {
        int on = 1;
        DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, in on, sizeof(int));
    }

    /// <summary>Applies acrylic behind the whole client area. Returns false when unsupported.</summary>
    public static bool TryApplyAcrylic(nint hwnd)
    {
        if (!SupportsSystemBackdrop) return false;
        UseDarkFrame(hwnd);
        var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        DwmExtendFrameIntoClientArea(hwnd, in margins);
        int backdrop = DWMSBT_TRANSIENTWINDOW;
        return DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, in backdrop, sizeof(int)) == 0;
    }

    /// <summary>Removes the 1px frame Windows 11 draws around top-level windows (visible on borderless overlays).</summary>
    public static void HideBorder(nint hwnd)
    {
        int none = unchecked((int)0xFFFFFFFE); // DWMWA_COLOR_NONE
        DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, in none, sizeof(int));
    }

    public static void SetCornerPreference(nint hwnd, int preference)
        => DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, in preference, sizeof(int));

    /// <summary>Blur-behind for a per-pixel transparent (layered) window. The tint is supplied by WPF content.</summary>
    public static void SetBlurBehind(nint hwnd, bool enabled)
    {
        var accent = new ACCENT_POLICY { AccentState = enabled ? ACCENT_ENABLE_BLURBEHIND : ACCENT_DISABLED };
        var data = new WINDOWCOMPOSITIONATTRIBDATA
        {
            Attrib = WCA_ACCENT_POLICY,
            pvData = &accent,
            cbData = sizeof(ACCENT_POLICY),
        };
        SetWindowCompositionAttribute(hwnd, ref data);
    }
}
