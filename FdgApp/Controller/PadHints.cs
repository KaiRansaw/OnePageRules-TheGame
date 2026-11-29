namespace FdgRaylib.Controller;

/// <summary>What the player is doing right now, as far as the controller's hint strip cares.</summary>
public enum PadMoment
{
    /// <summary>A menu screen.</summary>
    Menu,
    /// <summary>A dialog / popup window is open in front.</summary>
    Dialog,
    /// <summary>A battle with nothing asked of you (bots acting, between turns).</summary>
    BattleWait,
    /// <summary>Your turn, no unit picked yet.</summary>
    Activate,
    /// <summary>Your turn, a unit picked: its actions are on the wheel.</summary>
    ActivatePicked,
    /// <summary>The unit's action menu is open (after a move: Shoot / Charge / End).</summary>
    Action,
    /// <summary>Moving a unit (the ghost follows the pointer).</summary>
    Move,
    /// <summary>Picking a shooting target.</summary>
    Shoot,
    /// <summary>Deploying a unit that isn't down yet.</summary>
    Deploy,
    /// <summary>Deploying: the unit is down, waiting to be adjusted and confirmed.</summary>
    DeployPlaced,
    /// <summary>Any other battle choice (a list, yes / no, wounds...).</summary>
    BattleOther,
    /// <summary>The action wheel is open.</summary>
    Wheel,
}

/// <summary>The moment plus the few facts that change which buttons do something.</summary>
/// <param name="CanConfirm">Something is waiting for X / Space (a placed move, a picked target).</param>
/// <param name="CanBack">B steps back from here.</param>
/// <param name="HasTabs">The screen has tabs (LB / RB).</param>
/// <param name="InList">The pointer / highlight is in a list long enough to page (LT / RT).</param>
public readonly record struct PadHintContext(PadMoment Moment, bool Pointer = true, bool CanConfirm = false, bool CanBack = true,
    bool HasTabs = false, bool InList = false);

/// <summary>
/// The controller's hint strip (Kai, 2026-11-28, decision 10: "only what works right now - 3 to 5 hints for this screen
/// and this moment, e.g. 'RT Actions  A Select  B Back', changing with context"). Which hints, as Pad.cs binding ids
/// (so a remapped button shows its new picture) and plain words. Tested in FdgRaylib.Tests PadHintsTests.
/// </summary>
public static class PadHints
{
    public const int Most = 5;

    public static IReadOnlyList<(string Id, string Text)> For(PadHintContext c)
    {
        var h = new List<(string, string)>();
        string click = c.Pointer ? "ptr.click" : "menu.press";
        string back = c.Pointer ? "ptr.right" : "menu.back";
        switch (c.Moment)
        {
            case PadMoment.Wheel:
                h.Add(("menu.move", "Point at an action"));
                h.Add(("bat.wheel", "Let go: pick"));
                h.Add(("menu.back", "Cancel"));
                break;
            case PadMoment.Dialog:
                h.Add((click, "Select"));
                h.Add(("menu.back", "Close / stay"));
                h.Add(c.Pointer ? ("ptr.menus", "Highlight") : ("menu.move", "Move"));
                break;
            case PadMoment.Menu:
                h.Add((click, "Select"));
                h.Add(("menu.back", "Back"));
                if (c.InList) h.Add((c.Pointer ? "ptr.paged" : "menu.paged", "Page"));
                if (c.HasTabs) h.Add(("menu.tabr", "Tabs"));
                if (!c.Pointer) h.Add(("menu.info", "Hold: info"));
                h.Add((c.Pointer ? "ptr.menus" : "menu.pointer", c.Pointer ? "Highlight" : "Pointer"));
                break;
            case PadMoment.BattleWait:
                h.Add(("bat.zoom", "Hold: zoom + move camera"));
                h.Add(("bat.report", "Report"));
                h.Add(("ptr.esc", "Menu"));
                break;
            case PadMoment.Activate:
                h.Add((click, "Pick a unit"));
                h.Add(("bat.next", "Next ready unit"));
                h.Add(("bat.zoom", "Hold: zoom + pan"));
                h.Add(("ptr.esc", "Menu"));
                break;
            case PadMoment.ActivatePicked:
            case PadMoment.Action:
                h.Add(("bat.wheel", "Hold: actions"));
                h.Add((click, c.Moment == PadMoment.Action ? "Select" : "Pick another"));
                if (c.CanBack) h.Add((back, c.Moment == PadMoment.Action ? "Back" : "Drop pick"));
                h.Add(("bat.next", "Next unit"));
                break;
            case PadMoment.Move:
                h.Add((click, "Place / turn point"));
                if (c.CanConfirm) h.Add(("bat.confirm", "Confirm move"));
                if (c.CanBack) h.Add((back, "Step back"));
                h.Add(("bat.zoom", "Hold: zoom + pan"));
                if (!c.CanConfirm || !c.CanBack) h.Add(("ptr.esc", "Menu"));
                break;
            case PadMoment.Shoot:
                h.Add(("bat.tnext", "Next target"));
                h.Add((click, "Pick target"));
                if (c.CanConfirm) h.Add(("bat.confirm", "Fire"));
                if (c.CanBack) h.Add((back, "Back"));
                if (!c.CanConfirm || !c.CanBack) h.Add(("bat.zoom", "Hold: zoom + pan"));
                break;
            case PadMoment.Deploy:
                h.Add(("bat.autoplace", "Auto-place"));
                h.Add((click, "Place here"));
                h.Add(("bat.next", "Other unit"));
                h.Add(("bat.zoom", "Hold: zoom + pan"));
                break;
            case PadMoment.DeployPlaced:
                h.Add(("bat.confirm", "Confirm"));
                h.Add((click, "Drag a model"));
                h.Add((back, "Pick it up"));
                break;
            default:
                h.Add((click, "Select"));
                if (c.CanConfirm) h.Add(("bat.confirm", "Confirm"));
                if (c.CanBack) h.Add((back, "Back"));
                h.Add(("ptr.esc", "Menu"));
                if (!c.CanConfirm || !c.CanBack) h.Add(("bat.zoom", "Hold: zoom + pan"));
                break;
        }
        return h.Take(Most).ToList();
    }
}
