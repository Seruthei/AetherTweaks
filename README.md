# AetherTweaks: quality-of-life tweaks for FFXIV

A Dalamud plugin for Final Fantasy XIV (FFXIV) with small inventory, market board, gear and materia tweaks, each with its
own switch. It also has retainer and submersible timers for all your characters, daily and weekly checklists, and a duty and
quest completion tracker.

**[Install it](#install)** with one link, or **[join the Discord](https://discord.gg/UsTnrZvrsK)** for help, update news, bug
reports and ideas for new tweaks.

![AetherTweaks: every tweak with its own switch, sorted into categories](images/tweaks.png)

## Install

1. In game, type `/xlsettings` and open the **Experimental** tab.
2. Under **Custom Plugin Repositories**, paste this link into the empty box:
   ```
   https://raw.githubusercontent.com/Seruthei/AetherPlugins/main/repo.json
   ```
3. Click **+**, then **Save and Close**.
4. Type `/xlplugins`, search for **AetherTweaks** and click **Install**.

Updates then show up in `/xlplugins` like any other plugin's. That one link also lists
[AetherDuty](https://github.com/Seruthei/AetherDuty) (runs duties on a loop) and
[AetherMarket](https://github.com/Seruthei/AetherMarket) (sells through your retainers), so you only need it once. If you added AetherTweaks' own link before, you can remove it so nothing shows up twice.

Open it in game with `/aethertweaks` or `/atweaks` (or the cog next to it in `/xlplugins`). Every tweak starts
switched off; turn on the ones you want.

> **Heads up:** this is a hobby project, not an official Dalamud repository plugin. Some tweaks automate
> small game actions (retrying Compare Prices, splitting, combining and moving stacks, extracting and melding materia,
> equipping gear on jobs and retainers, market window command buttons). Dalamud's official repository wouldn't accept those, and like any
> third-party tool they're used at your own risk.

## Tweaks

| Tweak | Category | What it does |
|---|---|---|
| Limit Party Status Icons | Party List | Shows only the first few buff/debuff icons per party member (the game won't go below 5), optionally to the left of the job icon. |
| Hide My Retainers' Listings | Market Board | Removes your own retainers from market board results and Compare Prices, so you never undercut yourself. |
| Auto-Retry Compare Prices | Market Board | When Compare Prices is throttled or stuck on "Please wait...", backs out and compares again. |
| Market Window Buttons | Market Board | Adds buttons to your retainer's Markets window that run any chat command (e.g. Auto-Marketbuddy's preview). |
| BiS Checker | Items | Gear tooltips say whether an item is an upgrade for your gearsets or your retainers, and marks gear in your bags with a tick (not an upgrade) or X (upgrade). Right-click gear to equip it on a job or retainer (getting to a summoning bell uses vnavmesh, and Lifestream if it has to teleport). A retainer's finished venture is collected first, since it blocks gear changes. A panel beside the inventory equips every upgrade in your bags and armoury chest in one go, on every job it's an upgrade for; click one item to equip just that, or Shift-click for everything that job or retainer gets. On its My BiS page in the sidebar, laid out like the character window, you can choose the piece you want in each slot for each job: once it's worn, nothing else counts as an upgrade there, and until then it's framed in gold in your bags. Gearsets and retainers you want left alone can be unticked in the settings. Healers can set how much Piety they want, and any more counts as wasted. Retainers are kept per character. A padlock beside the X means nobody is high enough level for the item yet. Materia is checked too: it's marked if it belongs in an open slot of one of your jobs' gear without going over the stat cap, the tooltip says which piece on the job you're playing, and the right-click menu switches to a job and melds it. Combat jobs follow The Balance's stat priorities; crafters and gatherers follow [Teamcraft's melding guides](https://guides.ffxivteamcraft.com/guide/crafting-melding-guide). Overmelding is optional and off by default. |
| Desynthesis XP Highlight | Items | Colours the Desynthesizable number red in tooltips when desynthesizing would give you experience. Works on its own; with Simple Tweaks' desynthesis tooltip it colours your skill number too. |
| Auto Materia Extraction | Items | Extracts materia from 100%-spiritbond equipped gear once you're out of combat and duties. |
| Registered Item Marks | Inventory | Green tick / red X on cards, minions, mounts, framer's kits and other registerables in your bags, and green/red names in shop lists. |
| Materia Strength | Inventory | Shows what each materia gives (like +54) on its icon. The strongest for that stat stands out with a gold border (or pick another look), amber is the strongest for the last overmeld slots, red the rest. Filters flag the kinds and levels you're looking for with a green tick or red X. |
| Split Stack Into Singles | Inventory | Adds a button to "Remove how many from stack?" that splits the whole stack into stacks of 1. |
| Lock Items in Place | Inventory | Right-click an item in your bags and lock it: sorting leaves it in its square, while everything else sorts around it. You can still move it yourself, and it stays locked there. A small padlock marks locked items. Kept per character. |
| Quick Sell | Inventory | Hold Shift (or the keys you choose) and right-click an item in your bags to sell it: to a shop, through your retainer, or onto the market when a retainer's sell list is open (the price window opens). On the sell list, it takes a listing down, back to your retainer's bags or yours (your choice). Locked items are never sold this way. |
| Saddlebag Shortcuts | Inventory | Right-click gear you're wearing, gear in your armoury chest or an item in your bags and choose "Send to Saddlebag", or Alt + right-click it (keys can be changed). Worn gear is taken off first. On an item in the saddlebag, "Take from Saddlebag" (or the same shortcut) brings it back to your inventory, your armoury chest or straight onto your current job (your choice). Handy for unique items before Eureka: one in the saddlebag doesn't stop another dropping. |
| Combine Stacks | Inventory | Right-click menu entry that merges all partial stacks of an item in that inventory. |
| Move to Bag Hotkeys | Inventory | Hover an item and press Ctrl+1 to Ctrl+4 (adjustable) to move it to that bag. |
| Character Window: Open on Classes/Jobs | General | The Character window opens on Classes/Jobs the first time after login. |
| Free Company Buff Timer | General | Shows the time left on FC action buffs (e.g. Jackpot) on hover. Kept per character. |
| Wondrous Tails Shuffle Advisor | Weekly | A note on the journal with exact Keep vs Shuffle odds and a verdict. |

## My BiS

Choose the gear you're after for each job, and the BiS Checker works around it. It's in the sidebar under
**Gear → My BiS** once BiS Checker is switched on.

![The My BiS page: every slot laid out like the character window, with what you're wearing, what you own and what you still need](images/my-bis.png)

- **Laid out like the character window**: pick a job, then click a slot. Right and left ring are separate.
- **A whole set or just a piece or two**: choose everything in a gearset at once, or only the two rings you're
  hunting for. Slots you leave empty are checked as usual.
- **Once it's worn, that slot is done**: nothing else counts as an upgrade there. If you own the piece but aren't
  wearing it, it always shows as the upgrade, even at a lower item level.
- **Gear you don't own yet too**: the list has everything the job can wear, with its stats, best first.

![Choosing a ring: a searchable list of everything the job can wear, with item levels and stats](images/my-bis-pick.png)

Your chosen pieces get a gold frame with a star in your bags and retainer bags, next to the usual marks: a red X for an
upgrade, a green tick for not an upgrade.

![Example bag: three chosen pieces framed in gold among gear marked with ticks and X's](images/my-bis-bag.png)

## Timers

Timers for every character you play, with their own section in the sidebar. Switched off to begin with: turn
it on under **Timers → Timer settings**.

![The Timers page: retainers, submersibles and each character's daily and weekly limits](images/timers.png)

- **What it tracks**: retainer ventures, submersibles and airships, aetherial wheels, crops, the treasure map
  allowance, tribal quests, custom deliveries, Mini and Jumbo Cactpot, leve allowances, squadron missions, and
  how long since each house was visited (with a warning before it can be demolished). Pick the ones you want.
- **A small window** to leave open over the game: green means there's something to do, yellow part done, red
  used up. With one character its timers are listed straight away; with more, click a name to open theirs.
  Click a heading to fold it away. Solid, glass or blurred glass, with vivid or soft colours.
- **The server info bar** shows retainers back, voyages back, crops and (if you like) today's tasks. Click it
  to open the timers.
- **Map allowance shortcut**: if you have [AetherMarket](https://github.com/Seruthei/AetherMarket), click the
  map allowance to jump straight to its map gathering, where you can pick the best-selling map and have it
  gathered for you.
- **Custom deliveries shortcut**: if you have Satisfy, click custom deliveries to go right to them.
- **Coming from Accountant?** Timer settings has a button that brings its data in.

![The small Timers window: retainers, voyages and today's tasks, colour coded](images/timers-window.png)

Timers does the job of the [Accountant](https://github.com/Ottermandias/Accountant) plugin by Ottermandias,
rewritten for this window. Its crop growth times and the way it finds Gold Saucer ticket data come from
Accountant (Apache-2.0).

## Planner pages

- **Checklists**: your own lists of tasks, notes and nested groups, ticked off in game. Right-click a task
  or group to have it untick by itself at the daily or weekly reset.
- **Completion**: every dungeon, trial, raid and other duty, and every quest (main story, side quests
  by zone, Hildibrand, Delivery Moogle, Scholasticate, allied societies...), ticked off from what the game
  says you've completed. Filters for expansions you've started, savage/extreme, deep dungeons, quest
  groups and "hide done"; flag things as in progress or hide them for later; mark anything by hand if the
  game's check is wrong. Everything comes from the game's own data, so it stays current with patches.

The search box at the top also finds settings: type "colour" and every tweak with a colour setting shows up,
with its settings opened.

## Game language

The window is in English, but the tweaks work with the game in English, German, French or Japanese: where
one has to recognise a piece of game text, it uses the game's own words. Two things are less certain outside
English and haven't been tested there:

- **Free Company Buff Timer** reads times like "23h" from the Free Company window. If your language writes
  them another way, it can only learn the time when you start an action yourself.
- **Desynthesis XP Highlight** can't find its line in Japanese tooltips, which have no "Desynthesizable:" label.

## Make it yours

Open **Appearance** in the sidebar.

![The Appearance page in the Abyss look: six looks, three kinds of glass and the living header switch](images/appearance.png)

The same window in each look: Aether, Abyss and Ember on top, Grove, Sakura and Graphite below.

![The AetherTweaks window six times, once in each look](images/looks.png)

- **Looks**: Aether, Abyss, Ember, Grove, Sakura or Graphite. One click changes every color in the window.
- **Glass**: a solid window, glass the game shows through, or blurred glass that softens the game behind it so text stays easy to read.
- **Living header**: light drifts off the crest at the top of the window. Turn it off if you'd rather it held still.

The magnifying glass at the top of the window finds any tweak or page as you type.

## Build it yourself (Windows)

Only needed if you want to change the code. Turn off the installed version first, so you don't run both.

1. Install the **.NET 10 SDK** (x64) and launch the game with Dalamud (XIVLauncher) at least once.
2. In the inner `AetherTweaks` folder (the one with `AetherTweaks.csproj`), run:
   ```
   dotnet build -c Debug
   ```
3. In game: `/xlsettings` → **Experimental** → **Dev Plugin Locations** → add the full path to
   `AetherTweaks\bin\Debug\AetherTweaks.dll` → **+** → **Save and Close**.
4. `/xlplugins` → **Dev Tools** → **Installed Dev Plugins** → enable AetherTweaks.

Dalamud reloads the plugin automatically when you rebuild.

## Adding a tweak

1. Create `Tweaks/MyNewTweak.cs` with a class that inherits `Tweak` (it's found automatically).
2. Fill in `Key`, `Name`, `Description`, `Category`, `OnEnable`, `OnDisable`.
3. For options: set `HasSettings => true`, override `DrawSettings`, add a nested `Settings` class and a
   property for it in `Configuration.cs`. List the options with the form it gives you (`f.Toggle`, `f.Slider`,
   `f.Number`, `f.Text`...), so they match the UI and save themselves.
4. If it needs a Dalamud service that isn't in `Services.cs`, add a `[PluginService]` property there.

A lesson learned the hard way: never write through a game UI pointer you saved earlier (on disable,
unload, etc.). The game may have freed it. Look the node up in the live window again first.

## Support

AetherTweaks is free and every feature stays free. If you'd like to say thanks, you can leave a tip on
[Buy Me a Coffee](https://buymeacoffee.com/seruthei) or support it monthly on
[Patreon](https://www.patreon.com/seruthei).

This is an unofficial fan project, not affiliated with or endorsed by Square Enix.

## License

MIT; see [LICENSE](LICENSE).
