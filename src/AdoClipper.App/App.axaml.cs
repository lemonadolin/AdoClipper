using AdoClipper.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace AdoClipper.App;

public partial class App : Application
{
    private static SingleInstance? _instance;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            base.OnFrameworkInitializationCompleted();
            return;
        }

        var paths = new AppPaths();
        Log.Init(paths.LogsDir);
        Log.Info("AdoClipper starting. FakeCapture=" + (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("ADOCLIPPER_FAKE") == "1"));

        _instance = SingleInstance.TryAcquire("AdoClipper_Buffer_Lock");
        if (!_instance.IsOwner)
        {
            var dlg = new Window
            {
                Title = "AdoClipper", Width = 460, Height = 220, WindowStartupLocation = WindowStartupLocation.CenterScreen,
            };
            dlg.Content = Ui.Card(Ui.Col(12,
                Ui.Txt("AdoClipper is already running", "h2"),
                Ui.Txt("Two copies would fight over the same clip buffer. Please use the window that is already open.", "muted"),
                Ui.Btn("OK", "primary", () => dlg.Close())), "card", new Thickness(20));
            desktop.MainWindow = dlg;
            dlg.Show();
            base.OnFrameworkInitializationCompleted();
            return;
        }

        Services.Paths = paths;
        var store = new SettingsStore(paths.SettingsFile);
        var settings = store.Load();
        Services.Store = store;
        Pal.Apply(this, settings.Appearance.Theme);

        var controller = new SessionController(paths, store, settings);
        Services.Controller = controller;

        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            Log.Error("UI error", e.Exception);
            Services.Report("Something went wrong, but AdoClipper is still running: " + e.Exception.Message, true);
            e.Handled = true;
        };

        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

        // Encoder check first, then show the window.
        var splash = new SplashWindow();
        desktop.MainWindow = splash;
        splash.Show();

        _ = Task.Run(async () =>
        {
            try { await controller.InitializeAsync(); }
            catch (Exception ex) { Log.Error("Init failed", ex); }
            await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                if (store.LastLoadWasRecovered)
                    Services.Report("Your settings file was unreadable, so AdoClipper started with safe defaults. The old file was kept as settings.json.broken.", true);

                if (!settings.WizardDone)
                {
                    var wiz = new WizardWindow();
                    wiz.Closed += async (_, _) =>
                    {
                        settings.WizardDone = true;
                        store.Save(settings);
                        await LaunchMainAsync(desktop);
                    };
                    wiz.Show();
                    splash.Close();
                }
                else
                {
                    await LaunchMainAsync(desktop);
                    splash.Close();
                }
            });
        });

        base.OnFrameworkInitializationCompleted();
    }

    private static async Task LaunchMainAsync(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var main = new MainWindow();
        desktop.MainWindow = main;
        Services.Main = main;
        main.Show();
        var c = Services.Controller;
        if (c.Mode == AppMode.Clip && c.Settings.ModeEnum == AppMode.Clip)
        {
            _ = c.StartClipBufferAsync();
        }
        // Offer recovery of recordings that were open when the app last closed or crashed.
        var recoverable = c.FindRecoverable();
        if (recoverable.Count > 0) main.ShowRecovery(recoverable);
        await Task.CompletedTask;
    }
}

/// <summary>Small window shown while the encoder check runs at startup.</summary>
public sealed class SplashWindow : Window
{
    public SplashWindow()
    {
        Title = "AdoClipper";
        Width = 420; Height = 260; CanResize = false; SystemDecorations = SystemDecorations.None;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Pal.Brush(Pal.Current.Bg);
        Content = new Border
        {
            Child = Ui.Col(10,
                new AdoMascot { State = AdoState.Ready, Width = 120, Height = 120, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center },
                Ui.Txt("AdoClipper", "h1 center"),
                Ui.Txt("Waking up Ado… checking your encoder.", "muted center")),
            Padding = new Thickness(24),
        };
    }
}
