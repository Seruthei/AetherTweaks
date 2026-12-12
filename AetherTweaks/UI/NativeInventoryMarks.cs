using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Interface.Textures;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.System.Memory;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;

namespace AetherTweaks.UI;

/// <summary>
/// Small marks on item icons in your inventory and retainer inventory, built from the game's own UI
/// pieces (image nodes inside each item square) rather than an overlay. The game then layers them
/// like the item pictures themselves: under tooltips, menus and other windows, with no pop-in.
///
/// Tweaks register a provider per corner that says which mark (if any) an item gets. Right before the
/// game draws an inventory grid, each square's two mark nodes are pointed at the right picture or hidden.
/// Nodes are removed when the window closes or the last provider goes away, and only from windows that
/// still exist (writing to freed UI memory crashed the game before).
/// </summary>
internal static unsafe class NativeInventoryMarks
{
    public enum Corner { TopLeft, TopRight }
    /// <summary>CrossLocked is a cross with a small padlock to its right, so it's wider: only for the top-left corner. Padlock is a padlock on its own. None is for a frame without a mark.</summary>
    public enum Shape { Tick, Cross, CrossLocked, Padlock, None }

    /// <summary>Returns the mark picture for an item (from <see cref="Picture"/>), or 0 for none.</summary>
    public delegate nint Provider(uint itemId, bool hq);

    /// <summary>Per corner, each tweak's provider by owner name. The first one with a mark for an item wins; those marked First are asked before the rest.</summary>
    private static readonly Dictionary<(Corner Corner, string Owner), (Provider Ask, bool First)> Providers = new();

    /// <summary>Returns the mark for an on-screen square (bags: 0-139, retainer: 0-174), or 0 for none. For marks that belong to the square, not the item.</summary>
    public delegate nint SquareProvider(bool retainer, int square);

    /// <summary>Bottom-left marks, by owner name. The first one with a mark wins.</summary>
    private static readonly Dictionary<string, SquareProvider> SquareProviders = new();

    private static readonly string[] GridAddons =
    {
        "InventoryGrid", "InventoryGrid0", "InventoryGrid1",
        "InventoryGrid0E", "InventoryGrid1E", "InventoryGrid2E", "InventoryGrid3E",
        "RetainerGrid", "RetainerGrid0", "RetainerGrid1", "RetainerGrid2", "RetainerGrid3", "RetainerGrid4",
    };

    private const uint NodeIdBase = 0x5E2A_0000;
    private const int TexSize = 64;
    private const int LockedWidth = 112;
    /// <summary>A picture this big covers the whole square from the top-left mark's place (a mark is 0.36 of the square, with 0.03 around it).</summary>
    private const int FrameSize = 167;

    private static bool listening;

    /// <summary>Our three nodes per item square, keyed by the square's component node.</summary>
    private static readonly Dictionary<nint, (nint TopLeft, nint TopRight, nint BottomLeft)> SquareNodes = new();

    /// <summary>Which squares belong to which grid window, for removing them when it closes.</summary>
    private static readonly Dictionary<nint, (string Name, List<nint> Squares)> ByAddon = new();

    // ------------------------------------------------------------------ registration

    /// <summary>Registers (or, with null, removes) a tweak's marks for one corner. Owner = the tweak's key.</summary>
    public static void SetProvider(Corner corner, string owner, Provider? provider, bool first = false)
    {
        if (provider == null) Providers.Remove((corner, owner));
        else Providers[(corner, owner)] = (provider, first);
        Listen();
    }

    /// <summary>Registers (or, with null, removes) a tweak's marks for the bottom-left corner, chosen per square.</summary>
    public static void SetSquareProvider(string owner, SquareProvider? provider)
    {
        if (provider == null) SquareProviders.Remove(owner);
        else SquareProviders[owner] = provider;
        Listen();
    }

    private static void Listen()
    {
        var wanted = Providers.Count + SquareProviders.Count > 0;
        if (wanted && !listening)
        {
            foreach (var name in GridAddons)
            {
                Services.AddonLifecycle.RegisterListener(AddonEvent.PreDraw, name, OnGridPreDraw);
                Services.AddonLifecycle.RegisterListener(AddonEvent.PreFinalize, name, OnGridFinalize);
            }
            listening = true;
        }
        else if (!wanted && listening)
        {
            foreach (var name in GridAddons)
            {
                Services.AddonLifecycle.UnregisterListener(AddonEvent.PreDraw, name, OnGridPreDraw);
                Services.AddonLifecycle.UnregisterListener(AddonEvent.PreFinalize, name, OnGridFinalize);
            }
            listening = false;
            RemoveAllNodes();
            FreePictures();
        }
    }

    // ------------------------------------------------------------------ per-frame update

    private static void OnGridPreDraw(AddonEvent type, AddonArgs args)
    {
        try { UpdateGrid((AtkUnitBase*)args.Addon.Address, args.AddonName); }
        catch (Exception ex) { Services.Log.Error(ex, $"[InventoryMarks] Updating {args.AddonName} failed"); }
    }

    private static void UpdateGrid(AtkUnitBase* grid, string name)
    {
        if (grid == null) return;
        var squares = Squares(grid);
        if (squares.Count != 35) return;

        if (!ByAddon.TryGetValue((nint)grid, out var owned))
        {
            owned = (name, new List<nint>());
            ByAddon[(nint)grid] = owned;
        }

        var page = PageOf(name);
        var retainer = name.StartsWith("Retainer", StringComparison.Ordinal);
        var iom = ItemOrderModule.Instance();
        var sorter = iom == null ? null : retainer ? iom->GetActiveRetainerSorter() : iom->InventorySorter;
        var inv = InventoryManager.Instance();
        var count = sorter == null ? 0 : (int)sorter->Items.LongCount;

        for (var k = 0; k < squares.Count; k++)
        {
            var square = (AtkComponentNode*)squares[k];
            var (tl, tr, bl) = EnsureNodes(square, owned.Squares);

            uint itemId = 0;
            var hq = false;
            var mismatch = false;
            if (page >= 0 && sorter != null && page * 35 + k < count)
            {
                var shown = ((AtkComponentDragDrop*)square->Component)->GetIconId();
                var entry = sorter->Items[page * 35 + k].Value;
                var item = entry == null ? null : inv->GetInventorySlot((InventoryType)((int)sorter->InventoryType + entry->Page), entry->Slot);
                if (item != null && item->ItemId != 0)
                {
                    // Safety: the square must show this item's icon, or the mapping is off: no mark.
                    if (shown > 0 && (uint)shown % 1_000_000 == IconOf(item->ItemId))
                    {
                        itemId = item->ItemId;
                        hq = item->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality);
                    }
                    else mismatch = true;
                }
                else if (shown > 0) mismatch = true;
            }

            // The order can change a frame or two before the window redraws (a sort, a move): the square still
            // shows its old item, so its old marks are still right. Keep them a moment instead of blinking off.
            if (mismatch)
            {
                if (!MismatchSince.TryGetValue((nint)square, out var since)) MismatchSince[(nint)square] = since = DateTime.UtcNow;
                if (DateTime.UtcNow - since < TimeSpan.FromSeconds(1)) continue;
            }
            else MismatchSince.Remove((nint)square);

            Show((AtkImageNode*)tl, itemId == 0 ? 0 : Ask(Corner.TopLeft, itemId, hq), false);
            Pulse((AtkImageNode*)tl);
            Show((AtkImageNode*)tr, itemId == 0 ? 0 : Ask(Corner.TopRight, itemId, hq), true);
            Show((AtkImageNode*)bl, itemId == 0 ? 0 : AskSquare(retainer, page * 35 + k), false);
        }
    }

    /// <summary>Squares whose picture doesn't match the order yet, and since when.</summary>
    private static readonly Dictionary<nint, DateTime> MismatchSince = new();

    private static nint Ask(Corner corner, uint itemId, bool hq)
    {
        var pic = Ask(corner, itemId, hq, true);
        return pic != 0 ? pic : Ask(corner, itemId, hq, false);
    }

    private static nint AskSquare(bool retainer, int square)
    {
        foreach (var (owner, p) in SquareProviders)
        {
            try
            {
                var pic = p(retainer, square);
                if (pic != 0) return pic;
            }
            catch (Exception ex)
            {
                Services.Log.Error(ex, $"[InventoryMarks] {owner} (bottom left) failed");
            }
        }
        return 0;
    }

    private static nint Ask(Corner corner, uint itemId, bool hq, bool first)
    {
        foreach (var ((c, owner), p) in Providers)
        {
            if (c != corner || p.First != first) continue;
            try
            {
                var pic = p.Ask(itemId, hq);
                if (pic != 0) return pic;
            }
            catch (Exception ex)
            {
                Services.Log.Error(ex, $"[InventoryMarks] {owner} ({corner}) failed");
            }
        }
        return 0;
    }

    private static void Show(AtkImageNode* node, nint partsList, bool rightAligned)
    {
        if (partsList == 0)
        {
            if (node->AtkResNode.IsVisible()) node->AtkResNode.ToggleVisibility(false);
            return;
        }
        node->PartsList = (AtkUldPartsList*)partsList;
        node->PartId = 0;
        var width = node->PartsList->Parts[0].Width;
        var height = node->PartsList->Parts[0].Height;
        if (node->AtkResNode.Width != width || node->AtkResNode.Height != height)
        {
            // In the right corner a wider picture grows to the left, so it stays inside the square. Extra height is
            // a rim around the label: it goes outside, so the number itself doesn't move.
            if (rightAligned)
            {
                var scale = node->AtkResNode.ScaleX;
                var rim = (height - node->AtkResNode.Height) / 2f * scale;
                node->AtkResNode.SetPositionFloat(node->AtkResNode.X + (node->AtkResNode.Width - width) * scale + rim, node->AtkResNode.Y - rim);
            }
            node->AtkResNode.SetWidth(width);
            node->AtkResNode.SetHeight(height);
        }
        if (!node->AtkResNode.IsVisible()) node->AtkResNode.ToggleVisibility(true);
    }

    /// <summary>Pictures with a frame, which slowly brighten and dim so they catch the eye.</summary>
    private static readonly HashSet<nint> FramedPictures = new();

    private static void Pulse(AtkImageNode* node)
    {
        var framed = node->AtkResNode.IsVisible() && FramedPictures.Contains((nint)node->PartsList);
        var add = (short)(framed ? 35 + 35 * Math.Sin(Environment.TickCount64 / 1000.0 * 3.5) : 0);
        if (node->AtkResNode.AddRed == add) return;
        node->AtkResNode.AddRed = node->AtkResNode.AddGreen = node->AtkResNode.AddBlue = add;
        node->AtkResNode.DrawFlags |= 0x1; // changed: draw it again
    }

    /// <summary>Display page (35 squares each) a grid window shows, or -1 if its inventory window isn't open.</summary>
    internal static int PageOf(string grid)
    {
        switch (grid)
        {
            case "InventoryGrid0E" or "InventoryGrid1E" or "InventoryGrid2E" or "InventoryGrid3E":
                return GetVisible("InventoryExpansion") != null ? grid[13] - '0' : -1;
            case "InventoryGrid0" or "InventoryGrid1":
            {
                var large = GetVisible("InventoryLarge");
                return large == null ? -1 : ((AddonInventoryLarge*)large)->TabIndex * 2 + (grid[13] - '0');
            }
            case "InventoryGrid":
            {
                var normal = GetVisible("Inventory");
                return normal == null ? -1 : ((AddonInventory*)normal)->TabIndex;
            }
            case "RetainerGrid":
            {
                var ret = GetVisible("InventoryRetainer");
                return ret == null ? -1 : ((AddonInventoryRetainer*)ret)->TabIndex;
            }
            default: // RetainerGrid0..4
                return GetVisible("InventoryRetainerLarge") != null ? grid[12] - '0' : -1;
        }
    }

    /// <summary>The 35 item squares of a grid window, in reading order (rows top to bottom, left to right).</summary>
    internal static List<nint> Squares(AtkUnitBase* grid)
    {
        var squares = new List<nint>(35);
        for (var i = 0; i < grid->UldManager.NodeListCount; i++)
        {
            var n = grid->UldManager.NodeList[i];
            if (n == null || (ushort)n->Type < 1000) continue;
            var comp = ((AtkComponentNode*)n)->Component;
            if (comp == null || comp->GetComponentType() != ComponentType.DragDrop) continue;
            squares.Add((nint)n);
        }
        squares.Sort((a, b) =>
        {
            var na = (AtkResNode*)a;
            var nb = (AtkResNode*)b;
            var dy = MathF.Round(na->Y) - MathF.Round(nb->Y);
            return Math.Abs(dy) > 4 ? Math.Sign(dy) : na->X.CompareTo(nb->X);
        });
        return squares;
    }

    // ------------------------------------------------------------------ nodes

    private static (nint, nint, nint) EnsureNodes(AtkComponentNode* square, List<nint> owned)
    {
        if (SquareNodes.TryGetValue((nint)square, out var nodes)) return nodes;

        var uld = &square->Component->UldManager;
        var root = uld->RootNode;
        var w = root != null && root->Width > 0 ? root->Width : (ushort)44;
        var h = root != null && root->Height > 0 ? root->Height : w;
        var size = w * 0.36f;
        var pad = w * 0.03f;

        // The marks must draw above the item picture. The picture's node is nested inside the square, so
        // the marks go right beside it as its siblings. Which side draws on top is checked against the
        // game's own layering (stack count over picture), and verified from the resulting draw list.
        var dd = (AtkComponentDragDrop*)square->Component;
        var iconOwner = dd->AtkComponentIcon == null ? null : (AtkResNode*)dd->AtkComponentIcon->OwnerNode;
        var highOnTop = HigherIndexDrawsOnTop(dd) ?? true;

        // Positions are relative to the parent the marks end up in; offset by that parent's place in the square.
        float ox = 0, oy = 0;
        if (iconOwner != null && iconOwner->ParentNode != null && iconOwner->ParentNode != root)
            // Only nodes inside this square count; the walk stops at the square's edge (going further
            // added the window's screen position and put the marks off screen).
            for (var p = iconOwner->ParentNode; p != null && p != root && IndexIn(uld, p) >= 0; p = p->ParentNode) { ox += p->X; oy += p->Y; }

        var tl = CreateImageNode(NodeIdBase + (uint)SquareNodes.Count * 2, pad - ox, pad - oy, size);
        var tr = CreateImageNode(NodeIdBase + (uint)SquareNodes.Count * 2 + 1, w - size - pad - ox, pad - oy, size);
        // Bottom left: the stack count is on the right, so this corner is free.
        var bl = CreateImageNode(NodeIdBase + 0x8000 + (uint)SquareNodes.Count, pad - ox, h - size - pad * 2 - oy, size);

        // Make room before the game rebuilds its list (another plugin may have added nodes here too).
        if (uld->NodeListCount + 6 > uld->NodeListSize) uld->ExpandNodeListSize((ushort)(uld->NodeListCount + 8));

        var placed = "root";
        if (iconOwner != null && iconOwner->ParentNode != null)
        {
            var theirs = -1;
            foreach (var side in new[] { true, false })
            {
                InsertBeside(iconOwner, (AtkResNode*)tl, side);
                InsertBeside(iconOwner, (AtkResNode*)tr, side);
                InsertBeside(iconOwner, (AtkResNode*)bl, side);
                uld->UpdateDrawNodeList();
                theirs = IndexIn(uld, iconOwner);
                var a = IndexIn(uld, (AtkResNode*)tl);
                var b = IndexIn(uld, (AtkResNode*)tr);
                var c = IndexIn(uld, (AtkResNode*)bl);
                if (theirs >= 0 && a >= 0 && b >= 0 && c >= 0 && (a > theirs) == highOnTop && (b > theirs) == highOnTop && (c > theirs) == highOnTop)
                {
                    placed = $"beside icon ({(side ? "next" : "prev")}), marks {a}/{b}, icon {theirs}";
                    break;
                }
                Detach(uld, (AtkResNode*)tl);
                Detach(uld, (AtkResNode*)tr);
                Detach(uld, (AtkResNode*)bl);
                placed = $"failed (icon {theirs}, tried {a}/{b})";
            }
            if (placed.StartsWith("failed"))
            {
                Attach(uld, (AtkResNode*)tl, false);
                Attach(uld, (AtkResNode*)tr, false);
                Attach(uld, (AtkResNode*)bl, false);
            }
        }
        else
        {
            Attach(uld, (AtkResNode*)tl, false);
            Attach(uld, (AtkResNode*)tr, false);
            Attach(uld, (AtkResNode*)bl, false);
        }
        if (uld->NodeListCount + 2 > uld->NodeListSize) uld->ExpandNodeListSize((ushort)(uld->NodeListCount + 8));
        uld->UpdateDrawNodeList();

        if (!loggedLayering)
        {
            loggedLayering = true;
            Services.Log.Info($"[InventoryMarks] layering: higherOnTop={highOnTop}, placed {placed}, offset {ox},{oy}, list {uld->NodeListCount}");
        }

        nodes = ((nint)tl, (nint)tr, (nint)bl);
        SquareNodes[(nint)square] = nodes;
        owned.Add((nint)square);
        return nodes;
    }

    private static AtkImageNode* CreateImageNode(uint id, float x, float y, float size)
    {
        var node = IMemorySpace.GetUISpace()->Create<AtkImageNode>();
        node->AtkResNode.Type = NodeType.Image;
        node->AtkResNode.NodeId = id;
        node->AtkResNode.NodeFlags = NodeFlags.AnchorTop | NodeFlags.AnchorLeft | NodeFlags.Enabled;
        node->AtkResNode.DrawFlags = 0;
        node->WrapMode = 1;
        node->Flags = 0;
        node->PartsList = null;
        node->PartId = 0;
        node->AtkResNode.SetWidth(TexSize);
        node->AtkResNode.SetHeight(TexSize);
        node->AtkResNode.SetScale(size / TexSize, size / TexSize);
        node->AtkResNode.SetPositionFloat(x, y);
        node->AtkResNode.Color.A = 255;
        node->AtkResNode.MultiplyRed = node->AtkResNode.MultiplyGreen = node->AtkResNode.MultiplyBlue = 100;
        node->AtkResNode.ToggleVisibility(false);
        return node;
    }

    private static bool loggedLayering;

    /// <summary>
    /// In the item's icon, the stack-count text is drawn over the picture. Comparing where the two sit in
    /// the draw list says whether later entries draw on top. Null if it can't tell.
    /// </summary>
    private static bool? HigherIndexDrawsOnTop(AtkComponentDragDrop* dd)
    {
        var icon = dd->AtkComponentIcon;
        if (icon == null) return null;
        var uld = &((AtkComponentBase*)icon)->UldManager;
        int img = -1, txt = -1;
        var best = 0f;
        for (var i = 0; i < uld->NodeListCount; i++)
        {
            var n = uld->NodeList[i];
            if (n == null) continue;
            if (n->Type == NodeType.Text && txt < 0) txt = i;
            if (n->Type == NodeType.Image)
            {
                var area = (float)n->Width * n->Height;
                if (area > best) { best = area; img = i; }
            }
        }
        if (img < 0 || txt < 0) return null;
        return txt > img;
    }

    private static int IndexIn(AtkUldManager* uld, AtkResNode* node)
    {
        if (node == null) return -1;
        for (var i = 0; i < uld->NodeListCount; i++)
            if (uld->NodeList[i] == node) return i;
        return -1;
    }

    /// <summary>Links a node as a sibling right next to an existing node, on its Next or Prev side.</summary>
    private static void InsertBeside(AtkResNode* anchor, AtkResNode* node, bool nextSide)
    {
        var parent = anchor->ParentNode;
        node->ParentNode = parent;
        if (nextSide)
        {
            node->NextSiblingNode = anchor->NextSiblingNode;
            node->PrevSiblingNode = anchor;
            // ChildNode is never changed here: if this lands outside the list the game walks, the node
            // won't show up in the draw list and the caller's check tries the other side.
            if (anchor->NextSiblingNode != null) anchor->NextSiblingNode->PrevSiblingNode = node;
            anchor->NextSiblingNode = node;
        }
        else
        {
            node->PrevSiblingNode = anchor->PrevSiblingNode;
            node->NextSiblingNode = anchor;
            if (anchor->PrevSiblingNode != null) anchor->PrevSiblingNode->NextSiblingNode = node;
            anchor->PrevSiblingNode = node;
        }
        if (parent != null) parent->ChildCount++;
    }

    /// <summary>Links a node under the square's root, at either end of its child list.</summary>
    private static void Attach(AtkUldManager* uld, AtkResNode* node, bool atHead)
    {
        var parent = uld->RootNode;
        node->ParentNode = parent;
        if (parent->ChildNode == null)
        {
            parent->ChildNode = node;
        }
        else if (atHead)
        {
            var head = parent->ChildNode;
            node->PrevSiblingNode = head;
            node->NextSiblingNode = null;
            head->NextSiblingNode = node;
            parent->ChildNode = node;
        }
        else
        {
            var last = parent->ChildNode;
            while (last->PrevSiblingNode != null) last = last->PrevSiblingNode;
            last->PrevSiblingNode = node;
            node->NextSiblingNode = last;
        }
        parent->ChildCount++;
        if (uld->NodeListCount + 2 > uld->NodeListSize) uld->ExpandNodeListSize((ushort)(uld->NodeListCount + 8));
    }

    private static void Detach(AtkUldManager* uld, AtkResNode* node)
    {
        var parent = node->ParentNode;
        if (node->PrevSiblingNode != null) node->PrevSiblingNode->NextSiblingNode = node->NextSiblingNode;
        if (node->NextSiblingNode != null) node->NextSiblingNode->PrevSiblingNode = node->PrevSiblingNode;
        if (parent != null)
        {
            if (parent->ChildNode == node) parent->ChildNode = node->PrevSiblingNode != null ? node->PrevSiblingNode : node->NextSiblingNode;
            if (parent->ChildCount > 0) parent->ChildCount--;
        }
        node->ParentNode = node->PrevSiblingNode = node->NextSiblingNode = null;
    }

    private static void DestroyNode(AtkImageNode* node)
    {
        node->PartsList = null; // the picture is ours and shared; the node must not free it
        node->AtkResNode.Destroy(true);
    }

    /// <summary>Removes our nodes from one grid window (it's closing, or we're shutting down).</summary>
    private static void RemoveFrom(AtkUnitBase* grid, List<nint> squares)
    {
        foreach (var sq in squares)
        {
            MismatchSince.Remove(sq);
            if (!SquareNodes.Remove(sq, out var nodes)) continue;
            var square = (AtkComponentNode*)sq;
            var uld = &square->Component->UldManager;
            Detach(uld, (AtkResNode*)nodes.TopLeft);
            Detach(uld, (AtkResNode*)nodes.TopRight);
            Detach(uld, (AtkResNode*)nodes.BottomLeft);
            uld->UpdateDrawNodeList();
            DestroyNode((AtkImageNode*)nodes.TopLeft);
            DestroyNode((AtkImageNode*)nodes.TopRight);
            DestroyNode((AtkImageNode*)nodes.BottomLeft);
        }
        squares.Clear();
    }

    private static void OnGridFinalize(AddonEvent type, AddonArgs args)
    {
        var ptr = args.Addon.Address;
        if (!ByAddon.Remove(ptr, out var owned)) return;
        try { RemoveFrom((AtkUnitBase*)ptr, owned.Squares); }
        catch (Exception ex) { Services.Log.Error(ex, "[InventoryMarks] Cleanup on close failed"); }
    }

    /// <summary>Removes every node we added, but only from grid windows that still exist.</summary>
    private static void RemoveAllNodes()
    {
        foreach (var (ptr, owned) in ByAddon.ToList())
        {
            var live = Services.GameGui.GetAddonByName(owned.Name);
            if (!live.IsNull && live.Address == ptr)
            {
                try { RemoveFrom((AtkUnitBase*)ptr, owned.Squares); }
                catch (Exception ex) { Services.Log.Error(ex, "[InventoryMarks] Cleanup failed"); }
            }
            // A window that's gone took our nodes with it; just forget them.
            foreach (var sq in owned.Squares) SquareNodes.Remove(sq);
        }
        ByAddon.Clear();
        SquareNodes.Clear();
        MismatchSince.Clear();
    }

    // ------------------------------------------------------------------ pictures

    /// <summary>A mark picture as an image parts list, ready for <see cref="Provider"/> to return. Cached.</summary>
    public static nint Picture(Shape shape, Vector4 colour)
    {
        if (Pictures.TryGetValue((shape, "", Pack(colour)), out var existing)) return existing.PartsList;
        var width = shape == Shape.CrossLocked ? LockedWidth : TexSize;
        return Create((shape, "", Pack(colour)), MarkArt.Render(shape, colour, width, TexSize), width);
    }

    /// <summary>A mark with a glowing frame around the whole square and a star in its bottom-right corner. Only for the top-left corner.</summary>
    public static nint Framed(Shape shape, Vector4 colour, Vector4 frame)
    {
        var key = (shape, $"framed {Pack(frame)}", Pack(colour));
        if (Pictures.TryGetValue(key, out var existing)) return existing.PartsList;
        var width = shape == Shape.CrossLocked ? LockedWidth : TexSize;
        var made = Create(key, MarkArt.RenderFrame(shape == Shape.None ? null : MarkArt.Render(shape, colour, width, TexSize), width, TexSize, frame, FrameSize), FrameSize, FrameSize);
        FramedPictures.Add(made);
        return made;
    }

    /// <summary>
    /// The same for a short number ("+54"). Wider than a mark: up to three characters leave room for one in the
    /// other corner. A look with a rim is only for the top-right corner.
    /// </summary>
    public static nint Label(string text, LabelLook look)
    {
        if (Labels.TryGetValue((text, look), out var existing)) return existing;
        var rim = look.RimSize * 2;
        return Labels[(text, look)] = Create((default, $"{text} {Labels.Count}", 0), LabelArt.Render(text, look), LabelArt.WidthOf(text, TexSize) + rim, TexSize + rim);
    }

    /// <summary>Labels among the <see cref="Pictures"/>, which own them.</summary>
    private static readonly Dictionary<(string, LabelLook), nint> Labels = new();

    private static nint Create((Shape, string, uint) key, byte[] pixels, int width, int height = TexSize)
    {
        var wrap = Services.TextureProvider.CreateFromRaw(RawImageSpecification.Rgba32(width, height), pixels, "AetherTweaks inventory mark");
        var kernel = (Texture*)Services.TextureProvider.ConvertToKernelTexture(wrap, false);

        var space = IMemorySpace.GetUISpace();
        var asset = (AtkUldAsset*)space->Malloc((ulong)sizeof(AtkUldAsset), 8);
        IMemorySpace.Memset(asset, 0, (ulong)sizeof(AtkUldAsset));
        asset->Id = 1;
        asset->AtkTexture.Ctor();
        asset->AtkTexture.KernelTexture = kernel;
        asset->AtkTexture.TextureType = TextureType.KernelTexture;

        var part = (AtkUldPart*)space->Malloc((ulong)sizeof(AtkUldPart), 8);
        part->UldAsset = asset;
        part->U = 0;
        part->V = 0;
        part->Width = (ushort)width;
        part->Height = (ushort)height;

        var list = (AtkUldPartsList*)space->Malloc((ulong)sizeof(AtkUldPartsList), 8);
        list->Id = 1;
        list->PartCount = 1;
        list->Parts = part;

        Pictures[key] = ((nint)list, (nint)kernel);
        return (nint)list;
    }

    /// <summary>By shape, or by text for labels, and colour.</summary>
    private static readonly Dictionary<(Shape, string, uint), (nint PartsList, nint Kernel)> Pictures = new();

    private static void FreePictures()
    {
        var space = IMemorySpace.GetUISpace();
        foreach (var (list, kernel) in Pictures.Values)
        {
            var pl = (AtkUldPartsList*)list;
            var part = pl->Parts;
            var asset = part->UldAsset;
            asset->AtkTexture.KernelTexture = null;
            ((Texture*)kernel)->DecRef();
            IMemorySpace.Free(asset, (ulong)sizeof(AtkUldAsset));
            IMemorySpace.Free(part, (ulong)sizeof(AtkUldPart));
            IMemorySpace.Free(pl, (ulong)sizeof(AtkUldPartsList));
        }
        Pictures.Clear();
        FramedPictures.Clear();
        Labels.Clear();
    }

    private static uint Pack(Vector4 c) =>
        (uint)(Math.Clamp(c.X, 0, 1) * 255) << 16 | (uint)(Math.Clamp(c.Y, 0, 1) * 255) << 8 | (uint)(Math.Clamp(c.Z, 0, 1) * 255);

    // ------------------------------------------------------------------ helpers

    private static readonly Dictionary<uint, uint> IconCache = new();

    internal static uint IconOf(uint itemId)
    {
        if (IconCache.TryGetValue(itemId, out var icon)) return icon;
        icon = Services.Data.GetExcelSheet<Item>().TryGetRow(itemId, out var row) ? row.Icon : 0u;
        IconCache[itemId] = icon;
        return icon;
    }

    internal static AtkUnitBase* GetVisible(string name)
    {
        var ptr = Services.GameGui.GetAddonByName(name);
        if (ptr.IsNull) return null;
        var a = (AtkUnitBase*)ptr.Address;
        return a->IsVisible ? a : null;
    }
}

/// <summary>Draws the mark pictures (anti-aliased, 4x4 samples per pixel) into RGBA pixels.</summary>
internal static class MarkArt
{
    public static byte[] Render(NativeInventoryMarks.Shape shape, Vector4 colour, int width, int size)
    {
        var px = new byte[width * size * 4];
        const int ss = 4;
        for (var y = 0; y < size; y++)
        for (var x = 0; x < width; x++)
        {
            var acc = Vector4.Zero; // premultiplied sum
            for (var sy = 0; sy < ss; sy++)
            for (var sx = 0; sx < ss; sx++)
            {
                // Sample position: the mark's disc has radius 1 around 0,0. A wide picture continues to the right.
                var u = ((x + (sx + 0.5f) / ss) / size) * 2f - 1f;
                var v = ((y + (sy + 0.5f) / ss) / size) * 2f - 1f;
                var c = Badge(shape, colour, u, v);
                acc += new Vector4(c.X * c.W, c.Y * c.W, c.Z * c.W, c.W);
            }
            acc /= ss * ss;
            var i = (y * width + x) * 4;
            var a = acc.W;
            px[i + 0] = (byte)(a > 0 ? Math.Clamp(acc.X / a, 0, 1) * 255 : 0);
            px[i + 1] = (byte)(a > 0 ? Math.Clamp(acc.Y / a, 0, 1) * 255 : 0);
            px[i + 2] = (byte)(a > 0 ? Math.Clamp(acc.Z / a, 0, 1) * 255 : 0);
            px[i + 3] = (byte)(Math.Clamp(a, 0, 1) * 255);
        }
        return px;
    }

    /// <summary>A thick rounded frame with a dark edge, a tint over the whole square, a star bottom right, and a mark (if any) top left.</summary>
    public static byte[] RenderFrame(byte[]? mark, int markWidth, int markHeight, Vector4 colour, int size)
    {
        const float round = 22f, edge = 3f, solid = 15f, rim = 18f, fade = 34f, star = 31f;
        var px = new byte[size * size * 4];
        var half = size / 2f;
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            // How far inside the rounded outline this pixel is.
            var q = Vector2.Abs(new Vector2(x + 0.5f - half, y + 0.5f - half)) - new Vector2(half - round);
            var inside = round - Vector2.Max(q, Vector2.Zero).Length() - Math.Min(Math.Max(q.X, q.Y), 0f);
            var c = new Vector3(colour.X, colour.Y, colour.Z);
            var a = Math.Clamp(inside, 0f, 1f);
            if (inside < edge || (inside >= solid && inside < rim)) { c = Vector3.Zero; a *= 0.75f; } // dark lines either side, so it shows on any icon
            else if (inside >= rim) a = 0.14f + Math.Max(0f, 0.42f * (1f - (inside - rim) / fade));

            // The star, on its own dark disc.
            var p = new Vector2(x + 0.5f, y + 0.5f) - new Vector2(size - star - 3f);
            var away = p.Length();
            if (away < star)
            {
                var inStar = 0;
                for (var s = 0; s < 16; s++)
                    if (InStar(p + new Vector2((s % 4 - 1.5f) / 4f, (s / 4 - 1.5f) / 4f), star * 0.80f)) inStar++;
                var part = inStar / 16f;
                var disc = Math.Clamp(star - away, 0f, 1f) * 0.92f;
                c = Vector3.Lerp(Vector3.Lerp(c, new Vector3(0.05f), disc), new Vector3(colour.X, colour.Y, colour.Z), part);
                a = Math.Max(a * (1f - disc) + disc, part);
            }

            if (mark != null && x < markWidth && y < markHeight)
            {
                var m = (y * markWidth + x) * 4;
                var top = mark[m + 3] / 255f;
                var sum = top + a * (1f - top);
                if (sum > 0) c = (new Vector3(mark[m], mark[m + 1], mark[m + 2]) / 255f * top + c * (a * (1f - top))) / sum;
                a = sum;
            }

            var i = (y * size + x) * 4;
            px[i + 0] = (byte)(Math.Clamp(c.X, 0f, 1f) * 255);
            px[i + 1] = (byte)(Math.Clamp(c.Y, 0f, 1f) * 255);
            px[i + 2] = (byte)(Math.Clamp(c.Z, 0f, 1f) * 255);
            px[i + 3] = (byte)(Math.Clamp(a, 0f, 1f) * 255);
        }
        return px;
    }

    /// <summary>A five-pointed star around 0,0, point up.</summary>
    private static bool InStar(Vector2 p, float radius)
    {
        const float step = MathF.PI / 5;
        // Fold it onto one half-point, then check which side of that point's edge it's on.
        var angle = MathF.Atan2(p.X, -p.Y);
        angle = MathF.Abs(angle - MathF.Round(angle / (2 * step)) * 2 * step);
        var q = new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * p.Length();
        Vector2 tip = new(radius, 0), inner = new Vector2(MathF.Cos(step), MathF.Sin(step)) * radius * 0.45f;
        var e = inner - tip;
        return e.X * (q.Y - tip.Y) - e.Y * (q.X - tip.X) >= 0;
    }

    /// <summary>A dark disc with a coloured tick or cross on it.</summary>
    private static Vector4 Badge(NativeInventoryMarks.Shape shape, Vector4 colour, float u, float v)
    {
        var p = new Vector2(u, v);
        if (shape == NativeInventoryMarks.Shape.Padlock) return Padlock(p / 0.96f);
        if (shape == NativeInventoryMarks.Shape.CrossLocked && u > 1f) return Padlock((p - new Vector2(1.76f, -0.26f)) / 0.7f);
        var result = Vector4.Zero;
        if (p.Length() <= 0.96f) result = new Vector4(0, 0, 0, 0.72f);

        const float half = 0.15f; // stroke half-width
        var on = shape == NativeInventoryMarks.Shape.Tick
            ? Seg(p, new(-0.48f, 0.04f), new(-0.13f, 0.40f)) <= half || Seg(p, new(-0.13f, 0.40f), new(0.50f, -0.36f)) <= half
            : Seg(p, new(-0.40f, -0.40f), new(0.40f, 0.40f)) <= half || Seg(p, new(-0.40f, 0.40f), new(0.40f, -0.40f)) <= half;
        return on ? colour with { W = 1f } : result;
    }

    /// <summary>An amber padlock on its own dark disc (radius 1 around 0,0).</summary>
    private static Vector4 Padlock(Vector2 p)
    {
        var r = p.Length();
        if (r > 1f) return Vector4.Zero;
        var body = Math.Abs(p.X) <= 0.48f && p.Y is >= -0.08f and <= 0.56f;
        var ring = Vector2.Distance(p, new Vector2(0, -0.14f));
        var shackle = p.Y < -0.08f && ring is >= 0.20f and <= 0.42f;
        return body || shackle ? Hex(0xFFC23D) : new Vector4(0, 0, 0, 0.78f);
    }

    private static float Seg(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        var t = Math.Clamp(Vector2.Dot(p - a, ab) / ab.LengthSquared(), 0f, 1f);
        return Vector2.Distance(p, a + ab * t);
    }

    private static Vector4 Hex(uint rgb) => new(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, 1f);
}
