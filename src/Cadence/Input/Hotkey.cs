using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json.Serialization;
using static Cadence.Native.NativeMethods;
using Cadence.Core;

namespace Cadence.Input;

[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Ctrl = 1,
    Shift = 2,
    Alt = 4,
    Win = 8,
}

/// <summary>A key or mouse button plus modifiers. <see cref="Vk"/> uses Win32 virtual-key codes (mouse buttons included).</summary>
public readonly record struct Hotkey(int Vk, HotkeyModifiers Modifiers)
{
    public const int VkLButton = 0x01, VkRButton = 0x02, VkMButton = 0x04, VkXButton1 = 0x05, VkXButton2 = 0x06;

    public static Hotkey None => default;

    [JsonIgnore] public bool IsEmpty => Vk == 0;
    [JsonIgnore] public bool IsMouse => IsMouseVk(Vk);

    public static bool IsMouseVk(int vk) => vk is VkLButton or VkRButton or VkMButton or VkXButton1 or VkXButton2;

    public override string ToString() => IsEmpty ? Loc.T("C.NotSet") : Format(Modifiers, Vk);

    public static string Format(HotkeyModifiers mods, int vk)
    {
        var sb = new StringBuilder();
        if (mods.HasFlag(HotkeyModifiers.Ctrl)) sb.Append("Ctrl + ");
        if (mods.HasFlag(HotkeyModifiers.Shift)) sb.Append("Shift + ");
        if (mods.HasFlag(HotkeyModifiers.Alt)) sb.Append("Alt + ");
        if (mods.HasFlag(HotkeyModifiers.Win)) sb.Append("Win + ");
        sb.Append(KeyName(vk));
        return sb.ToString();
    }

    public static bool IsModifierKey(int vk) => vk is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5;

    private static readonly Dictionary<int, string> Names = new()
    {
        [VkXButton1] = "Mouse 4", [VkXButton2] = "Mouse 5",
        [0x08] = "Backspace", [0x09] = "Tab", [0x0D] = "Enter", [0x13] = "Pause", [0x14] = "Caps Lock",
        [0x1B] = "Esc", [0x20] = "Space", [0x21] = "Page Up", [0x22] = "Page Down", [0x23] = "End",
        [0x24] = "Home", [0x25] = "Left", [0x26] = "Up", [0x27] = "Right", [0x28] = "Down",
        [0x2C] = "Print Screen", [0x2D] = "Insert", [0x2E] = "Delete",
        [0x60] = "Num 0", [0x61] = "Num 1", [0x62] = "Num 2", [0x63] = "Num 3", [0x64] = "Num 4",
        [0x65] = "Num 5", [0x66] = "Num 6", [0x67] = "Num 7", [0x68] = "Num 8", [0x69] = "Num 9",
        [0x6A] = "Num *", [0x6B] = "Num +", [0x6D] = "Num -", [0x6E] = "Num .", [0x6F] = "Num /",
        [0x90] = "Num Lock", [0x91] = "Scroll Lock",
        [0xBA] = ";", [0xBB] = "=", [0xBC] = ",", [0xBD] = "-", [0xBE] = ".", [0xBF] = "/", [0xC0] = "`",
        [0xDB] = "[", [0xDC] = "\\", [0xDD] = "]", [0xDE] = "'",
    };

    public static unsafe string KeyName(int vk)
    {
        switch (vk)
        {
            case VkLButton: return Loc.T("C.Key.Left");
            case VkRButton: return Loc.T("C.Key.Right");
            case VkMButton: return Loc.T("C.Key.Middle");
        }
        if (Names.TryGetValue(vk, out var name)) return name;
        if (vk is >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A) return ((char)vk).ToString();
        if (vk is >= 0x70 and <= 0x87) return "F" + (vk - 0x6F);

        // Layout-aware fallback for anything else (OEM keys on non-US layouts, etc.).
        uint scan = MapVirtualKey((uint)vk, 0);
        if (scan != 0)
        {
            char* buffer = stackalloc char[64];
            int len = GetKeyNameText((int)(scan << 16), buffer, 64);
            if (len > 0) return new string(buffer, 0, len);
        }
        return $"Key 0x{vk:X2}";
    }
}
