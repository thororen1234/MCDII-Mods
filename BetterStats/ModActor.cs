using System;
using System.Collections.Generic;
using NeoRune;
using UE.Angelscript;
using UE.CommonUI;
using UE.CoreUObject;
using UE.Engine;
using UE.InputCore;
using UE.InventorySystem;
using UE.SlateCore;
using UE.SWCoreGameplay;
using UE.UMG;

namespace BetterStats;

[ModSetting.Select(ViewSetting, "Tooltip View", "Compact, Key For Details", "Always Full", "Always Compact")]
[ModSetting.Select(KeySetting, "Details Key", "Alt", "Ctrl", "Shift")]
[ModSetting.Select(PadSetting, "Controller Details Button", "Off", "L3", "R3", "LT", "RT", Default = 2)]
public partial class ModActor : AActor, ISettingsEvents
{
    const string ViewSetting = "view";
    const string KeySetting = "key";
    const string PadSetting = "pad";
    const string BodyStyle = "/OreUI/UI/Typography/TextStyles/Style_Body_Text.Style_Body_Text_C";
    const float ScanInterval = 0.1f;

    int view;
    int key;
    int pad = 2;
    bool details;
    bool keyWasDown;
    bool open;
    double lastOpen;
    double nextScan;
    UCommonActivatableWidget? host;

    readonly List<UAS_SpicewoodTooltipFullDescription> descriptions = [];
    readonly List<UVerticalBox?> panels = [];
    readonly List<string> shown = [];
    readonly List<string> gameTexts = [];
    readonly List<string> setTexts = [];
    readonly List<FSlateFontInfo> fonts = [];
    readonly List<FLinearColor> textColors = [];
    readonly Dictionary<string, FSWSessionUID> titleMatches = new();
    readonly Dictionary<string, UTexture2D> icons = new();

    protected override void ReceiveBeginPlay()
    {
        SetTickableWhenPaused(true);
        foreach (var name in new[] { "sword", "arrow", "bolt", "combo", "reach", "star", "clock", "cycle", "shield", "power", "book", "orb", "heart", "dot" })
        {
            var icon = Images.Load(this, name + ".png");
            if (icon != null) icons[name] = icon;
        }
    }

    protected override void ReceiveEndPlay(EEndPlayReason reason)
    {
        for (int i = 0; i < descriptions.Count; i++)
        {
            if (!UKismetSystemLibrary.IsValid(descriptions[i])) continue;
            panels[i]?.RemoveFromParent();
            var text = descriptions[i].DescriptionText;
            if (panels[i] == null && text != null && setTexts[i] != "" && UKismetTextLibrary.Conv_TextToString(text.GetText()) == setTexts[i])
                text.SetText(gameTexts[i]);
        }
    }

    public override void ReceiveTick(float deltaSeconds)
    {
        var mods = UKismetInputLibrary.GetModifierKeysState();
        var down = key == 1 ? UKismetInputLibrary.ModifierKeysState_IsControlDown(mods)
            : key == 2 ? UKismetInputLibrary.ModifierKeysState_IsShiftDown(mods)
            : UKismetInputLibrary.ModifierKeysState_IsAltDown(mods);
        if (pad > 0)
        {
            var button = new FKey { KeyName = pad == 1 ? "Gamepad_LeftThumbstick" : pad == 2 ? "Gamepad_RightThumbstick" : pad == 3 ? "Gamepad_LeftTrigger" : "Gamepad_RightTrigger" };
            for (int i = 0; i < 4; i++)
            {
                var controller = UGameplayStatics.GetPlayerController(this, i);
                if (controller != null && controller.IsInputKeyDown(button)) down = true;
            }
        }
        if (down && !keyWasDown && open && view == 0)
        {
            details = !details;
            nextScan = 0;
        }
        keyWasDown = down;

        var now = World.RealTime(this);
        if (now < nextScan) return;
        nextScan = now + ScanInterval;
        Scan(now);
    }

    void Scan(double now)
    {
        if (!loaded) LoadTables();
        UWidgetBlueprintLibrary.GetAllWidgetsOfClass(this, out var found, Unreal.ClassOf<UAS_SpicewoodTooltipFullDescription>(), false);
        var done = new List<UAS_SpicewoodTooltipFullDescription>();
        foreach (var widget in found)
        {
            if (widget is not UAS_SpicewoodTooltipFullDescription description || description.DescriptionText == null) continue;
            var visible = true;
            UCommonActivatableWidget? screen = null;
            UAS_SpicewoodTooltip? tooltip = null;
            UAS_SpicewoodHoveredItemTooltip? hovered = null;
            UAS_SpicewoodBlacksmithItemUpgradeTooltip? upgrade = null;
            var merchant = false;
            var blacksmith = false;
            var enchantsmith = false;
            UObject? at = description;
            for (int i = 0; i < 64 && at != null; i++)
            {
                if (at is UWidget w)
                {
                    if (!w.IsVisible())
                    {
                        visible = false;
                        break;
                    }
                    if (screen == null && w is UCommonActivatableWidget activatable) screen = activatable;
                    if (tooltip == null && w is UAS_SpicewoodTooltip itemTooltip) tooltip = itemTooltip;
                    if (hovered == null && w is UAS_SpicewoodHoveredItemTooltip hoveredTooltip) hovered = hoveredTooltip;
                    if (upgrade == null && w is UAS_SpicewoodBlacksmithItemUpgradeTooltip upgradeTooltip) upgrade = upgradeTooltip;
                    if (w is UAS_SpicewoodHoveredMerchantItemTooltip) merchant = true;
                    if (w is UAS_SpicewoodHoveredBlacksmithItemTooltip || w is UAS_SpicewoodBlacksmithItemUpgradeTooltip) blacksmith = true;
                    if (w is UAS_SpicewoodHoveredEnchantsmithItemTooltip) enchantsmith = true;
                    UObject? parent = w.GetParent();
                    if (parent == null) parent = UKismetSystemLibrary.GetOuterObject(w);
                    at = parent;
                }
                else if (at is UWidgetTree) at = UKismetSystemLibrary.GetOuterObject(at);
                else break;
            }
            if (!visible || (screen != null && !screen.IsActivated())) continue;
            if (screen != null) host = screen;
            done.Add(description);
            Show(description, tooltip, hovered, upgrade, merchant, blacksmith, enchantsmith);
        }

        for (int i = descriptions.Count - 1; i >= 0; i--)
        {
            if (!UKismetSystemLibrary.IsValid(descriptions[i]))
            {
                descriptions.RemoveAt(i);
                panels.RemoveAt(i);
                shown.RemoveAt(i);
                gameTexts.RemoveAt(i);
                setTexts.RemoveAt(i);
                fonts.RemoveAt(i);
                textColors.RemoveAt(i);
                continue;
            }
            // A box beside the description stays when the game hides the description for the next item.
            if (done.Contains(descriptions[i]) || shown[i] == "") continue;
            panels[i]?.SetVisibility(ESlateVisibility.Collapsed);
            shown[i] = "";
        }

        var screenOpen = host != null && UKismetSystemLibrary.IsValid(host) && host.IsActivated();
        if (done.Count > 0) lastOpen = now;
        else if (!screenOpen && now - lastOpen > 0.3)
        {
            details = false;
            host = null;
            titleMatches.Clear();
        }
        open = done.Count > 0 || screenOpen;
    }

    void Show(UAS_SpicewoodTooltipFullDescription description, UAS_SpicewoodTooltip? tooltip, UAS_SpicewoodHoveredItemTooltip? hovered,
        UAS_SpicewoodBlacksmithItemUpgradeTooltip? upgrade, bool merchant, bool blacksmith, bool enchantsmith)
    {
        var index = descriptions.IndexOf(description);
        if (index < 0) index = Track(description);

        var pawn = description.GetOwningPlayerPawn();
        if (pawn == null) pawn = World.Player(this);
        var entry = new FInventoryEntry();
        var found = false;
        if (hovered != null && hovered.Refund != null)
            for (int i = 0; i < 4 && !found; i++)
            {
                var player = UGameplayStatics.GetPlayerPawn(this, i);
                if (player != null && UInventoryHelperLibrary.GetInventoryEntryFromID(player, hovered.Refund.ItemUID, out var owned))
                {
                    entry = owned;
                    pawn = player;
                    found = true;
                }
            }

        if (!found && merchant && pawn != null)
        {
            UWidgetBlueprintLibrary.GetAllWidgetsOfClass(this, out var cells, Unreal.ClassOf<UAS_VillageMerchantGridEntry>(), false);
            var picked = -1;
            foreach (var widget in cells)
                if (widget is UAS_VillageMerchantGridEntry cell && cell.IsVisible() && (cell.IsHovered() || cell.HasAnyUserFocus()))
                    if (picked < 0 || cell.GetOwningPlayerPawn() == pawn) picked = cell.RepresentedIndex;
            if (picked >= 0)
            {
                var stock = new List<FInventoryEntry>();
                for (int tier = 0; tier < 3; tier++)
                    foreach (var item in UInventoryHelperLibrary.GetAllItemsInSlot(pawn, GameUI.Tag($"SW.ItemSlot.Inventory.VillageMerchant.Tier{tier}")))
                        stock.Add(item);
                if (picked < stock.Count)
                {
                    entry = stock[picked];
                    found = true;
                }
            }
        }

        if (!found && tooltip != null && pawn != null)
        {
            var title = GameUI.FindOfClass(tooltip, Unreal.ClassOf<UAS_SpicewoodTooltipTitle>()) as UAS_SpicewoodTooltipTitle;
            var powerModule = GameUI.FindOfClass(tooltip, Unreal.ClassOf<UAS_SpicewoodTooltipPower>()) as UAS_SpicewoodTooltipPower;
            var name = title != null ? Read(title.ItemNameText).Trim().ToLower() : "";
            var shownPower = powerModule != null ? LastNumber(Read(powerModule.PowerText)) : -1;
            var match = $"{UKismetSystemLibrary.GetObjectName(pawn)}|{name}|{shownPower}|{upgrade != null}";
            if (name != "" && titleMatches.ContainsKey(match))
                found = UInventoryHelperLibrary.GetInventoryEntryFromID(pawn, titleMatches[match], out entry);
            else if (name != "")
            {
                var candidates = UInventoryHelperLibrary.GetAllEquippedItems(pawn, false, false, true);
                foreach (var slot in new[] { "MeleeWeapon", "RangedWeapon", "Armor.Helmet", "Armor.Chest", "Armor.Leggings", "Armor.Boots", "Artifact", "Talisman" })
                    foreach (var item in UInventoryHelperLibrary.GetAllItemsInSlot(pawn, GameUI.Tag($"SW.ItemSlot.Inventory.{slot}")))
                        candidates.Add(item);
                double best = -1;
                foreach (var item in candidates)
                {
                    var itemPower = item.ItemData.GeneratorData.PowerGeneratorValues.ItemPower;
                    if (shownPower >= 0)
                    {
                        // The upgrade screen shows the new power: the item is the strongest one not above it.
                        if (upgrade != null ? itemPower > shownPower + 0.5 || itemPower <= best : Math.Abs(itemPower - shownPower) > 1) continue;
                    }
                    else if (found) continue;
                    if (UKismetTextLibrary.Conv_TextToString(UInventoryHelperLibrary.GetTypeTitle(pawn, item.ItemData.TypeTag, false)).Trim().ToLower() != name) continue;
                    entry = item;
                    found = true;
                    best = itemPower;
                    if (upgrade == null) break;
                }
                titleMatches.Add(match, found ? entry.ItemData.SessionUID : new FSWSessionUID());
            }
        }

        lines.Clear();
        extra.Clear();
        if (found && pawn != null)
        {
            double target = 0;
            if (blacksmith)
            {
                if (upgrade == null)
                {
                    UWidgetBlueprintLibrary.GetAllWidgetsOfClass(this, out var upgrades, Unreal.ClassOf<UAS_SpicewoodBlacksmithItemUpgradeTooltip>(), false);
                    foreach (var widget in upgrades)
                        if (widget is UAS_SpicewoodBlacksmithItemUpgradeTooltip shownUpgrade && shownUpgrade.IsVisible()) upgrade = shownUpgrade;
                }
                if (upgrade != null) target = LastNumber(Read(upgrade.NewLevelTextBlock));
            }
            var book = 0;
            if (enchantsmith)
            {
                var bookName = "";
                UWidgetBlueprintLibrary.GetAllWidgetsOfClass(this, out var smiths, Unreal.ClassOf<UAS_Enchantsmith>(), false);
                foreach (var widget in smiths)
                    if (widget is UAS_Enchantsmith smith && smith.IsVisible() && smith.EnchantmentTooltip != null && smith.EnchantmentTooltip.IsVisible()
                        && GameUI.FindOfClass(smith.EnchantmentTooltip, Unreal.ClassOf<UAS_SpicewoodTooltipTitle>()) is UAS_SpicewoodTooltipTitle bookTitle)
                        bookName = Read(bookTitle.ItemNameText);
                if (bookName == "")
                {
                    UWidgetBlueprintLibrary.GetAllWidgetsOfClass(this, out var previews, Unreal.ClassOf<UAS_EnchantmentPreview>(), false);
                    foreach (var widget in previews)
                        if (widget is UAS_EnchantmentPreview preview && preview.IsVisible()) bookName = Read(preview.Title);
                }
                bookName = bookName.ToLower();
                if (bookName.Contains("sharpness")) book = 1;
                else if (bookName.Contains("impact")) book = 2;
            }
            Build(pawn, entry, target, book);
        }

        var full = view == 1 || (view == 0 && details);
        var content = "";
        var hidden = false;
        var marked = false;
        for (int i = 0; i < lines.Count; i++)
        {
            if (extra[i] && !full)
            {
                hidden = true;
                if (lines[i].Contains("|u") || lines[i].Contains("|d")) marked = true;
                continue;
            }
            content += (content == "" ? "" : "\n") + lines[i];
        }
        if (hidden && view == 0)
        {
            var keys = key == 1 ? "Ctrl" : key == 2 ? "Shift" : "Alt";
            if (pad > 0) keys += pad == 1 ? " / L3" : pad == 2 ? " / R3" : pad == 3 ? " / LT" : " / RT";
            content += $"{(content == "" ? "" : "\n")}{(marked ? "a!|s " : "s")}{keys}: details";
        }
        if (content == shown[index] && panels[index] != null) return;
        shown[index] = content;
        Render(index, content);
    }

    int Track(UAS_SpicewoodTooltipFullDescription description)
    {
        var text = description.DescriptionText;
        // Loaded before any widget is made (loading can let the garbage collector run).
        var font = new FSlateFontInfo();
        var color = Ui.Color(1, 1, 1, 1);
        TSubclassOf<UCommonTextStyle>? styleClass = text != null ? text.DefaultTextStyleOverrideClass : null;
        var bodyClass = Unreal.LoadClass<UCommonTextStyle>(BodyStyle);
        // The style the description is drawn in: its override, else its CommonUI style, else the style set's default.
        if (text != null && text.bOverrideDefaultStyle && text.DefaultTextStyleOverride.Font.FontObject != null)
        {
            font = text.DefaultTextStyleOverride.Font;
            color = text.DefaultTextStyleOverride.ColorAndOpacity.SpecifiedColor;
        }
        else if (styleClass != null && UGameplayStatics.SpawnObject(styleClass, this) is UCommonTextStyle style)
        {
            style.GetFont(out font);
            style.GetColor(out color);
        }
        else if (text != null && text.DefaultTextStyle.Font.FontObject != null)
        {
            font = text.DefaultTextStyle.Font;
            color = text.DefaultTextStyle.ColorAndOpacity.SpecifiedColor;
        }
        else if (bodyClass != null && UGameplayStatics.SpawnObject(bodyClass, this) is UCommonTextStyle body)
        {
            body.GetFont(out font);
            body.GetColor(out color);
        }
        if (font.Size <= 0) font.Size = 18;

        var box = Ui.Column(description.WidgetTree);
        var placed = false;
        if (box != null && text != null && text.GetParent() is UVerticalBox) placed = GameUI.InsertNextTo(text, box, true);
        else if (box != null && description.GetParent() is UVerticalBox) placed = GameUI.InsertNextTo(description, box, true);
        descriptions.Add(description);
        panels.Add(placed ? box : null);
        shown.Add("");
        gameTexts.Add("");
        setTexts.Add("");
        fonts.Add(font);
        textColors.Add(color);
        return descriptions.Count - 1;
    }

    void Render(int index, string content)
    {
        var description = descriptions[index];
        var box = panels[index];
        if (box == null)
        {
            var text = description.DescriptionText;
            if (text == null) return;
            var current = UKismetTextLibrary.Conv_TextToString(text.GetText());
            if (current != setTexts[index]) gameTexts[index] = current;
            var plain = "";
            foreach (var row in content.Split("\n"))
            {
                var parts = row.Split("|");
                if (row.StartsWith("#"))
                {
                    if (parts.Length >= 2) plain += $"\n{parts[0].Substring(1)} {UKismetStringLibrary.Conv_StringToInt(parts[1]) * 100 / Steps}%";
                    continue;
                }
                plain += "\n";
                foreach (var part in parts)
                    if (part.Length > 1 && !part.StartsWith("@")) plain += part.Substring(1);
            }
            var all = content == "" ? gameTexts[index] : $"{gameTexts[index]}\n{plain}";
            if (all == current) return;
            text.SetText(all);
            setTexts[index] = all;
            return;
        }

        if (box.GetParent() == null)
        {
            var anchor = description.DescriptionText;
            if (anchor != null && anchor.GetParent() is UVerticalBox) GameUI.InsertNextTo(anchor, box, true);
            else GameUI.InsertNextTo(description, box, true);
        }
        box.ClearChildren();
        if (content == "")
        {
            box.SetVisibility(ESlateVisibility.Collapsed);
            return;
        }
        box.SetVisibility(ESlateVisibility.SelfHitTestInvisible);
        var tree = description.WidgetTree;
        var font = fonts[index];
        var size = font.Size;
        var first = true;
        foreach (var row in content.Split("\n"))
        {
            var line = Ui.Row(tree);
            if (line == null) continue;
            var parts = row.Split("|");
            if (row.StartsWith("#") && parts.Length >= 3)
            {
                var label = Ui.Text(tree, parts[0].Substring(1), 1);
                if (label != null)
                {
                    label.SetFont(font);
                    label.SetColorAndOpacity(Ui.SlateColor(textColors[index]));
                    label.SetMinDesiredWidth(size * 4.5f);
                    line.AddChildToHorizontalBox(label)?.SetVerticalAlignment(EVerticalAlignment.VAlign_Center);
                }
                var value = UKismetStringLibrary.Conv_StringToInt(parts[1]);
                var reference = UKismetStringLibrary.Conv_StringToInt(parts[2]);
                var bar = UGameplayStatics.SpawnObject(Unreal.ClassOf<USizeBox>(), tree) as USizeBox;
                var fill = Ui.Row(tree);
                if (bar != null && fill != null)
                {
                    bar.SetWidthOverride(size * 7);
                    bar.SetHeightOverride(size * 0.45f);
                    bar.AddChild(fill);
                    var common = reference >= 0 ? Math.Min(value, reference) : value;
                    var change = reference >= 0 ? Math.Abs(value - reference) : 0;
                    for (int part = 0; part < 3; part++)
                    {
                        var steps = part == 0 ? common : part == 1 ? change : Steps - common - change;
                        if (steps <= 0) continue;
                        var tint = part == 0 ? Ui.Color(1, 0.78f, 0.3f, 1) : part == 2 ? Ui.Color(0.25f, 0.25f, 0.25f, 0.8f)
                            : value > reference ? Ui.Color(0.4f, 0.9f, 0.4f, 1) : Ui.Color(0.95f, 0.35f, 0.3f, 1);
                        var piece = UGameplayStatics.SpawnObject(Unreal.ClassOf<UBorder>(), tree) as UBorder;
                        if (piece == null) continue;
                        piece.SetBrushColor(tint);
                        fill.AddChildToHorizontalBox(piece)?.SetSize(new FSlateChildSize { SizeRule = ESlateSizeRule.Fill, Value = steps });
                    }
                    line.AddChildToHorizontalBox(bar)?.SetVerticalAlignment(EVerticalAlignment.VAlign_Center);
                }
            }
            else
                foreach (var part in parts)
                {
                    if (part.Length < 2) continue;
                    var code = part.Substring(0, 1);
                    if (code == "@")
                    {
                        var name = part.Substring(1);
                        var icon = icons.ContainsKey(name) ? Ui.Image(tree, icons[name], size * 0.8f, size * 0.8f) : null;
                        if (icon?.GetChildAt(0) is UImage picture) picture.SetColorAndOpacity(textColors[index]);
                        var place = icon != null ? line.AddChildToHorizontalBox(icon) : null;
                        place?.SetVerticalAlignment(EVerticalAlignment.VAlign_Center);
                        // Down to the middle of the capitals: the text's box also holds room for descenders.
                        place?.SetPadding(new FMargin { Top = size * 0.12f, Right = size * 0.35f });
                        continue;
                    }
                    var tint = code == "a" ? Ui.Color(1, 0.78f, 0.3f, 1) : code == "s" ? Ui.Color(0.62f, 0.62f, 0.62f, 1)
                        : code == "u" ? Ui.Color(0.4f, 0.9f, 0.4f, 1) : code == "d" ? Ui.Color(0.95f, 0.35f, 0.3f, 1) : textColors[index];
                    var text = Ui.Text(tree, part.Substring(1), 1);
                    if (text == null) continue;
                    text.SetFont(font);
                    text.SetColorAndOpacity(Ui.SlateColor(tint));
                    line.AddChildToHorizontalBox(text)?.SetVerticalAlignment(EVerticalAlignment.VAlign_Center);
                }
            box.AddChildToVerticalBox(line)?.SetPadding(new FMargin { Top = first ? size * 0.5f : size * 0.15f });
            first = false;
        }
    }

    static string Read(UTextBlock? text) => text != null ? UKismetTextLibrary.Conv_TextToString(text.GetText()) : "";

    static double LastNumber(string text)
    {
        var digits = "";
        var last = "";
        for (int i = 0; i < text.Length; i++)
        {
            var letter = text.Substring(i, 1);
            if ("0123456789".Contains(letter)) digits += letter;
            else
            {
                if (digits != "") last = digits;
                digits = "";
            }
        }
        if (digits != "") last = digits;
        return last != "" ? UKismetStringLibrary.Conv_StringToDouble(last) : -1;
    }

    public void OnSettingChanged(string id, string value)
    {
        if (id == ViewSetting) view = ModSettings.ToInt(value);
        else if (id == KeySetting) key = ModSettings.ToInt(value);
        else if (id == PadSetting) pad = ModSettings.ToInt(value);
        else return;
        nextScan = 0;
    }

    public void OnSettingsReset()
    {
        view = 0;
        key = 0;
        pad = 2;
        nextScan = 0;
    }

    public void OnKeybindChanged(string id, FKey key, FKey secondaryKey) { }
    public void OnButtonPressed(string id) { }
}

[Asset("/Game/Mods/BlueprintLoader/BPI_ModSettings")]
public interface ISettingsEvents
{
    void OnButtonPressed(string Id);
    void OnKeybindChanged(string Id, FKey Key, FKey SecondaryKey);
    void OnSettingChanged(string Id, string Value);
    void OnSettingsReset();
}
