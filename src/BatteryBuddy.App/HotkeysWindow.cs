using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BatteryBuddy.Pet.Ui;

namespace BatteryBuddy.App;

/// <summary>
/// Records a shortcut per mouse channel: click a box, press the keys. Saved shortcuts are paused while it's open,
/// so pressing one records it instead of switching the mouse.
/// </summary>
sealed class HotkeysWindow : Window
{
    const int Channels = 3;
    const string Prompt = "Press keys…";
    const string NoneText = "(none)";

    readonly PetController _controller;
    readonly Hotkey?[] _keys = new Hotkey?[Channels + 1];   // by channel number
    readonly TextBox[] _boxes = new TextBox[Channels + 1];
    readonly TextBlock[] _notes = new TextBlock[Channels + 1];
    int? _recording;

    public HotkeysWindow(PetController controller)
    {
        _controller = controller;
        Title = "Channel shortcuts";
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;   // over the pet, which stays topmost
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;

        foreach (var hotkey in controller.Hotkeys)
            if (hotkey.Channel is >= 1 and <= Channels) _keys[hotkey.Channel] = hotkey;

        var grid = new Grid { Margin = new Thickness(16) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        AddRow(grid, new TextBlock
        {
            Text = "Switch the mouse to a channel from the keyboard.\nClick a box, then press the keys.",
            Foreground = Brushes.DimGray,
            Margin = new Thickness(0, 0, 0, 12),
        }, span: 3);

        for (int channel = 1; channel <= Channels; channel++)
        {
            int row = grid.RowDefinitions.Count;
            AddRow(grid, new TextBlock { Text = $"Channel {channel}", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) });
            var box = new TextBox { IsReadOnly = true, IsReadOnlyCaretVisible = false, Padding = new Thickness(4, 3, 4, 3), Cursor = Cursors.Hand };
            int ch = channel;
            box.GotKeyboardFocus += (_, _) => StartRecording(ch);
            box.LostKeyboardFocus += (_, _) => StopRecording(ch);
            box.PreviewMouseDown += (_, _) => { if (box.IsKeyboardFocused && _recording != ch) StartRecording(ch); };
            box.PreviewKeyDown += (_, e) => OnKey(ch, e);
            Grid.SetRow(box, row);
            Grid.SetColumn(box, 1);
            grid.Children.Add(box);
            _boxes[channel] = box;

            var clear = new Button { Content = "Clear", Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(10, 2, 10, 2), Focusable = false };
            clear.Click += (_, _) => { _keys[ch] = null; Note(ch, null); Show(ch); };
            Grid.SetRow(clear, row);
            Grid.SetColumn(clear, 2);
            grid.Children.Add(clear);

            var note = new TextBlock { Foreground = Brushes.Firebrick, FontSize = 12, Margin = new Thickness(0, 2, 0, 6) };
            _notes[channel] = note;
            AddRow(grid, note, column: 1, span: 2);
            Show(channel);
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        var save = new Button { Content = "Save", IsDefault = true, MinWidth = 80, Padding = new Thickness(0, 3, 0, 3) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80, Padding = new Thickness(0, 3, 0, 3), Margin = new Thickness(8, 0, 0, 0) };
        save.Click += (_, _) => Save();
        buttons.Children.Add(save);
        buttons.Children.Add(cancel);
        AddRow(grid, buttons, span: 3);

        Content = grid;
        _controller.PauseHotkeys();
        Closed += (_, _) => _controller.ResumeHotkeys();
        Loaded += (_, _) => save.Focus();   // not a box: opening shouldn't start recording
    }

    static void AddRow(Grid grid, UIElement element, int column = 0, int span = 1)
    {
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(element, grid.RowDefinitions.Count - 1);
        Grid.SetColumn(element, column);
        Grid.SetColumnSpan(element, span);
        grid.Children.Add(element);
    }

    void StartRecording(int channel)
    {
        _recording = channel;
        _boxes[channel].Text = Prompt;
    }

    void StopRecording(int channel)
    {
        if (_recording == channel) _recording = null;
        Show(channel);
    }

    void Show(int channel) => _boxes[channel].Text =
        _recording == channel ? Prompt : _keys[channel]?.Text ?? NoneText;

    void Note(int channel, string? text) => _notes[channel].Text = text ?? "";

    void OnKey(int channel, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
        // Tab moves on, Enter saves, Esc cancels — unless held with Ctrl, Alt or Win.
        var mods = Modifiers();
        bool chorded = (mods & (HotkeyModifiers.Ctrl | HotkeyModifiers.Alt | HotkeyModifiers.Win)) != 0;
        if (!chorded && key is Key.Tab or Key.Enter or Key.Escape) return;
        e.Handled = true;
        if (_recording != channel) StartRecording(channel);
        if (!chorded && mods == HotkeyModifiers.None && key is Key.Back or Key.Delete)
        {
            _keys[channel] = null;
            Note(channel, null);
            _boxes[channel].Text = NoneText;
            return;
        }

        int vk = KeyInterop.VirtualKeyFromKey(key);
        if (vk == 0) return;
        if (Hotkey.IsModifierKey(vk))
        {
            _boxes[channel].Text = mods == HotkeyModifiers.None ? Prompt : $"{Hotkey.ModifierText(mods)}+…";
            return;
        }
        var hotkey = new Hotkey(channel, mods, vk);
        if (!hotkey.IsAllowed)
        {
            Note(channel, $"{hotkey.Text} would get in the way of typing: add Ctrl, Alt or Win.");
            _boxes[channel].Text = Prompt;
            return;
        }
        for (int other = 1; other <= Channels; other++)
            if (other != channel && _keys[other] is { } taken && taken.SameKeys(hotkey))
            {
                Note(channel, $"{hotkey.Text} is already channel {other}'s.");
                _boxes[channel].Text = Prompt;
                return;
            }
        _keys[channel] = hotkey;
        Note(channel, null);
        _boxes[channel].Text = hotkey.Text;
    }

    static HotkeyModifiers Modifiers()
    {
        var held = Keyboard.Modifiers;
        var mods = HotkeyModifiers.None;
        if (held.HasFlag(ModifierKeys.Control)) mods |= HotkeyModifiers.Ctrl;
        if (held.HasFlag(ModifierKeys.Alt)) mods |= HotkeyModifiers.Alt;
        if (held.HasFlag(ModifierKeys.Shift)) mods |= HotkeyModifiers.Shift;
        if (held.HasFlag(ModifierKeys.Windows)) mods |= HotkeyModifiers.Win;
        return mods;
    }

    void Save()
    {
        var hotkeys = _keys.OfType<Hotkey>().ToList();
        var failed = _controller.SetHotkeys(hotkeys);
        if (failed.Count == 0)
        {
            Close();
            return;
        }
        // Saved anyway (registered again at the next start, in case the other app has let go). Stay open to say which.
        _controller.PauseHotkeys();
        for (int channel = 1; channel <= Channels; channel++)
            Note(channel, failed.Contains(channel) ? $"{_keys[channel]!.Text} is taken by Windows or another app. Pick another." : null);
    }
}
