using System;
using System.Linq;
using System.Net.Http;
using System.Numerics;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace AetherUI;

/// <summary>
/// Tells the player when a newer version is on GitHub: a banner at the top of the plugin's window, a popup in the
/// corner and a line in chat, each of which opens Dalamud's updater at this plugin. Only the version file is
/// fetched; nothing about the player is sent. Dev builds are never checked.
/// </summary>
public static class Updates
{
    private const uint LinkId = 7701;
    private static readonly TimeSpan FirstCheck = TimeSpan.FromSeconds(20), Every = TimeSpan.FromHours(6);

    private static IDalamudPluginInterface? pi;
    private static IChatGui? chat;
    private static CancellationTokenSource? cts;
    private static DalamudLinkPayload? link;
    private static string? announced, dismissed;

    /// <summary>The plugin's name, as it's listed in Dalamud.</summary>
    public static string Name { get; private set; } = "";

    /// <summary>The newer version waiting on GitHub, or null when this one is the newest.</summary>
    public static string? Latest { get; private set; }

    /// <summary>Extra advice for the banner, e.g. to finish what's running first.</summary>
    public static string? Note { get; set; }

    /// <summary>Starts checking. repoJson is the link people add to Dalamud.</summary>
    public static void Start(IDalamudPluginInterface plugin, string repoJson, IChatGui chatGui, INotificationManager notes,
                             IFramework framework, IPluginLog log, string? note = null)
    {
        pi = plugin;
        chat = chatGui;
        Name = plugin.Manifest.Name;
        Note = note;
        if (plugin.IsDev) return;
        link = chatGui.AddChatLinkHandler(LinkId, (_, _) => Open());
        cts = new CancellationTokenSource();
        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("AetherPlugins-UpdateCheck");
            await Task.Delay(FirstCheck, token);
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var newer = await Check(http, repoJson, plugin, token);
                    if (newer != null && newer != announced)
                    {
                        announced = newer;
                        Latest = newer;
                        await framework.RunOnFrameworkThread(() => Announce(newer, notes));
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                catch (Exception e) { log.Debug($"Update check skipped: {e.Message}"); }
                await Task.Delay(Every, token);
            }
        }, token);
    }

    public static void Stop()
    {
        cts?.Cancel();
        cts = null;
        if (link != null) chat?.RemoveChatLinkHandler(LinkId);
        link = null;
    }

    /// <summary>Opens Dalamud's installer on its "Can be updated" page, searched to this plugin.</summary>
    public static void Open() => pi?.OpenPluginInstallerTo(PluginInstallerOpenKind.UpdateablePlugins, Name);

    private static async Task<string?> Check(HttpClient http, string url, IDalamudPluginInterface plugin, CancellationToken token)
    {
        var text = await http.GetStringAsync($"{url}?t={DateTime.UtcNow.Ticks / TimeSpan.TicksPerMinute}", token);
        using var doc = JsonDocument.Parse(text);
        var entries = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToList() : new() { doc.RootElement };
        var mine = entries.FirstOrDefault(e => e.TryGetProperty("InternalName", out var n) && n.GetString() == plugin.InternalName);
        if (mine.ValueKind != JsonValueKind.Object) mine = entries.FirstOrDefault();
        if (mine.ValueKind != JsonValueKind.Object || !mine.TryGetProperty("AssemblyVersion", out var v)) return null;
        return Version.TryParse(v.GetString(), out var there) && there > plugin.Manifest.AssemblyVersion ? Short(there) : null;
    }

    private static string Short(Version v) => v.Revision > 0 ? v.ToString() : v.ToString(3);

    private static void Announce(string version, INotificationManager notes)
    {
        var shown = notes.AddNotification(new Notification
        {
            Title = $"{Name} update ready",
            Content = $"Version {version} is out. Click here to update.",
            Type = NotificationType.Info,
            InitialDuration = TimeSpan.FromSeconds(30),
        });
        shown.Click += _ => { Open(); shown.DismissNow(); };

        if (chat == null || link == null) return;
        var line = new SeStringBuilder()
            .AddText($"Version {version} is ready. ")
            .Add(link)
            .AddUiForeground(45)
            .AddText("Update now")
            .AddUiForegroundOff()
            .Add(RawPayload.LinkTerminator)
            .Build();
        chat.Print(line, Name);
    }

    /// <summary>The banner at the top of the window, drawn by AppWindow while an update is waiting.</summary>
    internal static void DrawBanner(float width)
    {
        if (Latest == null || dismissed == Latest) return;
        Widgets.BeginCard(width, Theme.Accent);
        var dl = ImGui.GetWindowDrawList();
        float tile = Theme.Px(34);
        var at = ImGui.GetCursorScreenPos();
        dl.AddRectFilled(at, at + new Vector2(tile), Theme.U32(Theme.Alpha(Theme.Accent, 0.18f)), Theme.Px(8));
        Fonts.Icon(dl, FontAwesomeIcon.Download, at + new Vector2(tile / 2), Theme.Accent, 1.05f);
        ImGui.Dummy(new Vector2(tile));
        ImGui.SameLine(0, Theme.Px(12));
        ImGui.BeginGroup();
        ImGui.TextUnformatted($"{Name} {Latest} is ready");
        Widgets.Muted($"You have {Short(pi!.Manifest.AssemblyVersion)}." + (Note != null ? " " + Note : ""));
        Widgets.Space(4);
        if (Widgets.Button("Update now##aetherupdate", ButtonKind.Primary, small: true, icon: FontAwesomeIcon.Download)) Open();
        ImGui.SameLine();
        if (Widgets.Button("Not now##aetherupdate", ButtonKind.Ghost, small: true)) dismissed = Latest;
        ImGui.EndGroup();
        Widgets.EndCard();
        Widgets.Space(10);
    }
}
