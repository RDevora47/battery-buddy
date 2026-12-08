using BatteryBuddy.Pet.Ui;

namespace BatteryBuddy.Tests;

public class HotkeyTests
{
    const int F13 = 0x7C, Shift = 0x10, Space = 0x20, LeftWin = 0x5B, NumPad3 = 0x63, Comma = 0xBC;

    [Fact]
    public void Text_names_modifiers_in_order_then_the_key()
    {
        Assert.Equal("Ctrl+Alt+F13", new Hotkey(1, HotkeyModifiers.Alt | HotkeyModifiers.Ctrl, F13).Text);
        Assert.Equal("F13", new Hotkey(1, HotkeyModifiers.None, F13).Text);
        Assert.Equal("Ctrl+Shift+A", new Hotkey(2, HotkeyModifiers.Shift | HotkeyModifiers.Ctrl, 'A').Text);
        Assert.Equal("Win+2", new Hotkey(2, HotkeyModifiers.Win, '2').Text);
        Assert.Equal("Alt+NumPad3", new Hotkey(3, HotkeyModifiers.Alt, NumPad3).Text);
    }

    [Fact]
    public void Function_and_other_non_typing_keys_may_stand_alone()
    {
        Assert.True(new Hotkey(1, HotkeyModifiers.None, F13).IsAllowed);
        Assert.True(new Hotkey(1, HotkeyModifiers.None, 0x13).IsAllowed);   // Pause
    }

    [Fact]
    public void Typing_keys_need_ctrl_alt_or_win()
    {
        Assert.False(new Hotkey(1, HotkeyModifiers.None, 'A').IsAllowed);
        Assert.False(new Hotkey(1, HotkeyModifiers.None, Space).IsAllowed);
        Assert.False(new Hotkey(1, HotkeyModifiers.None, Comma).IsAllowed);
        Assert.False(new Hotkey(1, HotkeyModifiers.Shift, 'A').IsAllowed);   // that's just a capital A
        Assert.True(new Hotkey(1, HotkeyModifiers.Ctrl, 'A').IsAllowed);
        Assert.True(new Hotkey(1, HotkeyModifiers.Win, '1').IsAllowed);
    }

    [Fact]
    public void A_modifier_alone_is_not_a_hotkey()
    {
        Assert.False(new Hotkey(1, HotkeyModifiers.None, Shift).IsAllowed);
        Assert.False(new Hotkey(1, HotkeyModifiers.Ctrl, LeftWin).IsAllowed);
        Assert.True(Hotkey.IsModifierKey(0xA2));   // left Ctrl
    }

    [Fact]
    public void Same_combination_ignores_the_channel()
    {
        Assert.True(new Hotkey(1, HotkeyModifiers.Ctrl, F13).SameKeys(new Hotkey(2, HotkeyModifiers.Ctrl, F13)));
        Assert.False(new Hotkey(1, HotkeyModifiers.Ctrl, F13).SameKeys(new Hotkey(2, HotkeyModifiers.Alt, F13)));
    }
}
