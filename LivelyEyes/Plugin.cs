using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using LivelyEyes.Windows;

namespace LivelyEyes;

public sealed class Plugin : IDalamudPlugin
{
    private const string CommandName = "/livelyeyes";

    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IObjectTable Objects { get; private set; } = null!;
    [PluginService] internal static ICondition Condition { get; private set; } = null!;
    [PluginService] internal static ISigScanner SigScanner { get; private set; } = null!;
    [PluginService] internal static IGameInteropProvider Interop { get; private set; } = null!;
    [PluginService] internal static IChatGui Chat { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    private readonly WindowSystem windowSystem = new("LivelyEyes");

    public Plugin()
    {
        this.Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        this.Configuration.Clamp();
        FaceTable.LoadInBackground();

        this.Driver = new EyeDriver(this);
        this.CameraLook = new CameraLook(this);
        this.ConfigWindow = new ConfigWindow(this);
        this.windowSystem.AddWindow(this.ConfigWindow);

        CommandManager.AddHandler(CommandName, new CommandInfo(this.OnCommand)
        {
            HelpMessage = "Open LivelyEyes settings. \"/livelyeyes on\", \"/livelyeyes off\" or \"/livelyeyes toggle\" switches it.",
        });

        PluginInterface.UiBuilder.Draw += this.windowSystem.Draw;
        PluginInterface.UiBuilder.OpenConfigUi += this.ToggleConfigUi;
        PluginInterface.UiBuilder.OpenMainUi += this.ToggleConfigUi;

        this.slappyGaze = PluginInterface.GetIpcSubscriber<uint, float, float, object>("GrabbySlappy.Gaze.Set");
        Framework.Update += this.OnFrameworkUpdate;
    }

    /// <summary>Slappy &amp; Grabby (the fork's testing build) takes your gaze to your pairs.</summary>
    private readonly Dalamud.Plugin.Ipc.ICallGateSubscriber<uint, float, float, object> slappyGaze;
    private System.DateTime nextSlappySend;

    /// <summary>Whether the last send to Slappy &amp; Grabby got through (null: nothing sent yet).</summary>
    public bool? SlappyLinked { get; private set; }

    private void OnFrameworkUpdate(IFramework framework)
    {
        this.Configuration.SaveIfDue();
        this.CameraLook.Update(1f / 60f);
        if (this.Configuration.Enabled && this.Configuration.RespectCustomizePlus)
            this.CustomizePlus.Update();
        if (!this.Configuration.Enabled || !this.Configuration.SendToSlappy)
            return;
        var now = System.DateTime.UtcNow;
        if (now < this.nextSlappySend)
            return;
        this.nextSlappySend = now.AddSeconds(0.2);
        if (this.Driver.MyGaze is not { } gaze || (now - gaze.At).TotalSeconds > 0.5)
            return; // not moved lately: say nothing, Slappy stops sending it by itself
        try
        {
            this.slappyGaze.InvokeAction(gaze.Target, gaze.Head.X, gaze.Head.Y);
            if (this.SlappyLinked != true)
                FileLog.Write("Slappy & Grabby: connected");
            this.SlappyLinked = true;
        }
        catch (System.Exception)
        {
            // Slappy not loaded, or a version without this (not the fork's testing build)
            if (this.SlappyLinked != false)
                FileLog.Write("Slappy & Grabby: not reachable (not loaded, or not the testing build)");
            this.SlappyLinked = false;
            this.nextSlappySend = now.AddSeconds(5);
        }
    }

    public Configuration Configuration { get; }

    public EyeDriver Driver { get; }
    public CameraLook CameraLook { get; }

    /// <summary>What Customize+ edits on each face (its areas left to it).</summary>
    public CustomizePlusBridge CustomizePlus { get; } = new();

    public ConfigWindow ConfigWindow { get; }

    public void Dispose()
    {
        Framework.Update -= this.OnFrameworkUpdate;
        PluginInterface.UiBuilder.Draw -= this.windowSystem.Draw;
        PluginInterface.UiBuilder.OpenConfigUi -= this.ToggleConfigUi;
        PluginInterface.UiBuilder.OpenMainUi -= this.ToggleConfigUi;
        CommandManager.RemoveHandler(CommandName);
        this.windowSystem.RemoveAllWindows();
        this.Driver.Dispose();
        this.Configuration.SaveIfDue(now: true);
    }

    public void SetEnabled(bool on)
    {
        this.Configuration.Enabled = on;
        this.Configuration.Save();
        if (on)
            this.Driver.Reset();
    }

    private void OnCommand(string command, string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "on":
                this.SetEnabled(true);
                Chat.Print("LivelyEyes on.", "LivelyEyes");
                break;
            case "off":
                this.SetEnabled(false);
                Chat.Print("LivelyEyes off.", "LivelyEyes");
                break;
            case "toggle":
                this.SetEnabled(!this.Configuration.Enabled);
                Chat.Print(this.Configuration.Enabled ? "LivelyEyes on." : "LivelyEyes off.", "LivelyEyes");
                break;
            default:
                this.ToggleConfigUi();
                break;
        }
    }

    private void ToggleConfigUi() => this.ConfigWindow.Toggle();
}
