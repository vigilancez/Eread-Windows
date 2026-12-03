namespace EreadWindows.Core.Models;

/// <summary>
/// Actions available in the PDF floating selection secondary menu.
/// </summary>
public enum PdfSelectionAction
{
    DictLookup = 0,
    LiteralTranslate = 1,
    WhyTranslate = 2,
    ContextTranslate = 3,
    AiWordDeep = 4,
    Copy = 5,
    ReadAloud = 6
}

/// <summary>
/// A bindable keyboard or mouse side-button shortcut (using standard Windows Virtual-Key codes).
/// VirtualKeyCode == 0 represents an unbound shortcut.
/// </summary>
public sealed class ShortcutBinding
{
    public const int VkXButton1 = 0x05;
    public const int VkXButton2 = 0x06;
    public const int VkEscape = 0x1B;

    public int VirtualKeyCode { get; set; }
    public bool Ctrl { get; set; }
    public bool Alt { get; set; }
    public bool Shift { get; set; }

    public ShortcutBinding()
    {
    }

    public ShortcutBinding(int virtualKeyCode, bool ctrl = false, bool alt = false, bool shift = false)
    {
        VirtualKeyCode = virtualKeyCode;
        Ctrl = ctrl;
        Alt = alt;
        Shift = shift;
    }

    public static ShortcutBinding Unbound => new(0);

    public bool IsBound => VirtualKeyCode > 0 && !IsModifierKey(VirtualKeyCode) && VirtualKeyCode != VkEscape;

    public bool IsMouseSideButton => VirtualKeyCode is VkXButton1 or VkXButton2;

    public ShortcutBinding Clone() => new(VirtualKeyCode, Ctrl, Alt, Shift);

    public void Normalize()
    {
        if (VirtualKeyCode <= 0 || IsModifierKey(VirtualKeyCode) || VirtualKeyCode == VkEscape)
        {
            VirtualKeyCode = 0;
            Ctrl = false;
            Alt = false;
            Shift = false;
        }
    }

    public bool Matches(int virtualKeyCode, bool ctrl, bool alt, bool shift)
    {
        if (!IsBound) return false;
        return VirtualKeyCode == virtualKeyCode &&
               Ctrl == ctrl &&
               Alt == alt &&
               Shift == shift;
    }

    public bool EqualsBinding(ShortcutBinding? other)
    {
        if (other is null || !IsBound || !other.IsBound) return false;
        return VirtualKeyCode == other.VirtualKeyCode &&
               Ctrl == other.Ctrl &&
               Alt == other.Alt &&
               Shift == other.Shift;
    }

    public string ToDisplayString()
    {
        if (!IsBound) return "未绑定";

        var parts = new List<string>(4);
        if (Ctrl) parts.Add("Ctrl");
        if (Alt) parts.Add("Alt");
        if (Shift) parts.Add("Shift");
        parts.Add(FormatKeyName(VirtualKeyCode));
        return string.Join(" + ", parts);
    }

    public static bool IsModifierKey(int vk) => vk is
        0x10 or // VK_SHIFT
        0x11 or // VK_CONTROL
        0x12 or // VK_MENU (Alt)
        0x5B or // VK_LWIN
        0x5C or // VK_RWIN
        0xA0 or // VK_LSHIFT
        0xA1 or // VK_RSHIFT
        0xA2 or // VK_LCONTROL
        0xA3 or // VK_RCONTROL
        0xA4 or // VK_LMENU
        0xA5;   // VK_RMENU

    public static string FormatKeyName(int vk)
    {
        if (vk >= 0x41 && vk <= 0x5A) // A-Z
        {
            return ((char)vk).ToString();
        }
        if (vk >= 0x30 && vk <= 0x39) // 0-9
        {
            return ((char)vk).ToString();
        }
        if (vk >= 0x60 && vk <= 0x69) // Numpad 0-9
        {
            return $"Num{vk - 0x60}";
        }
        if (vk >= 0x70 && vk <= 0x87) // F1-F24
        {
            return $"F{vk - 0x70 + 1}";
        }

        return vk switch
        {
            VkXButton1 => "鼠标侧键1",
            VkXButton2 => "鼠标侧键2",
            0x08 => "Backspace",
            0x09 => "Tab",
            0x0D => "Enter",
            0x13 => "Pause",
            0x14 => "CapsLock",
            0x20 => "Space",
            0x21 => "PageUp",
            0x22 => "PageDown",
            0x23 => "End",
            0x24 => "Home",
            0x25 => "Left",
            0x26 => "Up",
            0x27 => "Right",
            0x28 => "Down",
            0x2C => "PrintScreen",
            0x2D => "Insert",
            0x2E => "Delete",
            0x6A => "Num*",
            0x6B => "Num+",
            0x6D => "Num-",
            0x6E => "Num.",
            0x6F => "Num/",
            0xBA => ";",
            0xBB => "=",
            0xBC => ",",
            0xBD => "-",
            0xBE => ".",
            0xBF => "/",
            0xC0 => "`",
            0xDB => "[",
            0xDC => "\\",
            0xDD => "]",
            0xDE => "'",
            _ => $"Key({vk})"
        };
    }
}

/// <summary>
/// Configurable shortcuts for all PDF selection secondary menu actions.
/// </summary>
public sealed class PdfActionShortcutSettings
{
    public static readonly IReadOnlyList<PdfSelectionAction> OrderedActions =
    [
        PdfSelectionAction.DictLookup,
        PdfSelectionAction.LiteralTranslate,
        PdfSelectionAction.WhyTranslate,
        PdfSelectionAction.ContextTranslate,
        PdfSelectionAction.AiWordDeep,
        PdfSelectionAction.ReadAloud,
        PdfSelectionAction.Copy
    ];

    public ShortcutBinding DictLookup { get; set; } = CreateDefault(PdfSelectionAction.DictLookup);
    public ShortcutBinding LiteralTranslate { get; set; } = CreateDefault(PdfSelectionAction.LiteralTranslate);
    public ShortcutBinding WhyTranslate { get; set; } = CreateDefault(PdfSelectionAction.WhyTranslate);
    public ShortcutBinding ContextTranslate { get; set; } = CreateDefault(PdfSelectionAction.ContextTranslate);
    public ShortcutBinding AiWordDeep { get; set; } = CreateDefault(PdfSelectionAction.AiWordDeep);
    public ShortcutBinding ReadAloud { get; set; } = CreateDefault(PdfSelectionAction.ReadAloud);
    public ShortcutBinding Copy { get; set; } = CreateDefault(PdfSelectionAction.Copy);

    public static ShortcutBinding CreateDefault(PdfSelectionAction action) => action switch
    {
        PdfSelectionAction.DictLookup => new ShortcutBinding(0x31, alt: true),       // Alt + 1
        PdfSelectionAction.LiteralTranslate => new ShortcutBinding(0x32, alt: true), // Alt + 2
        PdfSelectionAction.WhyTranslate => new ShortcutBinding(0x33, alt: true),     // Alt + 3
        PdfSelectionAction.ContextTranslate => new ShortcutBinding(0x34, alt: true), // Alt + 4
        PdfSelectionAction.AiWordDeep => new ShortcutBinding(0x35, alt: true),       // Alt + 5
        PdfSelectionAction.ReadAloud => new ShortcutBinding(0x36, alt: true),        // Alt + 6
        PdfSelectionAction.Copy => new ShortcutBinding(0x43, ctrl: true),            // Ctrl + C
        _ => ShortcutBinding.Unbound
    };

    public static string GetActionLabel(PdfSelectionAction action) => action switch
    {
        PdfSelectionAction.DictLookup => "查词",
        PdfSelectionAction.LiteralTranslate => "直译",
        PdfSelectionAction.WhyTranslate => "为什么",
        PdfSelectionAction.ContextTranslate => "语境翻译",
        PdfSelectionAction.AiWordDeep => "AI 词解",
        PdfSelectionAction.ReadAloud => "朗读",
        PdfSelectionAction.Copy => "复制",
        _ => action.ToString()
    };

    public static string GetActionDescription(PdfSelectionAction action) => action switch
    {
        PdfSelectionAction.DictLookup => "在离线词典中查询选中单词",
        PdfSelectionAction.LiteralTranslate => "发送选中文本到 AI 直译",
        PdfSelectionAction.WhyTranslate => "向 AI 询问选中表达为何这样翻译",
        PdfSelectionAction.ContextTranslate => "结合上下文语境让 AI 翻译",
        PdfSelectionAction.AiWordDeep => "使用 AI 深度解析选中单词",
        PdfSelectionAction.ReadAloud => "发送选中文本到 AI 生成纯净朗读稿（配合网页端朗读播放）",
        PdfSelectionAction.Copy => "复制当前 PDF 选中文本到剪贴板",
        _ => string.Empty
    };

    public ShortcutBinding GetBinding(PdfSelectionAction action) => action switch
    {
        PdfSelectionAction.DictLookup => DictLookup,
        PdfSelectionAction.LiteralTranslate => LiteralTranslate,
        PdfSelectionAction.WhyTranslate => WhyTranslate,
        PdfSelectionAction.ContextTranslate => ContextTranslate,
        PdfSelectionAction.AiWordDeep => AiWordDeep,
        PdfSelectionAction.ReadAloud => ReadAloud,
        PdfSelectionAction.Copy => Copy,
        _ => ShortcutBinding.Unbound
    };

    public void SetBinding(PdfSelectionAction action, ShortcutBinding? binding)
    {
        var copy = binding?.Clone() ?? ShortcutBinding.Unbound;
        copy.Normalize();
        switch (action)
        {
            case PdfSelectionAction.DictLookup:
                DictLookup = copy;
                break;
            case PdfSelectionAction.LiteralTranslate:
                LiteralTranslate = copy;
                break;
            case PdfSelectionAction.WhyTranslate:
                WhyTranslate = copy;
                break;
            case PdfSelectionAction.ContextTranslate:
                ContextTranslate = copy;
                break;
            case PdfSelectionAction.AiWordDeep:
                AiWordDeep = copy;
                break;
            case PdfSelectionAction.ReadAloud:
                ReadAloud = copy;
                break;
            case PdfSelectionAction.Copy:
                Copy = copy;
                break;
        }
    }

    public PdfSelectionAction? FindConflict(PdfSelectionAction targetAction, ShortcutBinding candidate)
    {
        if (!candidate.IsBound) return null;
        foreach (var action in OrderedActions)
        {
            if (action == targetAction) continue;
            if (GetBinding(action).EqualsBinding(candidate))
            {
                return action;
            }
        }
        return null;
    }

    public bool TryMatch(int virtualKeyCode, bool ctrl, bool alt, bool shift, out PdfSelectionAction matchedAction)
    {
        foreach (var action in OrderedActions)
        {
            if (GetBinding(action).Matches(virtualKeyCode, ctrl, alt, shift))
            {
                matchedAction = action;
                return true;
            }
        }

        matchedAction = default;
        return false;
    }

    public void ResetToDefaults()
    {
        foreach (var action in OrderedActions)
        {
            SetBinding(action, CreateDefault(action));
        }
    }

    public void Normalize()
    {
        DictLookup ??= CreateDefault(PdfSelectionAction.DictLookup);
        LiteralTranslate ??= CreateDefault(PdfSelectionAction.LiteralTranslate);
        WhyTranslate ??= CreateDefault(PdfSelectionAction.WhyTranslate);
        ContextTranslate ??= CreateDefault(PdfSelectionAction.ContextTranslate);
        AiWordDeep ??= CreateDefault(PdfSelectionAction.AiWordDeep);
        ReadAloud ??= CreateDefault(PdfSelectionAction.ReadAloud);
        Copy ??= CreateDefault(PdfSelectionAction.Copy);

        DictLookup.Normalize();
        LiteralTranslate.Normalize();
        WhyTranslate.Normalize();
        ContextTranslate.Normalize();
        AiWordDeep.Normalize();
        ReadAloud.Normalize();
        Copy.Normalize();
    }

    public PdfActionShortcutSettings Clone() => new()
    {
        DictLookup = DictLookup.Clone(),
        LiteralTranslate = LiteralTranslate.Clone(),
        WhyTranslate = WhyTranslate.Clone(),
        ContextTranslate = ContextTranslate.Clone(),
        AiWordDeep = AiWordDeep.Clone(),
        ReadAloud = ReadAloud.Clone(),
        Copy = Copy.Clone()
    };
}

