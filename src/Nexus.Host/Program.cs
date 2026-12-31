using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Nexus.Host.Desktop;
using Nexus.Host.Game;
using Nexus.Host.Monitor;
using Nexus.Host.Web;

namespace Nexus.Host;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var paths = new AppPaths();
        Log.Open(paths);
        // One copy per data folder, so a test copy can run next to the real one.
        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(paths.Data.ToLowerInvariant())))[..16];
        using var quit = new EventWaitHandle(false, EventResetMode.AutoReset, $"Local\\NexusQuit-{key}");
        if (args.Contains("--quit")) { quit.Set(); return 0; }
        using var open = new EventWaitHandle(false, EventResetMode.AutoReset, $"Local\\NexusOpen-{key}");
        using var single = new Mutex(true, $"Local\\Nexus-{key}", out var first);
        if (!first) { if (!args.Contains("--startup")) open.Set(); return 2; } // already running: show its settings instead
        quit.Reset();

        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("Unexpected failure", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Error("Background failure", e.Exception.InnerException); e.SetObserved(); };

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        // Keep errors out of message boxes: a dialog could pull focus from the game.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Error("Tray failure", e.Exception);

        using var core = new Core(paths);
        core.Start().GetAwaiter().GetResult();
        if (args.Contains("--print-admin-url")) File.WriteAllText(Path.Combine(paths.Data, "admin-url.txt"), core.Admin.TicketUrl());

        if (args.Contains("--no-tray")) { quit.WaitOne(); return 0; }
        using var tray = new Tray(core);
        var waiter = ThreadPool.RegisterWaitForSingleObject(quit, (_, _) => tray.Exit(), null, -1, true);
        var opener = ThreadPool.RegisterWaitForSingleObject(open, (_, _) => tray.OpenSettings(), null, -1, false);
        if (args.Contains("--open")) open.Set();
        Application.Run(tray);
        waiter.Unregister(null); opener.Unregister(null);
        return 0;
    }
}

public sealed class Core : IDisposable
{
    public Companion Tabs { get; }
    public AdminServer Admin { get; }
    public UpdateCheck Updates { get; }
    private readonly GamePipe _pipe; private readonly AudioService _audio; private readonly HardwareMonitor _hw;

    public Core(AppPaths paths)
    {
        var icons = new IconStore(); var windows = new WindowList(icons);
        _audio = new AudioService(windows, icons);
        Deck deck = null!; HardwareMonitor hw = null!;
        Tabs = new Companion(paths, Path.Combine(AppContext.BaseDirectory, "wwwroot"),
            "Waiting for the firewall step. Run \"Allow tablet through firewall\" from the Nexus folder in the Start menu.",
            () => new KestrelListener(), (config, game) => new InstalledGame(config, game),
            config => new PcControls(deck = new Deck(config, windows, _audio, icons), windows, _audio, hw = new HardwareMonitor(config), icons), FirstDeck);
        _hw = hw;
        _pipe = new GamePipe(Tabs.Game, Tabs.Config);
        Admin = new AdminServer(Tabs, Updates = new UpdateCheck(Tabs.Config), _pipe, deck, windows, _audio, icons);
    }

    private static void FirstDeck(ConfigStore config)
    {
        if (config.Read(c => c.DeckReady)) return;
        config.Update(c => { if (c.Pages.Count == 0) c.Pages = Deck.Defaults(); c.DeckReady = true; });
    }

    public async Task Start()
    {
        Log.Info($"Nexus {NexusInfo.Version} starting.");
        _pipe.Start(); // also tells the game plugin to hand over the tablet
        await Tabs.Tablet.Start();
        try { await Admin.Start(); }
        catch (IOException e) { Log.Error("The settings page couldn't start because its port is in use", e); }
    }

    public void Dispose() => Task.Run(async () =>
    {
        // The pipe goes last: once it is gone, the game plugin takes the tablet over again.
        await Admin.DisposeAsync(); await Tabs.DisposeAsync(); await _pipe.DisposeAsync();
        Updates.Dispose(); _audio.Dispose(); _hw.Dispose();
        Log.Info("Nexus stopped.");
    }).Wait(8000);
}

/// <summary>Tray icon only. No windows, no balloons, no sounds.</summary>
public sealed partial class Tray : ApplicationContext
{
    private readonly NotifyIcon _icon;
    private readonly SynchronizationContext _ui;
    private readonly Core _core;

    public Tray(Core core)
    {
        _core = core;
        var menu = new ContextMenuStrip();
        var status = new ToolStripMenuItem("Starting…") { Enabled = false };
        menu.Items.Add(status);
        menu.Items.Add(new ToolStripSeparator());
        var update = new ToolStripMenuItem("", null, (_, _) => { using var _ = Process.Start(new ProcessStartInfo(UpdateCheck.Page) { UseShellExecute = true }); });
        menu.Items.Add(update);
        menu.Items.Add("Open settings", null, (_, _) => Open());
        menu.Items.Add("Quit Nexus", null, (_, _) => Exit());
        menu.Opening += (_, _) =>
        {
            status.Text = core.Tabs.Tablet.Problem ?? (core.Tabs.Hub.Count > 0 ? "Tablet connected" : "Waiting for the tablet");
            update.Visible = core.Updates.Newer is not null; update.Text = $"Get Nexus {core.Updates.Newer}…";
        };
        _icon = new NotifyIcon { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!)!, Text = "Nexus", ContextMenuStrip = menu, Visible = true };
        _icon.MouseDoubleClick += (_, e) => { if (e.Button == MouseButtons.Left) Open(); };
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
    }

    private void Open()
    {
        if (!_core.Admin.Running) { Log.Warn("Settings can't open because their port is in use."); return; }
        using var _ = Process.Start(new ProcessStartInfo(_core.Admin.TicketUrl()) { UseShellExecute = true });
    }

    public void OpenSettings() => _ui.Post(_ => Open(), null);
    public void Exit() => _ui.Post(_ => { _icon.Visible = false; ExitThread(); }, null);

    protected override void Dispose(bool disposing) { if (disposing) _icon.Dispose(); base.Dispose(disposing); }
}
