using System;
using System.Windows.Interop;
using Cadence.Shell;
using static Cadence.Native.NativeMethods;

namespace Cadence.Overlay;

/// <summary>
/// System blur for the HUD. DWM ignores window regions for the blur of per-pixel-transparent
/// (layered) windows, which made the blur leak past rounded corners. So the blur lives in its own
/// window placed directly beneath the HUD whose corners DWM rounds; the HUD keeps
/// its antialiased edges on top. The backdrop is click-through and never activates.
/// </summary>
internal sealed class BlurBackdrop : IDisposable
{
    private const int WsPopup = unchecked((int)0x80000000);
    private const uint LwaAlpha = 0x2;
    private const int SwShowNoActivate = 4;
    private const int SwHide = 0;

    private readonly HwndSource _source;
    private int _preference = -1;
    private bool _visible;

    public BlurBackdrop()
    {
        var p = new HwndSourceParameters("CadenceHudBackdrop")
        {
            WindowStyle = WsPopup,
            ExtendedWindowStyle = (int)(WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOPMOST),
            Width = 1,
            Height = 1,
        };
        _source = new HwndSource(p);
        SetLayeredWindowAttributes(_source.Handle, 0, 255, LwaAlpha); // opaque, but lets clicks through
        WindowEffects.HideBorder(_source.Handle);
        WindowEffects.SetBlurBehind(_source.Handle, true);
    }

    /// <summary>
    /// Matches the HUD's physical rect and stacks just below it. Corners are clipped by DWM's own
    /// rounding (which, unlike window regions, also clips the blur of layered windows). When the HUD
    /// is rounder than DWM's ~8 px corner, the backdrop is inset just enough to stay inside the curve.
    /// </summary>
    public void Sync(nint hud, RECT r, int radiusPx, double scale, bool visible)
    {
        nint h = _source.Handle;
        if (!visible || r.Width <= 0 || r.Height <= 0)
        {
            if (_visible) { ShowWindow(h, SwHide); _visible = false; }
            return;
        }

        int dwmRadius = (int)Math.Round(8 * scale);
        int preference = radiusPx <= 0 ? DWMWCP_DONOTROUND : radiusPx < dwmRadius ? DWMWCP_ROUNDSMALL : DWMWCP_ROUND;
        if (preference != _preference)
        {
            _preference = preference;
            WindowEffects.SetCornerPreference(h, preference);
        }
        // Inset so a radius-8 rounded rect fits inside the HUD's radius-R rounded rect: d ≥ (R − 8)(1 − 1/√2).
        int inset = preference == DWMWCP_ROUND ? (int)Math.Ceiling(Math.Max(0, radiusPx - dwmRadius) * 0.3) + 1 : 1;
        SetWindowPos(h, hud, r.Left + inset, r.Top + inset, r.Width - inset * 2, r.Height - inset * 2, SWP_NOACTIVATE | SWP_NOOWNERZORDER);
        if (!_visible) { ShowWindow(h, SwShowNoActivate); _visible = true; }
    }

    public void Dispose() => _source.Dispose();
}
