using System.Runtime.InteropServices;
using static Cadence.Native.NativeMethods;

namespace Cadence.Engine;

/// <summary>Thin, allocation-free wrapper over SendInput. Injects at the current cursor position.</summary>
internal static unsafe class InputSender
{
    private static readonly int InputSize = Marshal.SizeOf<INPUT>();

    public static void Down(ClickOutput output, int vk) => Send(output, vk, down: true, up: false);
    public static void Up(ClickOutput output, int vk) => Send(output, vk, down: false, up: true);
    public static void Click(ClickOutput output, int vk) => Send(output, vk, down: true, up: true);

    private static void Send(ClickOutput output, int vk, bool down, bool up)
    {
        INPUT* inputs = stackalloc INPUT[2];
        uint count = 0;

        if (output == ClickOutput.Key)
        {
            uint scan = MapVirtualKey((uint)vk, MAPVK_VK_TO_VSC_EX);
            uint flags = KEYEVENTF_SCANCODE;
            if ((scan & 0xFF00) == 0xE000 || (scan & 0xFF00) == 0xE100) flags |= KEYEVENTF_EXTENDEDKEY;
            ushort wScan = (ushort)(scan & 0xFF);
            if (wScan == 0) return; // key has no scan code (should never happen for validated keys)

            if (down) inputs[count++] = Keyboard((ushort)vk, wScan, flags);
            if (up) inputs[count++] = Keyboard((ushort)vk, wScan, flags | KEYEVENTF_KEYUP);
        }
        else
        {
            (uint downFlag, uint upFlag) = output switch
            {
                ClickOutput.Right => (MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP),
                ClickOutput.Middle => (MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP),
                _ => (MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP),
            };
            if (down) inputs[count++] = Mouse(downFlag);
            if (up) inputs[count++] = Mouse(upFlag);
        }

        SendInput(count, inputs, InputSize);
    }

    private static INPUT Mouse(uint flags) => new()
    {
        type = INPUT_MOUSE,
        u = new INPUTUNION { mi = new MOUSEINPUT { dwFlags = flags, dwExtraInfo = InjectionSignature } },
    };

    private static INPUT Keyboard(ushort vk, ushort scan, uint flags) => new()
    {
        type = INPUT_KEYBOARD,
        u = new INPUTUNION { ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = flags, dwExtraInfo = InjectionSignature } },
    };
}
