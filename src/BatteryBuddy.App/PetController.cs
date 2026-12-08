using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BatteryBuddy.Devices;
using BatteryBuddy.Pet.Animation;
using BatteryBuddy.Pet.Scene;
using BatteryBuddy.Pet.Ui;

namespace BatteryBuddy.App;

/// <summary>The pet frontend. It only sees devices through <see cref="IBatteryBackend"/>, whatever produces them.</summary>
sealed class PetController : IDisposable
{
    static readonly TimeSpan BubbleDuration = TimeSpan.FromSeconds(6);

    // Hidden for now: a triple-click on the pet calls these back. Later: a list the user edits, and a visible way in.
    static readonly RememberedDevice[] Remembered = { new("Buds3 Pro", DeviceKind.Earbuds) };

    readonly PetWindow _window;
    SkinLayout _layout = null!;
    IReadOnlyDictionary<string, Sprite> _sprites = null!;
    PetAnimator _animator = null!;
    readonly Stopwatch _clock = Stopwatch.StartNew();
    WriteableBitmap _bitmap = null!;
    WriteableBitmap _smokeBitmap = null!;
    (string Smoke, string? Leaves)? _smokeShown;   // what _smokeBitmap holds, while shown
    readonly DispatcherTimer _frameTimer;
    readonly DispatcherTimer _idleTimer;
    readonly DispatcherTimer _bubbleTimer;
    readonly IBatteryBackend _backend;
    readonly IDeviceConnector _connector;
    readonly ClickStreak _tripleClick = new(3, TimeSpan.FromMilliseconds(System.Windows.Forms.SystemInformation.DoubleClickTime));
    bool _connecting;
    readonly InputMonitor _input = new();
    // Over full-screen content the pet acts like the pointer: out of sight while the mouse rests.
    readonly FullScreenWatcher _fullScreen;
    readonly FullScreenPeek _peek = new();
    readonly DispatcherTimer _peekTimer = new();
    readonly CancellationTokenSource _cts = new();
    Settings _settings = Settings.Load();
    IReadOnlyList<DevicePlacement> _placements = Array.Empty<DevicePlacement>();
    ComposedFrame? _frame;
    bool _bluetoothOn = true;
    bool _rescanning;
    HostPicker _picker = null!;          // per skin: its frame width places the arc
    DeviceReading? _pickerMouse;         // the mouse the open picker switches
    bool _pickerVerified;
    bool _openingPicker;                 // asking the mouse for its channels
    HotkeyRegistrar? _hotkeys;           // from StartAsync, once the window has its handle
    bool _hotkeySwitching;               // a shortcut is asking or switching the mouse

    public PetController(PetWindow window, IBatteryBackend backend, IDeviceConnector connector)
    {
        _window = window;
        _backend = backend;
        _connector = connector;
        if (!SkinLoader.Exists(_settings.Skin)) _settings = _settings with { Skin = SkinLoader.Default };
        LoadSkin(_settings.Skin);

        _frameTimer = new DispatcherTimer { Interval = PetAnimator.FrameInterval };
        _frameTimer.Tick += (_, _) => Render();
        _idleTimer = new DispatcherTimer();
        _idleTimer.Tick += (_, _) =>
        {
            _window.KeepOnTop();
            Render();
        };
        _bubbleTimer = new DispatcherTimer { Interval = BubbleDuration };
        _bubbleTimer.Tick += (_, _) =>
        {
            _bubbleTimer.Stop();
            _window.HideBubble();
        };
        _backend.Changed += OnDevicesChanged;
        _backend.AvailabilityChanged += (_, on) => OnAvailabilityChanged(on);

        _window.PetClicked += OnPetClicked;
        _window.Moved += SavePosition;
        _window.PetRightClicked += (x, y) => _ = OnPetRightClickedAsync(x, y);
        _window.PetHovered += OnPetHovered;
        _window.Moved += ClosePicker;
        _input.EscapePressed += ClosePicker;
        _input.EscapePressed += () => _window.EndCarry(drop: false);
        // A click the carried pet didn't keep up with, off the window, still drops it.
        _input.MouseClicked += () => { if (_window.IsCarried && !_window.IsMouseOver) _window.EndCarry(drop: true); };
        // A click anywhere off the pet closes the picker; clicks on it are handled by OnPetClicked.
        _input.MouseClicked += () => { if (_picker.IsOpen && !_window.IsMouseOver) ClosePicker(); };
        _input.KeyPressed += () => { _animator.KeyTap(_clock.Elapsed); Render(); };
        _input.MouseClicked += () => { _animator.Click(_clock.Elapsed); Render(); };
        _input.MouseScrolled += () => { _animator.Scroll(_clock.Elapsed); Render(); };

        _fullScreen = new FullScreenWatcher(_window, _window.PetCentrePixels);
        _fullScreen.Changed += on =>
        {
            _peek.SetFullScreen(on, _clock.Elapsed);
            UpdatePeek();
        };
        // Another window coming forward is when Windows may push the pet below it: put it back at once.
        _fullScreen.ForegroundChanged += _window.KeepOnTop;
        _window.Moved += _fullScreen.Check;   // dragged (or pulled back) onto another monitor
        _peekTimer.Tick += (_, _) => UpdatePeek();
        // Movement reports arrive hundreds of times a second: just note the time, and only wake a hidden pet.
        _input.MouseMoved += () =>
        {
            if (!_peek.IsFullScreen) return;
            _peek.MouseMoved(_clock.Elapsed);
            // Asleep until the trick or the hide; a trick under way stops at once.
            if (!_peekTimer.IsEnabled || _animator.InTrick) UpdatePeek();
        };

#if DIAG_LOG
        StartDiagnostics();
#endif
    }

#if DIAG_LOG
    // Why does the pet window sometimes go blank? A heartbeat every second into the rolling logs\diag.log.
    DispatcherTimer? _diagTimer;
    int _renders;

    void StartDiagnostics()
    {
        _diagTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _diagTimer.Tick += (_, _) =>
        {
            int opaque = _frame is null ? -1 : _frame.Pixels.Count(p => p != 0);
            DiagLog.Write($"heartbeat renders={_renders} opaque={opaque} visible={_window.IsVisible} state={_window.WindowState} " +
                $"opacity={_window.Opacity} rootOpacity={_window.Root.Opacity:0.##} img={_window.PetImage.ActualWidth}x{_window.PetImage.ActualHeight} imgVis={_window.PetImage.IsVisible} " +
                $"pos={_window.Left:0},{_window.Top:0} frameTimer={_frameTimer.IsEnabled} idleTimer={_idleTimer.IsEnabled} " +
                $"tier={RenderCapability.Tier >> 16} bmp={_bitmap.PixelWidth}x{_bitmap.PixelHeight} src={ReferenceEquals(_window.PetImage.Source, _bitmap)}");
            _renders = 0;
            DiagLog.Flush();
        };
        _diagTimer.Start();
        RenderCapability.TierChanged += (_, _) => DiagLog.Write($"render tier changed to {RenderCapability.Tier >> 16}");
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => DiagLog.Write("display settings changed");
        Microsoft.Win32.SystemEvents.PowerModeChanged += (_, e) => DiagLog.Write($"power mode {e.Mode}");
        Microsoft.Win32.SystemEvents.SessionSwitch += (_, e) => DiagLog.Write($"session {e.Reason}");
        _window.IsVisibleChanged += (_, _) => DiagLog.Write($"window visible={_window.IsVisible}");
    }
#endif

    public Sprite IconSprite => Stack(_sprites["body_idle"], _sprites["gills_perky"]);

    /// <summary>Raised after the pet changes, so the tray can show the new one.</summary>
    public event Action? SkinChanged;

    public string Skin
    {
        get => _settings.Skin;
        set
        {
            if (value == _settings.Skin || !SkinLoader.Exists(value)) return;
            _settings = _settings with { Skin = value };
            _settings.Save();
            LoadSkin(value);
            Rebuild();
            SkinChanged?.Invoke();
        }
    }

    // A fresh animator for the new skin's overlay spots; Rebuild gives it the current mood.
    void LoadSkin(string skin)
    {
        (_layout, _sprites) = SkinLoader.Load(skin);
        _animator = new PetAnimator(Random.Shared.NextDouble, _clock.Elapsed,
            _layout.Overlays["sweat"], _layout.Overlays["saiyan"], _layout.Overlays["strawhat"],
            _layout.Overlays["magnifier"], _layout.Overlays["tophat"],
            _layout.Overlays["headband"])
        {
            Hat = _settings.Hat,
            VanishStyle = _settings.Vanish,
            Hood = _sprites.ContainsKey("ninjahood") ? _layout.Body : null,
            Hops = _layout.Hops,
            ReachFrames = _layout.Reach is null ? 0 : Enumerable.Range(1, 9).TakeWhile(n => _sprites.ContainsKey($"reach{n}")).Count(),
        };
        _picker = new HostPicker(_layout.FrameWidth);
        int resolution = FrameComposer.ResolutionOf(_sprites);
        _bitmap = new WriteableBitmap(_layout.FrameWidth * resolution, _layout.CanvasHeight * resolution, 96, 96, PixelFormats.Bgra32, null);
        _window.SetBitmap(_bitmap, resolution);
        var smoke = _sprites["smokebomb1"];   // every smoke frame is this size
        var (smokeX, smokeY) = SmokeLayer.Offset(_layout, smoke, resolution);
        int cell = resolution / smoke.Density;
        _smokeBitmap = new WriteableBitmap(smoke.Width * cell, smoke.Height * cell, 96, 96, PixelFormats.Bgra32, null);
        _window.SetSmokeBitmap(_smokeBitmap, smokeX, smokeY);
        _smokeShown = null;
        _window.ShowSmoke(false);
    }

    // Top drawn over bottom, both anchored top-left; sized to cover both.
    static Sprite Stack(Sprite bottom, Sprite top)
    {
        int w = Math.Max(bottom.Width, top.Width), h = Math.Max(bottom.Height, top.Height);
        var pixels = new uint[w * h];
        foreach (var s in new[] { bottom, top })
            for (int y = 0; y < s.Height; y++)
                for (int x = 0; x < s.Width; x++)
                    if (s.Pixels[y * s.Width + x] is var c and not 0) pixels[y * w + x] = c;
        return new Sprite(bottom.Name, w, h, pixels);
    }

    /// <summary>What the pet wears while every device is nearly full.</summary>
    public FullChargeHat Hat
    {
        get => _settings.Hat;
        set
        {
            _settings = _settings with { Hat = value };
            _settings.Save();
            _animator.Hat = value;
            Render();
        }
    }

    /// <summary>How the pet hides over full-screen content.</summary>
    public VanishStyle Vanish
    {
        get => _settings.Vanish;
        set
        {
            _settings = _settings with { Vanish = value };
            _settings.Save();
            _animator.CancelTrick();
            _animator.VanishStyle = value;
            Render();
        }
    }

    public BatteryStyle BatteryStyle
    {
        get => _settings.BatteryStyle;
        set
        {
            _settings = _settings with { BatteryStyle = value };
            _settings.Save();
            Rebuild();
        }
    }

    public async Task StartAsync()
    {
        PlaceWindow();
        _window.Show();
        _input.Start(_window);
        _hotkeys = new HotkeyRegistrar(_window);
        _hotkeys.Pressed += channel => _ = SwitchByHotkeyAsync(channel);
        _hotkeys.Register(Hotkeys);
        _fullScreen.Start();
        Render();
        await _backend.StartAsync(_cts.Token);
    }

    public async Task RescanAsync()
    {
        if (_rescanning || !_bluetoothOn) return;
        _rescanning = true;
        _animator.BeginSniff(_clock.Elapsed);
        Render();
        try
        {
            await _backend.RefreshAsync(_cts.Token);
        }
        catch (Exception ex) when (!_cts.IsCancellationRequested)
        {
            Log.Write($"rescan failed: {ex.Message}");
        }
        finally
        {
            _rescanning = false;
            _animator.EndSniff(_clock.Elapsed);
            Render();
        }
    }

    void OnDevicesChanged(object? sender, DeviceChange change)
    {
        // The mouse left while its picker was out (not because we switched it): drop the picker.
        if (_picker.DeviceKey is { } pickerKey && _picker.Phase != PickerPhase.Leaving && change.Removed.Any(d => d.Key == pickerKey))
        {
            _picker.Reset();
            _window.SetHandCursor(false);
        }
        var now = _clock.Elapsed;
        foreach (var gone in change.Removed)
        {
            var old = _placements.FirstOrDefault(p => p.Device.Key == gone.Key);
            if (old is null) continue;
            var point = _layout.Places[old.PlaceName].Points[0];
            _animator.AddPloof(point.X, point.Y, now);
        }
        Rebuild();

        foreach (var arrived in change.Added)
        {
            var placement = _placements.FirstOrDefault(p => p.Device.Key == arrived.Key);
            if (placement is null) continue;
            var point = _layout.Places[placement.PlaceName].Points[0];
            _animator.AddWhoosh(point.X, point.Y, now);
        }
        if (change.Added.Count > 0) Render();
    }

    void OnAvailabilityChanged(bool on)
    {
        bool wasOn = _bluetoothOn;
        _bluetoothOn = on;
        Rebuild();
        if (!on)
        {
            _bubbleTimer.Stop();
            _window.ShowBubble(BubbleText.BluetoothOff);
        }
        else if (!wasOn)
        {
            _window.HideBubble();
            _ = RescanAsync();
        }
    }

    void OnPetClicked(int x, int y)
    {
        if (_frame is null) return;
        if (_picker.IsOpen)
        {
            if (_frame.HitTest(x, y, out _, out int channel) == HitTarget.Channel) _ = PickAsync(channel);
            else ClosePicker();
            return;
        }
        if (!_bluetoothOn) return; // keep the "Bluetooth is off" bubble up
        var target = _frame.HitTest(x, y, out var device);
        if (target == HitTarget.None) return;
        if (target != HitTarget.Body) _tripleClick.Reset();
        else if (_tripleClick.Register(_clock.Elapsed))
        {
            _ = ConnectRememberedAsync();
            return;
        }

        _bubbleTimer.Stop();
        _window.HideBubble();
        if (target == HitTarget.Device && device is not null)
        {
            var latest = _backend.LastKnown(device.Key) ?? device;
            var now = DateTimeOffset.Now;
            _window.ShowBubble(BubbleText.For(latest, now, _backend.TimeLeft(device.Key, now)));
            _bubbleTimer.Start();
        }
        else
        {
            _ = RescanAsync();
        }
    }

    async Task OnPetRightClickedAsync(int x, int y)
    {
        if (_frame is null) return;
        var target = _frame.HitTest(x, y, out var device, out _);
        if (target == HitTarget.Channel) return;
        // A mouse nothing reads a battery from (a touchpad, a wired mouse) has no channels to switch: menu as usual.
        if (target != HitTarget.Device || device is not { Kind: DeviceKind.Mouse, NoBattery: false })
        {
            ClosePicker();
            _window.RequestMenu();
            return;
        }
        if (_picker.IsOpen)
        {
            ClosePicker();   // right-clicking the mouse again
            return;
        }
        if (_openingPicker || _picker.IsSwitching || _hotkeySwitching) return;   // still asking the mouse, or still confirming a switch
        _openingPicker = true;
        try { await OpenPickerAsync(device); }
        catch (Exception ex) when (!_cts.IsCancellationRequested) { Log.Write($"channel picker failed: {ex.Message}"); }
        finally { _openingPicker = false; }
    }

    async Task OpenPickerAsync(DeviceReading mouse)
    {
        if (!_backend.CanSwitchHost(mouse))
        {
            Log.Write($"channels: {mouse.Name} ({mouse.Source}) has no source that can switch it");
            Say(SwitchText.CantSwitch);
            return;
        }
        bool verified = _backend.IsVerifiedSwitcher(mouse);
        var hosts = await _backend.GetHostsAsync(mouse, _cts.Token);
        if (hosts is null)
        {
            Say(SwitchText.NoAnswer(verified));
            return;
        }
        if (_placements.FirstOrDefault(p => p.Device.Key == mouse.Key) is not { } placement) return;   // left while we asked
        _bubbleTimer.Stop();
        _window.HideBubble();
        _pickerMouse = mouse;
        _pickerVerified = verified;
        _picker.Open(mouse.Key, _layout.Places[placement.PlaceName].Points[0], hosts, _clock.Elapsed);
        Render();
    }

    async Task PickAsync(int channel)
    {
        if (!_picker.CanPick(channel) || _pickerMouse is not { } mouse) return;
        _picker.Pick(channel, _clock.Elapsed);
        _window.SetHandCursor(false);
        Render();
        try
        {
            var result = await _backend.SwitchHostAsync(mouse, channel, _cts.Token);
            Say(result == SwitchResult.Switched ? SwitchText.Switched(channel) : SwitchText.SwitchFailed(_pickerVerified));
        }
        catch (Exception ex) when (!_cts.IsCancellationRequested) { Log.Write($"channel switch failed: {ex.Message}"); }
        finally { _picker.SwitchFinished(); }
    }

    /// <summary>The channel shortcuts, as saved.</summary>
    public IReadOnlyList<Hotkey> Hotkeys => _settings.Hotkeys ?? Array.Empty<Hotkey>();

    /// <summary>Saves and registers these shortcuts; returns the channels whose keys another app already owns.</summary>
    public IReadOnlyList<int> SetHotkeys(IReadOnlyList<Hotkey> hotkeys)
    {
        _settings = _settings with { Hotkeys = hotkeys };
        _settings.Save();
        return _hotkeys?.Register(hotkeys) ?? Array.Empty<int>();
    }

    /// <summary>While the shortcuts dialog records keys, pressing a saved shortcut records it instead of switching.</summary>
    public void PauseHotkeys() => _hotkeys?.UnregisterAll();

    public void ResumeHotkeys() => _hotkeys?.Register(Hotkeys);

    // Straight to the channel, no picker; but asks first, so an empty slot or the current one isn't sent.
    async Task SwitchByHotkeyAsync(int channel)
    {
        if (_hotkeySwitching || _openingPicker || _picker.IsSwitching) return;
        var mouse = _backend.Connected.FirstOrDefault(d => d is { Kind: DeviceKind.Mouse, NoBattery: false } && _backend.CanSwitchHost(d));
        if (mouse is null)
        {
            Say(SwitchText.NoMouse);
            return;
        }
        _hotkeySwitching = true;
        try
        {
            bool verified = _backend.IsVerifiedSwitcher(mouse);
            var hosts = await _backend.GetHostsAsync(mouse, _cts.Token);
            if (hosts is null) Say(SwitchText.NoAnswer(verified));
            else if (hosts.Current == channel) Say(SwitchText.AlreadyOn(channel));
            else if (hosts.Channels.FirstOrDefault(c => c.Number == channel) is not { Paired: true }) Say(SwitchText.Empty(channel));
            else
            {
                ClosePicker();
                var result = await _backend.SwitchHostAsync(mouse, channel, _cts.Token);
                Say(result == SwitchResult.Switched ? SwitchText.Switched(channel) : SwitchText.SwitchFailed(verified));
            }
        }
        catch (Exception ex) when (!_cts.IsCancellationRequested) { Log.Write($"hotkey switch failed: {ex.Message}"); }
        finally { _hotkeySwitching = false; }
    }

    async Task ConnectRememberedAsync()
    {
        if (_connecting) return;
        _connecting = true;
        try
        {
            foreach (var remembered in Remembered)
            {
                // Always ask, even when it looks connected: the reconnect is how a half-dropped link gets picked back up.
                Say(ConnectText.Calling(remembered.Name));
                var result = await _connector.ConnectAsync(remembered, _cts.Token);
                Say(ConnectText.For(result, remembered.Name));
            }
        }
        catch (Exception ex) when (!_cts.IsCancellationRequested) { Log.Write($"connect failed: {ex.Message}"); }
        finally { _connecting = false; }
    }

    void OnPetHovered(int x, int y)
    {
        if (!_picker.IsOpen || _frame is null) return;
        int? channel = _frame.HitTest(x, y, out _, out int c) == HitTarget.Channel ? c : null;
        if (channel == _picker.Hovered) return;
        _picker.Hover(channel, _clock.Elapsed);
        _window.SetHandCursor(channel is int n && _picker.CanPick(n));
        if (channel is int hovered && _picker.Look(hovered) == BubbleLook.Empty) Say(SwitchText.Empty(hovered));
        Render();
    }

    void ClosePicker()
    {
        if (!_picker.IsOpen) return;
        _picker.Close(_clock.Elapsed);
        _window.SetHandCursor(false);
        Render();
    }

    void Say(string text)
    {
        _bubbleTimer.Stop();
        _window.ShowBubble(text);
        _bubbleTimer.Start();
    }

    void Rebuild()
    {
        // With Bluetooth off only devices that don't need it stay: a wired or receiver keyboard or mouse.
        IReadOnlyList<DeviceReading> connected = _bluetoothOn ? _backend.Connected : _backend.Connected.Where(d => d.NoBattery).ToList();
        _placements = SlotAssigner.Assign(connected, _layout.FloatPlaces);
        _animator.Mood = MoodCalculator.From(connected);
        _animator.HasCritical = MoodCalculator.HasCritical(connected);
        _animator.LowestBattery = MoodCalculator.Lowest(connected);
        _animator.SuperSaiyan = MoodCalculator.SuperSaiyan(connected);
        Render();
    }

    void Render()
    {
        var now = _clock.Elapsed;
        if (_picker.Tick(now) && !_picker.IsOpen) _window.SetHandCursor(false);
        var spec = _animator.FrameAt(now) with { Picker = _picker.DrawingAt(now) };
        _frame = FrameComposer.Compose(_layout, _sprites, _placements, spec, _settings.BatteryStyle);
        _bitmap.WritePixels(new Int32Rect(0, 0, _frame.Width, _frame.Height), _frame.Pixels, _frame.Width * 4, 0);
        (string, string?)? smokeNow = spec.Smoke is { } smoke ? (smoke, spec.Leaves) : null;
        if (smokeNow != _smokeShown)
        {
            _smokeShown = smokeNow;
            if (spec.Smoke is { } cloud)
            {
                int w = _smokeBitmap.PixelWidth;
                var pixels = SmokeLayer.Pixels(_sprites[cloud], _frame.Resolution);
                if (spec.Leaves is { } leaves) SmokeLayer.Over(pixels, SmokeLayer.Pixels(_sprites[leaves], _frame.Resolution));
                _smokeBitmap.WritePixels(new Int32Rect(0, 0, w, _smokeBitmap.PixelHeight), pixels, w * 4, 0);
            }
            _window.ShowSmoke(spec.Smoke is not null);
        }
#if DIAG_LOG
        _renders++;
#endif

        // Moving bubbles get a faster redraw than the pet's own frame rate, so they glide rather than jump.
        var interval = _picker.NeedsTicks ? HostPicker.FrameInterval : PetAnimator.FrameInterval;
        if (_frameTimer.Interval != interval) _frameTimer.Interval = interval;
        if (_animator.NeedsTicks(now) || _picker.NeedsTicks) { if (!_frameTimer.IsEnabled) _frameTimer.Start(); }
        else _frameTimer.Stop();

        _idleTimer.Stop();
        var wake = _picker.ClosesAt is TimeSpan closes && closes < _animator.NextIdleAt ? closes : _animator.NextIdleAt;
        var untilIdle = wake - now;
        _idleTimer.Interval = untilIdle > TimeSpan.FromMilliseconds(50) ? untilIdle : TimeSpan.FromMilliseconds(50);
        _idleTimer.Start();
    }

    // Shows or hides the pet for the full-screen peek: the vanishing trick starts TrickLead before the hide, and
    // the smoke bomb goes off with the fade-out. Wakes up again for the trick, then for the hide.
    void UpdatePeek()
    {
        var now = _clock.Elapsed;
        bool shown = _peek.IsShown(now);
        _peekTimer.Stop();
        if (shown)
        {
            _window.KeepOnTop();
            if (_peek.TrickAt is TimeSpan trick && _peek.HidesAt is TimeSpan hides)
            {
                if (now >= trick) _animator.BeginTrick(trick);   // as scheduled, so the covering smoke lands on the hide
                else _animator.CancelTrick();
                var wait = (now >= trick ? hides : trick) - now;
                _peekTimer.Interval = wait > TimeSpan.FromMilliseconds(50) ? wait : TimeSpan.FromMilliseconds(50);
                _peekTimer.Start();
            }
            else _animator.CancelTrick();
        }
        else
        {
            ClosePicker();
            _animator.Vanish(now);
        }
        _window.SetShown(shown);
        Render();   // the first smoke frame in the same tick as the fade-out
    }

    void PlaceWindow()
    {
        new WindowInteropHelper(_window).EnsureHandle();
        (double, double)? saved = _settings is { Left: double left, Top: double top } ? (left, top) : null;
        var (x, y) = WindowPlacement.Resolve(saved, _window.PetInWindow, _window.WorkAreas(), _window.PrimaryWorkArea());
        _window.Left = x;
        _window.Top = y;
    }

    void SavePosition()
    {
        _settings = _settings with { Left = _window.Left, Top = _window.Top };
        _settings.Save();
    }

    public void Dispose()
    {
        _cts.Cancel();
        _input.Dispose();
        _hotkeys?.Dispose();
        _fullScreen.Dispose();
        _peekTimer.Stop();
        _frameTimer.Stop();
        _idleTimer.Stop();
        _bubbleTimer.Stop();
#if DIAG_LOG
        _diagTimer?.Stop();
        DiagLog.Write("shutting down");
        DiagLog.Flush();
#endif
        _backend.Dispose();
    }
}
