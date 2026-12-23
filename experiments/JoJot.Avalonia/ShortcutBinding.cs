using Avalonia.Input;
using JoJot.AvaloniaExperiment.Platform;

namespace JoJot.AvaloniaExperiment;

internal sealed record ShortcutKeys(params string[] Parts)
{
    internal string Label => string.Join(" + ", Parts);
}

/// <summary>Persisted modifier flags and virtual key shared by the platform adapters.</summary>
internal readonly record struct ShortcutBinding(uint Modifiers, uint VirtualKey)
{
    internal static ShortcutBinding Default => new(0x000C, 0x4E);

    internal ShortcutKeys Display
    {
        get
        {
            var mac = OperatingSystem.IsMacOS();
            var parts = new List<string>(5);
            if ((Modifiers & 8) != 0) parts.Add(mac ? "Command" : OperatingSystem.IsLinux() ? "Super" : "Win");
            if ((Modifiers & 2) != 0) parts.Add("Ctrl");
            if ((Modifiers & 1) != 0) parts.Add(mac ? "Option" : "Alt");
            if ((Modifiers & 4) != 0) parts.Add("Shift");
            parts.Add(GlobalHotkey.KeyName(VirtualKey));
            return new ShortcutKeys([.. parts]);
        }
    }

    internal static ShortcutBinding FromKey(Key key, KeyModifiers modifiers)
    {
        uint vk;
        if (key is >= Key.A and <= Key.Z) vk = (uint)(key - Key.A) + 0x41;
        else if (key is >= Key.D0 and <= Key.D9) vk = (uint)(key - Key.D0) + 0x30;
        else if (key is >= Key.F1 and <= Key.F24) vk = (uint)(key - Key.F1) + 0x70;
        else if (key is >= Key.NumPad0 and <= Key.NumPad9) vk = (uint)(key - Key.NumPad0) + 0x60;
        else vk = key.ToString() switch
        {
            "Back" => 0x08, "Tab" => 0x09, "Return" or "Enter" => 0x0D,
            "Pause" => 0x13, "Capital" or "CapsLock" => 0x14, "Escape" => 0x1B,
            "Space" => 0x20, "PageUp" or "Prior" => 0x21, "PageDown" or "Next" => 0x22,
            "End" => 0x23, "Home" => 0x24, "Left" => 0x25, "Up" => 0x26,
            "Right" => 0x27, "Down" => 0x28, "Insert" => 0x2D, "Delete" => 0x2E,
            "Multiply" => 0x6A, "Add" => 0x6B, "Separator" => 0x6C,
            "Subtract" => 0x6D, "Decimal" => 0x6E, "Divide" => 0x6F,
            "NumLock" => 0x90, "Scroll" => 0x91,
            "OemSemicolon" or "Oem1" => 0xBA, "OemPlus" => 0xBB,
            "OemComma" => 0xBC, "OemMinus" => 0xBD, "OemPeriod" => 0xBE,
            "OemQuestion" or "Oem2" => 0xBF, "OemTilde" or "Oem3" => 0xC0,
            "OemOpenBrackets" or "Oem4" => 0xDB, "OemPipe" or "Oem5" => 0xDC,
            "OemCloseBrackets" or "Oem6" => 0xDD, "OemQuotes" or "Oem7" => 0xDE,
            "Oem8" => 0xDF, "OemBackslash" or "Oem102" => 0xE2,
            _ => 0
        };
        uint flags = 0;
        if (modifiers.HasFlag(KeyModifiers.Alt)) flags |= 1;
        if (modifiers.HasFlag(KeyModifiers.Control)) flags |= 2;
        if (modifiers.HasFlag(KeyModifiers.Shift)) flags |= 4;
        if (modifiers.HasFlag(KeyModifiers.Meta)) flags |= 8;
        return new ShortcutBinding(flags, vk);
    }

    internal async Task<bool> TryApplyAsync(ShortcutBinding previous, Func<ShortcutBinding, bool> register,
        Func<uint, uint, Task> persist)
    {
        var committed = false;
        try
        {
            if (!register(this))
                return false;
            await persist(Modifiers, VirtualKey);
            committed = true;
            return true;
        }
        finally
        {
            // A rejected registration or failed write must also restore the live shortcut.
            if (!committed && !register(previous))
                throw new InvalidOperationException("Could not restore the previous global shortcut.");
        }
    }
}
