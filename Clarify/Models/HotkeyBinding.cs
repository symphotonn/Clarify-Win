using System.Text;

namespace Clarify.Windows.Models;

public sealed class HotkeyBinding
{
    // Defaults are Ctrl+Shift modifiers — Alt+Space is the Windows window system menu,
    // so it's a poor global hotkey (it fights every window).
    public bool UseAlt { get; set; }
    public bool UseCtrl { get; set; } = true;
    public bool UseShift { get; set; } = true;
    public bool UseWin { get; set; }
    public uint VirtualKey { get; set; } = 0x20;

    /// <summary>A shortcut turned off: nothing is registered for it.</summary>
    public static HotkeyBinding Off => new() { UseCtrl = false, UseShift = false, VirtualKey = 0 };

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsOff => VirtualKey == 0;

    /// <summary>Capture-and-explain hotkey: Ctrl+Shift+Space.</summary>
    public static HotkeyBinding Default => new();

    /// <summary>Quick search (type a word to look up): Ctrl+Shift+F.</summary>
    public static HotkeyBinding QuickSearchDefault => new()
    {
        UseCtrl = true,
        UseShift = true,
        VirtualKey = 0x46
    };

    /// <summary>Explain the copied text: Ctrl+Shift+V. Registered globally, so while Clarify runs it
    /// replaces "paste as plain text" in apps that use the same keys; it can be changed in Settings.</summary>
    public static HotkeyBinding ClipboardDefault => new()
    {
        UseCtrl = true,
        UseShift = true,
        VirtualKey = 0x56
    };

    /// <summary>Screenshot-and-explain hotkey: Ctrl+Alt+Space.</summary>
    public static HotkeyBinding ScreenshotDefault => new()
    {
        UseCtrl = true,
        UseAlt = true,
        UseShift = false,
        VirtualKey = 0x20
    };

    public uint ModifierMask
    {
        get
        {
            uint modifiers = 0;
            if (UseAlt) modifiers |= 0x0001;
            if (UseCtrl) modifiers |= 0x0002;
            if (UseShift) modifiers |= 0x0004;
            if (UseWin) modifiers |= 0x0008;
            return modifiers;
        }
    }

    public string DisplayText
    {
        get
        {
            if (IsOff)
                return Clarify.Windows.Resources.Strings.SettingsShortcutOff;
            var builder = new StringBuilder();
            if (UseCtrl) builder.Append("Ctrl+");
            if (UseAlt) builder.Append("Alt+");
            if (UseShift) builder.Append("Shift+");
            if (UseWin) builder.Append("Win+");
            builder.Append(VirtualKeyName);
            return builder.ToString();
        }
    }

    public bool HasSameGestureAs(HotkeyBinding? other)
    {
        if (other is null)
            return false;

        return UseAlt == other.UseAlt &&
               UseCtrl == other.UseCtrl &&
               UseShift == other.UseShift &&
               UseWin == other.UseWin &&
               VirtualKey == other.VirtualKey;
    }

    public HotkeyBinding Clone() =>
        new()
        {
            UseAlt = UseAlt,
            UseCtrl = UseCtrl,
            UseShift = UseShift,
            UseWin = UseWin,
            VirtualKey = VirtualKey
        };

    private string VirtualKeyName => VirtualKey switch
    {
        0x20 => "Space",
        0x08 => "Backspace",
        0x09 => "Tab",
        0x0D => "Enter",
        0x1B => "Escape",
        0x21 => "PageUp",
        0x22 => "PageDown",
        0x23 => "End",
        0x24 => "Home",
        0x25 => "Left",
        0x26 => "Up",
        0x27 => "Right",
        0x28 => "Down",
        0x2D => "Insert",
        0x2E => "Delete",
        >= 0x70 and <= 0x87 => $"F{VirtualKey - 0x70 + 1}",
        >= 0x30 and <= 0x39 => ((char)VirtualKey).ToString(),
        >= 0x41 and <= 0x5A => ((char)VirtualKey).ToString(),
        _ => $"0x{VirtualKey:X2}"
    };
}
