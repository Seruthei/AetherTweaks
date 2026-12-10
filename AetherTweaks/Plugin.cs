using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using AetherTweaks.Tweaks;
using AetherTweaks.Windows;

namespace AetherTweaks;

public sealed class Plugin : IDalamudPlugin
{
    private static readonly string[] Commands = { "/aethertweaks", "/atweaks" };

    private readonly Configuration config;
    private readonly TweakManager tweakManager;
    private readonly WindowSystem windowSystem = new("AetherTweaks");
    private readonly MainWindow mainWindow;

    public Plugin(IDalamudPluginInterface pluginInterface)
    {
        pluginInterface.Create<Services>();
        Fonts.Init(pluginInterface);

        config = pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();

        tweakManager = new TweakManager(config);
        tweakManager.LoadAll();

        mainWindow = new MainWindow(tweakManager);
        windowSystem.AddWindow(mainWindow);

        pluginInterface.UiBuilder.Draw += windowSystem.Draw;
        pluginInterface.UiBuilder.OpenConfigUi += mainWindow.Toggle;
        pluginInterface.UiBuilder.OpenMainUi += mainWindow.Toggle;

        foreach (var command in Commands)
        {
            Services.CommandManager.AddHandler(command, new CommandInfo((_, _) => mainWindow.Toggle())
            {
                HelpMessage = "Open AetherTweaks.",
            });
        }

        Updates.Start(pluginInterface, "https://raw.githubusercontent.com/Seruthei/AetherTweaks/main/repo.json", Services.Chat,
                      Services.Notifications, Services.Framework, Services.Log);
    }

    public void Dispose()
    {
        Updates.Stop();
        foreach (var command in Commands)
            Services.CommandManager.RemoveHandler(command);

        Services.PluginInterface.UiBuilder.Draw -= windowSystem.Draw;
        Services.PluginInterface.UiBuilder.OpenConfigUi -= mainWindow.Toggle;
        Services.PluginInterface.UiBuilder.OpenMainUi -= mainWindow.Toggle;
        windowSystem.RemoveAllWindows();
        Fonts.Dispose();

        // Disables every tweak so the game is put back the way we found it.
        tweakManager.Dispose();
    }
}
