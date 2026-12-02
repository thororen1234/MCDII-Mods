using System.Collections.Generic;
using NeoRune;
using UE.CoreUObject;
using UE.Engine;
using UE.InputCore;
using UE.Slate;
using UE.SlateCore;
using UE.UMG;

namespace BetterBlueprintLoader;

/// <summary>
/// The Mods tab of the game's settings, in the settings' own look (see <see cref="GameLook"/>): the list of mods (the
/// loader first), and a page for each with what its ModInfo says about it, whether it runs, and its settings page. Like
/// the game's tabs, it has two parts: the list where the game's settings list is, and the details of the row under the
/// mouse (or the controller's focus) in the game's details frame.
/// </summary>
public class ModsPage : UUserWidget
{
    // What's shown: the list, the loader's page, or a mod's page (its index).
    const int ListPage = -2;
    const int LoaderPage = -1;
    const float ControlWidth = 420;
    // Inside the game's details frame, where its own text starts.
    const float DetailsInset = 32;

    ModManager? manager;
    GameLook? look;
    UWidgetTree? tree;
    UVerticalBox? content;
    UCanvasPanel? canvas;
    UScrollBox? listArea;
    UBorder? detailsArea;
    UTextBlock? detailsTitle;
    UTextBlock? detailsBody;
    UTextBlock? detailsMore;
    // The page's buttons, to find the one with the controller's focus, and what the details show now.
    List<PageButton> buttons = new();
    // The page's rows made of the game's settings rows (see GameRow), and the state line of a mod's page.
    List<GameRow> rows = new();
    UTextBlock? stateLine;
    // The row to give the focus after the page is made again ("first", or "index/action"), when a row had it.
    string focusWanted;
    // Set while the page changes a setting itself and shows the change in place: the page isn't made again for it.
    bool inPlace;
    // Reset Settings was asked for once: the next one resets.
    bool resetArmed;
    int hoveredIndex;
    string hoveredAction;
    bool hoverChanged;
    string detailsShown;
    int selected;
    // The page shown is made in the loader's own look: the whole tab is, or this mod's page crashed the game once.
    bool plain;
    // Widget settings' widgets, made again each time the page is.
    List<UUserWidget> settingWidgets = new();
    // Slider settings' value texts, by setting index: dragging updates the text, not the whole page.
    Dictionary<int, UTextBlock> sliderTexts = new();
    bool dragging;
    // Which of the mod's settings showed when the page was made (see ModManager.ShownKey): made again when that changes.
    string shownKey;
    // Where rows go: the page's column, or one of two side by side (settings with a Side, until a Side End), and how far
    // in from the left (settings with Indent).
    UVerticalBox? into;
    UHorizontalBox? sideRow;
    UVerticalBox? leftColumn;
    UVerticalBox? rightColumn;
    USizeBox? leftBox;
    USizeBox? rightBox;
    float indent;
    const float IndentWidth = 40;
    const float ColumnGap = 16;

    // What the player did, done on the next Update: the page's controls report it from the middle of the game's input
    // code, where making the page again or saving isn't safe (both can let the garbage collector run, and the clicked
    // button itself would be destroyed while its click still runs). Per entry: the setting (-1 for the page's own), what
    // to do, its text, its key and whether that's the second key.
    List<int> queuedIndex = new();
    List<string> queuedAction = new();
    List<string> queuedText = new();
    List<FKey> queuedKey = new();
    List<bool> queuedSecondary = new();
    // The last slider move (whether there was one, the setting, where to), and whether the page is to be made again.
    bool sliderMoved;
    int movedSlider;
    float movedTo;
    bool refreshWanted;

    /// <summary>
    /// Makes the page, empty: keep it in a field, then <see cref="Refresh"/> it. Until it's in a field, only this code's
    /// locals hold it, and the garbage collector doesn't see those: anything that can let it run (like Log.Write, which
    /// saves) would destroy the page while it's being made.
    /// </summary>
    public static ModsPage? Create(ModManager manager, GameLook look)
    {
        var page = UWidgetBlueprintLibrary.Create(manager, Unreal.ClassOf<ModsPage>(), World.PlayerController(manager)) as ModsPage;
        if (page == null) return null;
        page.manager = manager;
        page.look = look;
        page.selected = ListPage;
        page.hoveredIndex = -1;
        page.hoveredAction = "";
        page.detailsShown = "";
        page.focusWanted = "";
        if (!page.Build()) return null;
        return page;
    }

    bool Build()
    {
        tree = Ui.Tree(this);
        canvas = UGameplayStatics.SpawnObject(Unreal.ClassOf<UCanvasPanel>(), tree) as UCanvasPanel;
        listArea = UGameplayStatics.SpawnObject(Unreal.ClassOf<UScrollBox>(), tree) as UScrollBox;
        content = Ui.Column(tree);
        detailsArea = UGameplayStatics.SpawnObject(Unreal.ClassOf<UBorder>(), tree) as UBorder;
        var details = Ui.Column(tree);
        if (tree == null || canvas == null || listArea == null || content == null || detailsArea == null || details == null || look == null) return false;
        listArea.AddChild(content);
        canvas.AddChildToCanvas(listArea);
        // The details have no background of their own: they sit in the game's details frame.
        detailsArea.SetBrushColor(Ui.Color(0, 0, 0, 0));
        detailsArea.SetPadding(new FMargin { Left = DetailsInset, Top = DetailsInset, Right = DetailsInset, Bottom = DetailsInset });
        detailsTitle = look.Text(tree, "", "section");
        detailsBody = look.Text(tree, "", "body");
        detailsMore = look.Text(tree, "", "body");
        detailsBody?.SetAutoWrapText(true);
        detailsMore?.SetAutoWrapText(true);
        detailsMore?.SetOpacity(0.7f);
        details.AddChildToVerticalBox(detailsTitle);
        details.AddChildToVerticalBox(detailsBody)?.SetPadding(new FMargin { Top = 16 });
        details.AddChildToVerticalBox(detailsMore)?.SetPadding(new FMargin { Top = 24 });
        detailsArea.AddChild(details);
        canvas.AddChildToCanvas(detailsArea);
        tree.RootWidget = canvas;
        return true;
    }

    /// <summary>
    /// Puts the list and the details where the game's own are (in the page's units, from its top left): GameMenus keeps
    /// the page over the settings panel, which can move.
    /// </summary>
    public void Arrange(FVector2D listAt, FVector2D listSize, FVector2D detailsAt, FVector2D detailsSize)
    {
        Place(listArea, listAt, listSize);
        Place(detailsArea, detailsAt, detailsSize);
    }

    static void Place(UWidget? widget, FVector2D at, FVector2D size)
    {
        if (widget?.Slot is not UCanvasPanelSlot slot) return;
        slot.SetPosition(at);
        slot.SetSize(size);
    }

    /// <summary>What the page has, for the log: what's missing makes Refresh do nothing.</summary>
    public string Ready() => $"manager {manager != null}, look {look != null}, tree {tree != null}, content {content != null}";

    /// <summary>Shows everything again, as it is now.</summary>
    public void Refresh()
    {
        if (manager == null || content == null || tree == null || look == null)
        {
            manager?.Note("Mods page: not refreshed: " + Ready());
            return;
        }
        refreshWanted = false;
        // A mod's page that crashed the game in the game's look is made plain, even when the rest of the tab isn't.
        var folder = selected == ListPage ? "" : SelectedFolder();
        plain = look.Plain || (folder != "" && manager.PlainPageOf(folder));
        manager.MakingPage(plain ? "" : folder);
        var hadFocus = FocusedRow(out var focusKey);
        if (focusWanted == "") focusWanted = focusKey;
        content.ClearChildren();
        CloseSide();
        indent = 0;
        shownKey = selected == ListPage ? "" : manager.ShownKey(SelectedFolder());
        rows.Clear();
        stateLine = null;
        resetArmed = false;
        settingWidgets.Clear();
        sliderTexts.Clear();
        buttons.Clear();
        hoveredIndex = -1;
        hoveredAction = "";
        detailsShown = "";
        manager.Note(selected == ListPage ? "Mods page: the list" : $"Mods page: {SelectedFolder()}");
        if (selected == ListPage) ShowList();
        else ShowMod();
        ShowDetails();
        // The controller (or keyboard) was on a row: it goes on the same one again, or the first of a new page.
        if (hadFocus) FocusRow(focusWanted);
        focusWanted = "";
    }

    /// <summary>Whether a row of the page has the focus, and which ("index/action").</summary>
    bool FocusedRow(out string key)
    {
        key = "";
        foreach (var row in rows)
            if (row != null && UKismetSystemLibrary.IsValid(row) && row.HasAnyUserFocus())
            {
                key = $"{row.Index}/{row.Action}";
                return true;
            }
        foreach (var button in buttons)
            if (button != null && UKismetSystemLibrary.IsValid(button) && button.HasAnyUserFocus()) return true;
        return false;
    }

    void FocusRow(string key)
    {
        GameRow? first = null;
        foreach (var row in rows)
        {
            if (row == null || !row.bIsFocusable) continue;
            if (first == null) first = row;
            if ($"{row.Index}/{row.Action}" == key)
            {
                row.SetKeyboardFocus();
                return;
            }
        }
        first?.SetKeyboardFocus();
    }

    /// <summary>The game's buttons in the rows put their own labels back when they change: every frame, they get the page's.</summary>
    public void KeepLabels()
    {
        foreach (var row in rows)
            if (row != null) row.KeepLabel();
    }

    /// <summary>
    /// Reset asked for (the Reset row, or X): on a mod's page with settings, its Reset row asks to confirm, and the next
    /// one resets.
    /// </summary>
    public void AskReset()
    {
        if (selected == ListPage) return;
        var reset = RowFor(-1, "reset");
        if (reset == null) return;
        if (resetArmed)
        {
            Clicked(-1, "reset");
            return;
        }
        resetArmed = true;
        reset.SetButton("Confirm");
        reset.SetKeyboardFocus();
        Focused(reset);
        SetDetails("Reset Settings", "Puts this mod's settings back to their defaults. Choose Confirm to reset them.", "");
        detailsShown = "";
    }

    // The row the controller was last on.
    GameRow? lastFocused;

    /// <summary>A row got the focus (the controller moved onto it): the list scrolls to show it.</summary>
    public void Focused(GameRow row)
    {
        lastFocused = row;
        if (row.IsHovered()) return;
        listArea?.ScrollWidgetIntoView(row, true, EDescendantScrollDestination.IntoView, 8);
    }

    /// <summary>Whether a keybind row is waiting for a key.</summary>
    public bool Capturing()
    {
        foreach (var row in rows)
            if (row != null && UKismetSystemLibrary.IsValid(row) && row.Capturing) return true;
        return false;
    }

    /// <summary>Whether one of the page's rows or buttons has the controller's focus.</summary>
    public bool HasFocus() => FocusedRow(out var key);

    /// <summary>Gives the controller's focus to the page: the row it was last on, else the first.</summary>
    public void TakeFocus()
    {
        if (lastFocused != null && UKismetSystemLibrary.IsValid(lastFocused) && rows.Contains(lastFocused))
        {
            lastFocused.SetKeyboardFocus();
            return;
        }
        FocusRow("");
    }

    /// <summary>Shows a mod's page (by folder; the loader's own too), or the list for "" or a mod that isn't installed.</summary>
    public void Open(string folder)
    {
        if (manager == null) return;
        int index = manager.Folders.IndexOf(folder);
        selected = folder == Unreal.ModName ? LoaderPage : (index >= 0 ? index : ListPage);
        focusWanted = "first";
        refreshWanted = true;
    }

    /// <summary>The Mods tab was chosen again: the list, like the game's tabs start at their top.</summary>
    public void BackToList()
    {
        if (selected == ListPage) return;
        focusWanted = $"-1/select:{selected}";
        selected = ListPage;
        refreshWanted = true;
    }

    /// <summary>A keybind row waits for a key: the details say so.</summary>
    public void KeyCaptureStarted(bool secondary)
    {
        SetDetails("Press a key", secondary ? "Press the key or controller button for the second box." : "Press a key, or a controller button for the second box.", "Esc cancels.");
        detailsShown = "";
    }

    public void KeyCaptureEnded()
    {
        detailsShown = "";
        ShowDetails();
    }

    /// <summary>One of the game's settings rows for the page, or null (plain look, or not in the game).</summary>
    GameRow? Game(string kind, int index, string action, string name)
    {
        if (look == null || plain) return null;
        var row = GameRow.Make(this, look, kind, index, action);
        if (row == null) return null;
        rows.Add(row);
        row.SetName(name);
        return row;
    }

    GameRow? RowFor(int index, string action)
    {
        foreach (var row in rows)
            if (row != null && row.Index == index && row.Action == action) return row;
        return null;
    }

    /// <summary>Makes the page again on the next <see cref="Update"/>.</summary>
    public void RefreshLater() => refreshWanted = true;

    /// <summary>A setting changed: the page shows the new value if it's that mod's.</summary>
    public void SettingChanged(string folder)
    {
        if (!dragging && !inPlace && selected != ListPage && folder == SelectedFolder()) refreshWanted = true;
    }

    /// <summary>
    /// Does what the player did since the last call, then makes the page again if that changed it. Called by the loader's
    /// own timer, outside the game's input code.
    /// </summary>
    public void Update()
    {
        if (queuedIndex.Count > 0)
        {
            var indices = queuedIndex;
            var actions = queuedAction;
            var texts = queuedText;
            var keys = queuedKey;
            var secondaries = queuedSecondary;
            queuedIndex.Clear();
            queuedAction.Clear();
            queuedText.Clear();
            queuedKey.Clear();
            queuedSecondary.Clear();
            for (int i = 0; i < indices.Count; i++)
            {
                if (actions[i] == "key") KeyPickedNow(indices[i], secondaries[i], keys[i]);
                else if (actions[i] == "text" || actions[i] == "hex") TextEnteredNow(indices[i], actions[i] == "hex", texts[i]);
                else Act(indices[i], actions[i]);
            }
        }
        if (sliderMoved)
        {
            var index = movedSlider;
            sliderMoved = false;
            SliderMovedNow(index, movedTo);
        }
        // A setting other settings show or hide by changed: the page is made again with the ones shown now.
        if (!refreshWanted && selected != ListPage && manager != null && manager.ShownKey(SelectedFolder()) != shownKey) refreshWanted = true;
        if (refreshWanted) Refresh();
        else FollowFocus();
    }

    /// <summary>The mouse went onto a row (index and action as its button's): its details show on the next Update.</summary>
    public void Hovered(int index, string action)
    {
        hoveredIndex = index;
        hoveredAction = action;
        hoverChanged = true;
    }

    /// <summary>The controller doesn't hover: the details follow the row it has focused, else the one hovered.</summary>
    void FollowFocus()
    {
        foreach (var button in buttons)
            if (button != null && UKismetSystemLibrary.IsValid(button) && button.HasAnyUserFocus() && (button.Index != hoveredIndex || button.Action != hoveredAction))
            {
                hoveredIndex = button.Index;
                hoveredAction = button.Action;
                hoverChanged = true;
            }
        if (!hoverChanged) return;
        hoverChanged = false;
        ShowDetails();
    }

    /// <summary>
    /// The details of the row hovered or focused: a mod in the list, a setting or control on a mod's page, else the
    /// page's mod.
    /// </summary>
    void ShowDetails()
    {
        if (manager == null) return;
        var key = $"{selected}/{hoveredIndex}/{hoveredAction}";
        if (key == detailsShown) return;
        detailsShown = key;
        UKismetStringLibrary.Split(hoveredAction, ":", out var verb, out var argument, ESearchCase.CaseSensitive, ESearchDir.FromStart);
        if (selected == ListPage)
        {
            if (verb == "select") ShowModDetails(UKismetStringLibrary.Conv_StringToInt(argument));
            else SetDetails("Mods", $"{manager.Running()} of {manager.Mods.Count} mods running.", "Choose a mod to see its page: its details and settings, turning it on and off, and when it starts.");
            return;
        }
        var info = manager.InfoOf(SelectedFolder());
        if (hoveredIndex >= 0 && info != null && hoveredIndex < info.Settings.Count)
        {
            var setting = ModInfos.Setting(info, hoveredIndex);
            SetDetails(setting.Label, setting.Description, "");
            return;
        }
        switch (hoveredAction)
        {
            case "onoff":
                SetDetails("Enabled", "Turns the mod off or on right away. Remembered for next time.", "Turning a mod off stops it, but what it already changed in the game can stay until the next level.");
                return;
            case "up":
            case "down":
                SetDetails("Start order", "Mods start one after another, in the order of the Mods list. Counts from the next level, or Restart Mods.", "");
                return;
            case "reset":
                SetDetails("Reset Settings", "Puts this mod's settings back to their defaults.", "");
                return;
        }
        ShowModDetails(selected);
    }

    /// <summary>A mod's details (LoaderPage: the loader's own).</summary>
    void ShowModDetails(int index)
    {
        if (manager == null) return;
        var folder = index < 0 ? Unreal.ModName : manager.Folders[index];
        var info = manager.InfoOf(folder);
        var more = info != null && info.Version != "" ? $"Version {info.Version}" : "";
        more = Join(more, UpdateText(folder));
        if (index >= 0) more = Join(more, StateText(index));
        if (info != null && info.Author != "") more = Join(more, "By " + info.Author);
        SetDetails(ModInfos.Name(info, folder), ModInfos.Description(info), more);
    }

    /// <summary>What the update check found for a mod: "" when it isn't on Nexus Mods or the check is off.</summary>
    string UpdateText(string folder)
    {
        if (manager == null || !manager.OnNexus(folder)) return "";
        var latest = manager.UpdateOf(folder);
        if (latest != "") return "Update available: " + latest;
        if (manager.UpdateState == "done") return "Up to date";
        if (manager.UpdateState == "failed") return "Unable to check for updates";
        return "";
    }

    /// <summary>A mod's name in the list, marked when it has an update.</summary>
    string ListName(int index)
    {
        if (manager == null) return "";
        var folder = index < 0 ? Unreal.ModName : manager.Folders[index];
        var name = ModInfos.Name(manager.InfoOf(folder), folder);
        return manager.UpdateOf(folder) != "" ? name + " (update available)" : name;
    }

    static string Join(string first, string second) => first == "" ? second : (second == "" ? first : first + "\n" + second);

    /// <summary>The press sound of the page's button rows (the game's settings rows all play it), or null.</summary>
    public UObject? RowSound()
    {
        foreach (var row in rows)
        {
            var sound = row != null && UKismetSystemLibrary.IsValid(row) ? row.ButtonSound() : null;
            if (sound != null) return sound;
        }
        return null;
    }

    void SetDetails(string title, string body, string more)
    {
        detailsTitle?.SetText(title);
        detailsBody?.SetText(body);
        detailsMore?.SetText(more);
    }

    void Queue(int index, string action, string text, FKey key, bool secondary)
    {
        queuedIndex.Add(index);
        queuedAction.Add(action);
        queuedText.Add(text);
        queuedKey.Add(key);
        queuedSecondary.Add(secondary);
    }

    string SelectedFolder() => selected < 0 || manager == null ? Unreal.ModName : manager.Folders[selected];

    UTextBlock? Text(string text, string role) => look?.Text(tree, text, role);

    UTextBlock? Wrapped(string text)
    {
        var label = Text(text, "body");
        label?.SetAutoWrapText(true);
        return label;
    }

    /// <summary>Text made fainter: what explains something, under it.</summary>
    static UTextBlock? Dimmed(UTextBlock? text)
    {
        text?.SetOpacity(0.65f);
        return text;
    }

    void ShowList()
    {
        if (manager == null || tree == null) return;
        var heading = Game(GameRow.Header, -1, "", "Installed Mods");
        if (heading != null)
        {
            Add(heading, 0);
            if (manager.AnyPlainPage)
            {
                var retry = Game(GameRow.Button, -1, "retryPlain", "Retry Game Look");
                if (retry != null) Add(retry, 8);
            }
            if (manager.Notice != "") Add(Wrapped(manager.Notice), 8);
            if (manager.Warning != "") Add(Wrapped(manager.Warning), 8);
            ModRow(-1, ListName(-1), 4);
            for (int i = 0; i < manager.Mods.Count; i++) ModRow(i, ListName(i), 4);
            if (manager.Mods.Count == 0 && manager.Started) Add(Wrapped("No mods found in the ~mods folder"), 12);
            return;
        }
        var header = Ui.Row(tree);
        if (header != null)
        {
            header.AddChildToHorizontalBox(Text("Installed Mods", "section"))?.SetSize(new FSlateChildSize { Value = 1, SizeRule = ESlateSizeRule.Fill });
            header.AddChildToHorizontalBox(Dimmed(Text($"{manager.Running()} of {manager.Mods.Count} running", "body")))?.SetVerticalAlignment(EVerticalAlignment.VAlign_Bottom);
            Add(header, 0);
        }
        if (manager.AnyPlainPage)
            AddRow("Retry Game Look", null, -1, "retryPlain", 8);
        if (manager.Notice != "") Add(Wrapped(manager.Notice), 8);
        if (manager.Warning != "") Add(Wrapped(manager.Warning), 8);
        AddRow(ListName(-1), ModRight(-1), -1, "select:-1", 12);
        for (int i = 0; i < manager.Mods.Count; i++) AddRow(ListName(i), ModRight(i), -1, "select:" + i, 4);
        if (manager.Mods.Count == 0 && manager.Started) Add(Wrapped("No mods found in the ~mods folder"), 12);
    }

    /// <summary>A mod in the list, as one of the game's button rows: SETTINGS, or why it isn't running.</summary>
    void ModRow(int index, string name, float top)
    {
        var row = Game(GameRow.Button, -1, "select:" + index, name);
        if (row == null || manager == null) return;
        var info = manager.InfoOf(index < 0 ? Unreal.ModName : manager.Folders[index]);
        var state = index < 0 ? "Running" : manager.States[index];
        if (state == "Crashed") row.SetButton("Crashed");
        else if (state == "Off") row.SetButton("Off");
        else if (state == "Running" || state == "Nothing to run") row.SetButton(HasSettings(info) ? "Settings" : (state == "Running" ? "" : "Game files"));
        else row.SetButton(state);
        Add(row, top);
    }

    /// <summary>What a mod's row has at the right: why it isn't running, if it isn't, and SETTINGS if it has any.</summary>
    UWidget? ModRight(int index)
    {
        if (manager == null || tree == null || look == null) return null;
        var right = Ui.Row(tree);
        if (right == null) return null;
        if (index >= 0 && manager.States[index] != "Running")
            right.AddChildToHorizontalBox(Text(StateText(index), "value"))?.SetVerticalAlignment(EVerticalAlignment.VAlign_Center);
        var info = manager.InfoOf(index < 0 ? Unreal.ModName : manager.Folders[index]);
        if (HasSettings(info))
        {
            var button = right.AddChildToHorizontalBox(look.ButtonLook(tree, "Settings"));
            button?.SetPadding(new FMargin { Left = 24 });
            button?.SetVerticalAlignment(EVerticalAlignment.VAlign_Center);
        }
        return right;
    }

    static bool HasSettings(ModDetails? info)
    {
        if (info == null) return false;
        for (int i = 0; i < info.Settings.Count; i++)
            if (info.Settings[i].Id != "" || info.Settings[i].Type == SettingKind.Widget) return true;
        return false;
    }

    string StateText(int index)
    {
        if (manager == null) return "";
        var state = manager.States[index];
        if (state == "Running") return "On";
        if (state == "Crashed") return "Off: crashed the game while starting";
        if (state == "Nothing to run") return "Changes game files";
        return state;
    }

    void ShowMod()
    {
        if (manager == null || tree == null) return;
        var folder = SelectedFolder();
        var info = manager.InfoOf(folder);
        var back = Game(GameRow.Button, -1, "list", "Back to Mods");
        if (back != null)
        {
            back.SetButton("Back");
            Add(back, 0);
        }
        else Add(SmallButton("Back to Mods", -1, "list"), 0);

        // The title, and the version at the right.
        var header = Ui.Row(tree);
        if (header != null)
        {
            var title = header.AddChildToHorizontalBox(Text(ModInfos.Name(info, folder), "title"));
            title?.SetSize(new FSlateChildSize { Value = 1, SizeRule = ESlateSizeRule.Fill });
            title?.SetVerticalAlignment(EVerticalAlignment.VAlign_Center);
            if (info != null && info.Version != "") header.AddChildToHorizontalBox(Dimmed(Text("Version " + info.Version, "body")))?.SetVerticalAlignment(EVerticalAlignment.VAlign_Center);
            Add(header, 20);
        }
        if (info != null && info.Author != "")
        {
            var author = Underlined(Text("By " + info.Author, "body"), info.AuthorUrl != "");
            Add(info.AuthorUrl != "" ? Clickable(author, -1, "website") : author, 4);
        }
        // The update check's finding; a newer version links to the mod's page on Nexus Mods.
        var update = UpdateText(folder);
        if (update != "")
        {
            if (manager.UpdateOf(folder) != "") Add(Clickable(Underlined(Text(update, "body"), true), -1, "nexus"), 6);
            else Add(Dimmed(Text(update, "body")), 6);
        }
        var description = ModInfos.Description(info);
        if (description != "") Add(Wrapped(description), 16);

        if (selected == LoaderPage)
        {
            if (manager.Notice != "") Add(Wrapped(manager.Notice), 12);
            if (manager.Warning != "") Add(Wrapped(manager.Warning), 6);
            if (manager.Stopped != "") Add(Wrapped(manager.Stopped), 6);
        }
        else
        {
            var heading = Game(GameRow.Header, -1, "", "Mod");
            if (heading != null)
            {
                Add(heading, 24);
                stateLine = Wrapped(StateLine());
                Add(stateLine, 8);
                if (manager.CanRun(selected))
                {
                    var enabled = Game(GameRow.Toggle, -1, "onoff", "Enabled");
                    enabled?.SetToggle(manager.IsOn(selected));
                    Add(enabled, 8);
                }
                var earlier = Game(GameRow.Button, -1, "up", "Start Earlier");
                earlier?.SetButton("Earlier");
                Add(earlier, 4);
                var later = Game(GameRow.Button, -1, "down", "Start Later");
                later?.SetButton("Later");
                Add(later, 4);
            }
            else
            {
                Add(Text("Mod", "section"), 28);
                stateLine = Wrapped(StateLine());
                Add(Dimmed(stateLine), 8);
                if (manager.CanRun(selected)) AddRow("Enabled", look?.Switch(tree, manager.IsOn(selected)), -1, "onoff", 8);
                AddRow("Start order", StartButtons(), -1, "", 4);
            }
        }

        if (info == null) return;
        bool hasSettings = false;
        for (int i = 0; i < info.Settings.Count; i++)
        {
            if (info.Settings[i].Id != "" || info.Settings[i].Type == SettingKind.Widget) hasSettings = true;
            var setting = ModInfos.Setting(info, i);
            if (setting.Type == SettingKind.SideEnd)
            {
                CloseSide();
                continue;
            }
            if (!manager.Shown(folder, i)) continue;
            PlaceSide(setting);
            indent = setting.Indent ? IndentWidth : 0;
            AddSetting(folder, i, setting);
            indent = 0;
        }
        CloseSide();
        if (!hasSettings) return;
        var reset = Game(GameRow.Button, -1, "reset", "Reset Settings");
        if (reset != null)
        {
            reset.SetButton("Reset");
            Add(reset, 24);
        }
        else AddRow("Reset Settings", look?.ButtonLook(tree, "Reset"), -1, "reset", 28);
    }

    string StateLine()
    {
        if (manager == null || selected < 0) return "";
        if (manager.States[selected] == "Running") return $"Running, started in {manager.Times[selected]:0.0} ms";
        return StateText(selected);
    }

    /// <summary>Start Earlier and Start Later, side by side in the game's button look.</summary>
    UWidget? StartButtons()
    {
        if (tree == null || look == null) return null;
        var row = Ui.Row(tree);
        if (row == null) return null;
        row.AddChildToHorizontalBox(PageButtonWith(look.Text(tree, "Earlier", "button"), -1, "up", look.Button()));
        row.AddChildToHorizontalBox(PageButtonWith(look.Text(tree, "Later", "button"), -1, "down", look.Button()))?.SetPadding(new FMargin { Left = 8 });
        return row;
    }

    /// <summary>A button in the game's list button look, on its own (Back to Mods).</summary>
    UWidget? SmallButton(string text, int index, string action)
    {
        if (tree == null || look == null) return null;
        var row = Ui.Row(tree);
        if (row == null) return null;
        row.AddChildToHorizontalBox(PageButtonWith(look.Text(tree, text, "button"), index, action, look.Button()));
        return row;
    }

    /// <summary>Text with a line under it, like the game's links (or without one).</summary>
    UWidget? Underlined(UTextBlock? text, bool line)
    {
        if (tree == null || text == null || !line) return text;
        var column = Ui.Column(tree);
        var rule = UGameplayStatics.SpawnObject(Unreal.ClassOf<UBorder>(), tree) as UBorder;
        var size = UGameplayStatics.SpawnObject(Unreal.ClassOf<USizeBox>(), tree) as USizeBox;
        var fit = Ui.Row(tree);
        if (column == null || rule == null || size == null || fit == null) return text;
        rule.SetBrushColor(Ui.Color(1, 1, 1, 0.8f));
        size.SetHeightOverride(2);
        size.AddChild(rule);
        column.AddChildToVerticalBox(text);
        column.AddChildToVerticalBox(size)?.SetPadding(new FMargin { Top = 2 });
        // In a row, so the line is as wide as the text, not the page.
        fit.AddChildToHorizontalBox(column);
        return fit;
    }

    void Add(UWidget? widget, float top) => AddPadded(widget, new FMargin { Top = top });

    /// <summary>Adds a row where rows go now (the page, or a column), a step in for an indented setting.</summary>
    void AddPadded(UWidget? widget, FMargin padding)
    {
        var target = into ?? content;
        if (widget == null || target == null) return;
        padding.Left += indent;
        target.AddChildToVerticalBox(widget)?.SetPadding(padding);
    }

    /// <summary>
    /// Puts a setting in its column: "Right" in the right one, any other Side in the left one, both opened side by side
    /// when the first comes; a setting without one ends them, like a Side End. Its SideWidth sizes its column: a fraction
    /// of the page (up to 1), or pixels.
    /// </summary>
    void PlaceSide(SettingEntry setting)
    {
        var side = UKismetStringLibrary.ToLower(UKismetStringLibrary.Trim(UKismetStringLibrary.TrimTrailing(setting.Side)));
        if (side == "")
        {
            CloseSide();
            return;
        }
        if (sideRow == null) OpenSide();
        bool right = side == "right";
        into = right ? rightColumn : leftColumn;
        if (setting.SideWidth <= 0) return;
        var box = right ? rightBox : leftBox;
        var other = right ? leftBox : rightBox;
        if (box?.Slot is not UHorizontalBoxSlot slot || other?.Slot is not UHorizontalBoxSlot otherSlot) return;
        if (setting.SideWidth <= 1)
        {
            box.ClearWidthOverride();
            slot.SetSize(new FSlateChildSize { Value = (float)setting.SideWidth, SizeRule = ESlateSizeRule.Fill });
            otherSlot.SetSize(new FSlateChildSize { Value = 1 - (float)setting.SideWidth, SizeRule = ESlateSizeRule.Fill });
        }
        else
        {
            box.SetWidthOverride((float)setting.SideWidth);
            slot.SetSize(new FSlateChildSize { Value = 1, SizeRule = ESlateSizeRule.Automatic });
            otherSlot.SetSize(new FSlateChildSize { Value = 1, SizeRule = ESlateSizeRule.Fill });
        }
    }

    /// <summary>Two columns side by side, half the page each until a setting sizes one.</summary>
    void OpenSide()
    {
        if (tree == null) return;
        into = null;
        sideRow = Ui.Row(tree);
        leftColumn = Ui.Column(tree);
        rightColumn = Ui.Column(tree);
        leftBox = UGameplayStatics.SpawnObject(Unreal.ClassOf<USizeBox>(), tree) as USizeBox;
        rightBox = UGameplayStatics.SpawnObject(Unreal.ClassOf<USizeBox>(), tree) as USizeBox;
        if (sideRow == null || leftColumn == null || rightColumn == null || leftBox == null || rightBox == null)
        {
            sideRow = null;
            return;
        }
        leftBox.AddChild(leftColumn);
        rightBox.AddChild(rightColumn);
        var left = sideRow.AddChildToHorizontalBox(leftBox);
        left?.SetSize(new FSlateChildSize { Value = 1, SizeRule = ESlateSizeRule.Fill });
        var right = sideRow.AddChildToHorizontalBox(rightBox);
        right?.SetSize(new FSlateChildSize { Value = 1, SizeRule = ESlateSizeRule.Fill });
        right?.SetPadding(new FMargin { Left = ColumnGap });
        Add(sideRow, 4);
    }

    /// <summary>Back to rows across the whole page.</summary>
    void CloseSide()
    {
        into = null;
        sideRow = null;
        leftColumn = null;
        rightColumn = null;
        leftBox = null;
        rightBox = null;
    }

    /// <summary>
    /// A settings row: the label at the left, something at the right, on the game's row background. With an action, the
    /// whole row is a button.
    /// </summary>
    void AddRow(string label, UWidget? right, int index, string action, float top)
    {
        if (look == null || tree == null) return;
        var line = Ui.Row(tree);
        if (line == null) return;
        var text = line.AddChildToHorizontalBox(Text(label, "label"));
        text?.SetSize(new FSlateChildSize { Value = 1, SizeRule = ESlateSizeRule.Fill });
        text?.SetVerticalAlignment(EVerticalAlignment.VAlign_Center);
        if (right != null)
        {
            var slot = line.AddChildToHorizontalBox(right);
            slot?.SetVerticalAlignment(EVerticalAlignment.VAlign_Center);
            slot?.SetPadding(new FMargin { Left = 32 });
        }
        // Every row is a button in the game's row look, so it lights up and shows its details while hovered or focused.
        // One without an action does nothing when clicked: its own controls take the clicks.
        Add(PageButtonWith(line, index, action, look.RowButton()), top);
    }

    /// <summary>A widget as a button with a style: the page's button around it.</summary>
    UWidget? PageButtonWith(UWidget? widget, int index, string action, FButtonStyle style)
    {
        if (widget == null || tree == null) return null;
        var button = UGameplayStatics.SpawnObject(Unreal.ClassOf<PageButton>(), tree) as PageButton;
        if (button == null) return widget;
        button.Setup(this, index, action);
        buttons.Add(button);
        button.SetStyle(style);
        if (button.AddChild(widget) is UButtonSlot slot)
        {
            slot.SetHorizontalAlignment(EHorizontalAlignment.HAlign_Fill);
            slot.SetVerticalAlignment(EVerticalAlignment.VAlign_Fill);
            slot.SetPadding(new FMargin());
        }
        return button;
    }

    /// <summary>A widget as a link: the page's button around it, with only a faint highlight of its own.</summary>
    UWidget? Clickable(UWidget? widget, int index, string action)
    {
        var invisible = new FSlateBrush { DrawAs = ESlateBrushDrawType.NoDrawType };
        var hover = Look.Rounded(Ui.Color(1, 1, 1, 0.05f), Ui.Color(1, 1, 1, 0), 0, 2);
        return PageButtonWith(widget, index, action, new FButtonStyle { Normal = invisible, Hovered = hover, Pressed = hover, Disabled = invisible, NormalPadding = new FMargin(), PressedPadding = new FMargin() });
    }

    void AddSetting(string folder, int index, SettingEntry setting)
    {
        if (manager == null || tree == null || look == null) return;
        manager.GetValue(folder, setting.Id, out var value);
        if (AddGameSetting(folder, index, setting, value)) return;
        switch (setting.Type)
        {
            case SettingKind.Heading:
                Add(Text(setting.Label, "section"), 28);
                return;
            case SettingKind.Text:
                Add(Wrapped(setting.Label), 8);
                return;
            case SettingKind.Spacer:
                var spacer = UGameplayStatics.SpawnObject(Unreal.ClassOf<USpacer>(), tree) as USpacer;
                spacer?.SetSize(new FVector2D { X = 1, Y = setting.Height });
                Add(spacer, 0);
                return;
            case SettingKind.Widget:
                AddWidgetSetting(folder, setting);
                return;
            case SettingKind.Toggle:
                AddRow(setting.Label, look.Switch(tree, value == "true"), index, "toggle", 4);
                break;
            case SettingKind.Slider:
                AddSlider(index, setting, UKismetStringLibrary.Conv_StringToDouble(value));
                break;
            case SettingKind.Select:
                AddRow(setting.Label, look.ButtonLook(tree, ChoiceText(folder, setting, value)), index, "next", 4);
                break;
            case SettingKind.UrlButton:
            case SettingKind.EventButton:
                var text = setting.ButtonText != "" ? setting.ButtonText : (setting.Type == SettingKind.UrlButton ? "Open" : setting.Label);
                AddRow(setting.Label, look.ButtonLook(tree, text), index, setting.Type == SettingKind.UrlButton ? "url" : "event", 4);
                break;
            case SettingKind.Keybind:
                AddRow(setting.Label, Fixed(Keys(folder, index, setting)), index, "", 4);
                break;
            case SettingKind.TextInput:
                AddRow(setting.Label, Fixed(Look.TextBox(tree, this, index, false, value, setting.Placeholder)), index, "", 4);
                break;
            case SettingKind.Colour:
                AddRow(setting.Label, Fixed(Colours(index, setting, value)), index, "", 4);
                break;
        }
        if (setting.Description == "" || content == null) return;
        // Under its row, like the game's notes; the details show it too.
        var description = Dimmed(Text(setting.Description, "body"));
        description?.SetAutoWrapText(true);
        AddPadded(description, new FMargin { Left = 24, Top = 6, Right = 24, Bottom = 6 });
    }

    /// <summary>
    /// A setting as one of the game's settings rows, with its description under it. False for kinds the game has no row
    /// for (text inputs, colours, widgets, text), or in the plain look: the page makes those itself.
    /// </summary>
    bool AddGameSetting(string folder, int index, SettingEntry setting, string value)
    {
        if (manager == null || look == null || plain) return false;
        GameRow? row = null;
        float top = 4;
        switch (setting.Type)
        {
            case SettingKind.Heading:
                row = Game(GameRow.Header, index, "", setting.Label);
                top = 24;
                break;
            case SettingKind.Toggle:
                row = Game(GameRow.Toggle, index, "toggle", setting.Label);
                row?.SetToggle(value == "true");
                break;
            case SettingKind.Slider:
                row = Game(GameRow.Slider, index, "", setting.Label);
                row?.SetSlider(setting.Min, setting.Max, setting.Step, UKismetStringLibrary.Conv_StringToDouble(value), setting.Percentage);
                break;
            case SettingKind.Select:
                // A button row showing the chosen option, which clicking moves on: the game's dropdown row crashes the
                // game without a game setting behind it.
                row = Game(GameRow.Button, index, "next", setting.Label);
                row?.SetButton(ChoiceText(folder, setting, value));
                break;
            case SettingKind.UrlButton:
            case SettingKind.EventButton:
                row = Game(GameRow.Button, index, setting.Type == SettingKind.UrlButton ? "url" : "event", setting.Label);
                row?.SetButton(setting.ButtonText != "" ? setting.ButtonText : (setting.Type == SettingKind.UrlButton ? "Open" : setting.Label));
                break;
            case SettingKind.Keybind:
                row = Game(GameRow.Keys, index, "", setting.Label);
                manager.GetKeybind(folder, setting.Id, out var key, out var secondary);
                row?.SetKeys(key, secondary);
                break;
            default:
                return false;
        }
        if (row == null) return false;
        Add(row, top);
        if (setting.Description != "" && content != null && setting.Type != SettingKind.Heading)
        {
            var description = Wrapped(setting.Description);
            AddPadded(description, new FMargin { Left = 24, Top = 8, Right = 24, Bottom = 4 });
        }
        return true;
    }

    static string Choice(SettingEntry setting, string value)
    {
        int option = UKismetStringLibrary.Conv_StringToInt(value);
        return option >= 0 && option < setting.Options.Count ? setting.Options[option] : value;
    }

    /// <summary>
    /// The loader's Open To setting: its options are the mods installed, saved by folder (a mod's place in the list
    /// changes). "" (or its default, 0) is the list.
    /// </summary>
    static bool IsOpenTo(string folder, SettingEntry setting) => folder == Unreal.ModName && setting.Id == ModManager.OpenToSetting;

    /// <summary>A Select's value as its button shows it.</summary>
    string ChoiceText(string folder, SettingEntry setting, string value)
    {
        if (manager == null || !IsOpenTo(folder, setting)) return Choice(setting, value);
        if (value == Unreal.ModName) return ModInfos.Name(manager.InfoOf(value), value);
        return manager.Folders.Contains(value) ? ModInfos.Name(manager.InfoOf(value), value) : setting.Options.Count > 0 ? setting.Options[0] : "Mods List";
    }

    /// <summary>
    /// The value clicking a Select moves on to: its next option shown (options can show only while other settings have
    /// some values), after the last the first. Open To moves through the list, the loader, then the mods.
    /// </summary>
    string NextChoice(string folder, SettingEntry setting, string value)
    {
        if (manager == null) return value;
        if (IsOpenTo(folder, setting))
        {
            if (value == "" || value == "0" || (!manager.Folders.Contains(value) && value != Unreal.ModName)) return Unreal.ModName;
            if (value == Unreal.ModName) return manager.Folders.Count > 0 ? manager.Folders[0] : "";
            int at = manager.Folders.IndexOf(value);
            return at + 1 < manager.Folders.Count ? manager.Folders[at + 1] : "";
        }
        int count = setting.Options.Count;
        int current = UKismetStringLibrary.Conv_StringToInt(value);
        if (current < 0 || current >= count) current = -1;
        for (int step = 1; step <= count; step++)
        {
            int option = (current + step) % count;
            if (manager.OptionShown(folder, setting, option)) return option.ToString();
        }
        return value;
    }

    /// <summary>A control at a fixed width, for the right of a row.</summary>
    UWidget? Fixed(UWidget? control)
    {
        var box = UGameplayStatics.SpawnObject(Unreal.ClassOf<USizeBox>(), tree) as USizeBox;
        if (box == null || control == null) return control;
        box.SetWidthOverride(ControlWidth);
        box.AddChild(control);
        return box;
    }

    static string SliderText(SettingEntry setting, double value)
    {
        if (setting.Percentage) return $"{UKismetMathLibrary.Round64(value * 100)}%";
        return $"{value:0.##}";
    }

    void AddSlider(int index, SettingEntry setting, double value)
    {
        if (look == null || tree == null) return;
        var slider = UGameplayStatics.SpawnObject(Unreal.ClassOf<PageSlider>(), tree) as PageSlider;
        var right = Ui.Row(tree);
        var text = Text(SliderText(setting, value), "value");
        if (slider == null || right == null || text == null) return;
        look.StyleSlider(slider);
        slider.SetMinValue((float)setting.Min);
        slider.SetMaxValue((float)setting.Max);
        slider.SetStepSize(setting.Step > 0 ? (float)setting.Step : 0);
        slider.SetValue((float)value);
        // After the value is set: setting it isn't the player moving it.
        slider.Setup(this, index);
        sliderTexts.Add(index, text);
        right.AddChildToHorizontalBox(text)?.SetVerticalAlignment(EVerticalAlignment.VAlign_Center);
        var box = UGameplayStatics.SpawnObject(Unreal.ClassOf<USizeBox>(), tree) as USizeBox;
        if (box != null)
        {
            box.SetWidthOverride(ControlWidth - 80);
            box.AddChild(slider);
            var slot = right.AddChildToHorizontalBox(box);
            slot?.SetPadding(new FMargin { Left = 16 });
            slot?.SetVerticalAlignment(EVerticalAlignment.VAlign_Center);
        }
        AddRow(setting.Label, right, index, "", 4);
    }

    UWidget? Keys(string folder, int index, SettingEntry setting)
    {
        if (manager == null || tree == null) return null;
        manager.GetKeybind(folder, setting.Id, out var key, out var secondary);
        var row = Ui.Row(tree);
        if (row == null) return null;
        var box = look != null ? look.Box() : Look.Button(false, false);
        var first = row.AddChildToHorizontalBox(Look.KeySelector(tree, this, index, false, key, box));
        first?.SetSize(new FSlateChildSize { Value = 1, SizeRule = ESlateSizeRule.Fill });
        first?.SetPadding(new FMargin { Right = 6 });
        row.AddChildToHorizontalBox(Look.KeySelector(tree, this, index, true, secondary, box))?.SetSize(new FSlateChildSize { Value = 1, SizeRule = ESlateSizeRule.Fill });
        return row;
    }

    UWidget? Colours(int index, SettingEntry setting, string value)
    {
        if (tree == null) return null;
        var column = Ui.Column(tree);
        var swatches = UGameplayStatics.SpawnObject(Unreal.ClassOf<UWrapBox>(), tree) as UWrapBox;
        if (column == null || swatches == null) return null;
        var options = setting.Options.Count > 0 ? setting.Options : Look.Palette();
        foreach (var hex in options)
        {
            var swatch = Look.Swatch(tree, this, index, hex, UKismetStringLibrary.ToUpper(hex) == UKismetStringLibrary.ToUpper(value));
            if (swatch != null) swatches.AddChildToWrapBox(swatch)?.SetPadding(new FMargin { Right = 4, Bottom = 4 });
        }
        column.AddChildToVerticalBox(swatches);
        if (setting.HexInput) column.AddChildToVerticalBox(Look.TextBox(tree, this, index, true, value, "#RRGGBB"))?.SetPadding(new FMargin { Top = 4 });
        return column;
    }

    void AddWidgetSetting(string folder, SettingEntry setting)
    {
        if (manager == null || setting.WidgetClass == null) return;
        // Made again every time the page is: it gets OnWidgetAdded and the saved settings.
        var widget = Ui.Create(this, setting.WidgetClass);
        if (widget == null) return;
        settingWidgets.Add(widget);
        Add(widget, 10);
        manager.SendSaved(folder, widget);
    }

    /// <summary>A row or button was clicked: index is the setting (-1 for the page's own). Done on the next Update.</summary>
    public void Clicked(int index, string action) => Queue(index, action, "", new FKey(), false);

    void Act(int index, string action)
    {
        if (manager == null) return;
        var folder = SelectedFolder();
        UKismetStringLibrary.Split(action, ":", out var verb, out var argument, ESearchCase.CaseSensitive, ESearchDir.FromStart);
        if (verb == "") verb = action;
        if (index < 0)
        {
            ActOnPage(verb, argument);
            return;
        }
        var info = manager.InfoOf(folder);
        if (info == null || index >= info.Settings.Count) return;
        var setting = ModInfos.Setting(info, index);
        manager.GetValue(folder, setting.Id, out var value);
        switch (verb)
        {
            case "toggle":
                var on = value != "true";
                var toggle = RowFor(index, "toggle");
                inPlace = toggle != null;
                manager.SetValue(folder, setting.Id, on ? "true" : "false");
                inPlace = false;
                toggle?.SetToggle(on, true);
                break;
            case "next":
                var next = NextChoice(folder, setting, value);
                if (next == value) break;
                var choice = RowFor(index, "next");
                inPlace = choice != null;
                manager.SetValue(folder, setting.Id, next);
                inPlace = false;
                choice?.SetButton(ChoiceText(folder, setting, next));
                break;
            case "url":
                UKismetSystemLibrary.LaunchURL(setting.Url);
                break;
            case "event":
                manager.PressButton(folder, setting.Id);
                break;
            case "colour":
                manager.SetValue(folder, setting.Id, UKismetStringLibrary.ToUpper(argument));
                break;
        }
    }

    void ActOnPage(string verb, string argument)
    {
        if (manager == null) return;
        var folder = SelectedFolder();
        switch (verb)
        {
            case "select":
                selected = UKismetStringLibrary.Conv_StringToInt(argument);
                focusWanted = "first";
                refreshWanted = true;
                return;
            case "list":
                focusWanted = $"-1/select:{selected}";
                selected = ListPage;
                refreshWanted = true;
                return;
            case "website":
                var info = manager.InfoOf(folder);
                if (info != null) UKismetSystemLibrary.LaunchURL(info.AuthorUrl);
                return;
            case "nexus":
                var nexus = manager.InfoOf(folder);
                if (nexus != null && nexus.NexusModsId > 0) UKismetSystemLibrary.LaunchURL(ModManager.NexusPage + nexus.NexusModsId);
                return;
            case "retryPlain":
                manager.RetryPlainPage();
                manager.Note("The game's look will be retried the next time you open the Mods page.");
                refreshWanted = true;
                return;
            case "reset":
                // The Reset row asks first; a page drawn without it resets at once.
                if (!resetArmed && RowFor(-1, "reset") != null)
                {
                    AskReset();
                    return;
                }
                resetArmed = false;
                manager.ResetSettings(folder);
                return;
            case "onoff":
                if (selected < 0) return;
                manager.SetOn(selected, !manager.IsOn(selected));
                var enabled = RowFor(-1, "onoff");
                if (enabled == null)
                {
                    refreshWanted = true;
                    return;
                }
                enabled.SetToggle(manager.IsOn(selected), true);
                stateLine?.SetText(StateLine());
                return;
            case "up":
            case "down":
                if (selected < 0) return;
                int other = selected + (verb == "up" ? -1 : 1);
                if (other < 0 || other >= manager.Mods.Count) return;
                manager.Move(selected, verb == "up" ? -1 : 1);
                selected = other;
                focusWanted = $"-1/{verb}";
                refreshWanted = true;
                return;
        }
    }

    /// <summary>A slider moved: done on the next Update (only the last move counts).</summary>
    public void SliderMoved(int index, float position)
    {
        sliderMoved = true;
        movedSlider = index;
        movedTo = position;
    }

    /// <summary>Saves a slider's value (on the setting's step) and shows it, without making the page again.</summary>
    void SliderMovedNow(int index, float position)
    {
        if (manager == null) return;
        var folder = SelectedFolder();
        var info = manager.InfoOf(folder);
        if (info == null || index < 0 || index >= info.Settings.Count) return;
        var setting = ModInfos.Setting(info, index);
        double value = position;
        if (setting.Step > 0) value = setting.Min + UKismetMathLibrary.Round64((value - setting.Min) / setting.Step) * setting.Step;
        value = UKismetMathLibrary.FClamp(value, setting.Min, setting.Max);
        dragging = true;
        manager.SetValue(folder, setting.Id, ModInfos.Number(value));
        dragging = false;
        if (sliderTexts.TryGetValue(index, out var text)) text.SetText(SliderText(setting, value));
    }

    /// <summary>A key was picked for a keybind setting: done on the next Update.</summary>
    public void KeyPicked(int index, bool secondary, FKey key) => Queue(index, "key", "", key, secondary);

    void KeyPickedNow(int index, bool secondary, FKey key)
    {
        if (manager == null) return;
        var folder = SelectedFolder();
        var info = manager.InfoOf(folder);
        if (info == null || index < 0 || index >= info.Settings.Count) return;
        var id = info.Settings[index].Id;
        manager.GetKeybind(folder, id, out var first, out var second);
        if (secondary) second = key;
        else first = key;
        var keys = RowFor(index, "");
        inPlace = keys != null;
        manager.SetKeybind(folder, id, first, second);
        inPlace = false;
        keys?.SetKeys(first, second);
        KeyCaptureEnded();
    }

    /// <summary>Text was entered in a text input (or a colour's hex box): done on the next Update.</summary>
    public void TextEntered(int index, bool hex, string text) => Queue(index, hex ? "hex" : "text", text, new FKey(), false);

    void TextEnteredNow(int index, bool hex, string text)
    {
        if (manager == null) return;
        var folder = SelectedFolder();
        var info = manager.InfoOf(folder);
        if (info == null || index < 0 || index >= info.Settings.Count) return;
        var value = text;
        if (hex)
        {
            value = UKismetStringLibrary.ToUpper(UKismetStringLibrary.Trim(text));
            if (!UKismetStringLibrary.StartsWith(value, "#", ESearchCase.CaseSensitive)) value = "#" + value;
            if (UKismetStringLibrary.Len(value) != 7) return;
        }
        manager.SetValue(folder, info.Settings[index].Id, value);
    }
}

/// <summary>A button of the Mods page: tells the page which setting (or -1) and what to do.</summary>
public class PageButton : UButton
{
    ModsPage? page;
    public int Index;
    public string Action;

    public void Setup(ModsPage owner, int index, string what)
    {
        page = owner;
        Index = index;
        Action = what;
        OnClicked += Clicked;
        OnHovered += Hovered;
    }

    void Clicked()
    {
        // A row without an action only shows its details.
        if (Action == "") return;
        Sounds.Click(this);
        page?.Clicked(Index, Action);
    }

    void Hovered() => page?.Hovered(Index, Action);
}

/// <summary>A slider setting's slider, in the game's slider style.</summary>
public class PageSlider : USlider
{
    ModsPage? page;
    int setting;

    public void Setup(ModsPage owner, int index)
    {
        page = owner;
        setting = index;
        OnValueChanged += Moved;
    }

    void Moved(float value) => page?.SliderMoved(setting, value);
}

/// <summary>A keybind setting's key: click it, then press the key.</summary>
public class PageKey : UInputKeySelector
{
    ModsPage? page;
    int setting;
    bool secondary;

    public void Setup(ModsPage owner, int index, bool isSecondary)
    {
        page = owner;
        setting = index;
        secondary = isSecondary;
        OnKeySelected_2 += Picked;
    }

    void Picked(FInputChord chord) => page?.KeyPicked(setting, secondary, chord.Key);
}

/// <summary>A text input setting's box (or a colour's hex box): saved when the text is committed.</summary>
public class PageText : UEditableTextBox
{
    ModsPage? page;
    int setting;
    bool hex;

    public void Setup(ModsPage owner, int index, bool isHex)
    {
        page = owner;
        setting = index;
        hex = isHex;
        OnTextCommitted += Committed;
    }

    void Committed(FText text, ETextCommit method) => page?.TextEntered(setting, hex, text.ToString());
}
