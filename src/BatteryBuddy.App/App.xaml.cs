using System.Windows;

namespace BatteryBuddy.App;

public partial class App : Application
{
    Mutex? _singleInstance;
    PetController? _controller;
    TrayIcon? _tray;
    HotkeysWindow? _shortcuts;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Two instances would fight over the Buds RFCOMM link.
        _singleInstance = new Mutex(true, @"Local\BatteryBuddy", out bool isFirst);
        if (!isFirst)
        {
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            Log.Write($"unhandled: {args.Exception}");
            args.Handled = true;
        };
        Log.Prune();

        var window = new PetWindow();
        _controller = new PetController(window, Backends.Create(), Backends.CreateConnector());
        var controller = _controller;
        _tray = new TrayIcon(controller.IconSprite, controller.RescanAsync, window.BeginCarry,
            () => controller.BatteryStyle, style => controller.BatteryStyle = style,
            SkinLoader.Pets, () => controller.Skin, skin => controller.Skin = skin,
            () => controller.Hat, hat => controller.Hat = hat,
            () => controller.Vanish, style => controller.Vanish = style, OpenShortcuts, Shutdown);
        var tray = _tray;
        controller.SkinChanged += () => tray.SetIcon(controller.IconSprite);
        window.MenuRequested += _tray.ShowMenu;
        await _controller.StartAsync();
    }

    // One dialog at a time: picking the item again brings it forward.
    void OpenShortcuts()
    {
        if (_controller is null) return;
        if (_shortcuts is null)
        {
            _shortcuts = new HotkeysWindow(_controller);
            _shortcuts.Closed += (_, _) => _shortcuts = null;
            _shortcuts.Show();
        }
        _shortcuts.Activate();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        _controller?.Dispose();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
