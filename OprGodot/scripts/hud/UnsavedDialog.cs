using Godot;

namespace OprGodot.Hud;

/// <summary>
/// "Unsaved changes - Save / Discard / Stay" (Kai, 2026-11-28, decision 6: "B steps back one level; on a screen with
/// unsaved changes it asks Save / Discard / Stay. Nothing is ever lost without asking."). One dialog for every screen
/// that edits something (Army Forge, Map Maker, Hero Builder, Terrain Workshop, a campaign's recruit cart), so it looks
/// and works the same everywhere: on a controller the highlight starts on Save, the d-pad moves, A picks, B = Stay.
/// </summary>
public static class UnsavedDialog
{
    /// <summary>Node names of the three buttons (the test driver presses them).</summary>
    public const string SaveName = "UnsavedSave", DiscardName = "UnsavedDiscard", StayName = "UnsavedStay";

    /// <summary>Asks, over <paramref name="parent"/>. <paramref name="what"/> is what has the changes ("This army list").
    /// <paramref name="save"/> saves and carries on (it may open its own naming box); <paramref name="discard"/> drops the
    /// changes and carries on; Stay (or B / Esc / the window's X) does nothing. Null <paramref name="save"/> = no Save
    /// button (nothing to save to, only keep or drop).</summary>
    public static ConfirmationDialog Ask(Node parent, string what, Action? save, Action discard, string? saveLabel = null, string? discardLabel = null)
    {
        var d = new ConfirmationDialog
        {
            Name = "UnsavedChanges",
            Title = "Unsaved changes",
            DialogText = $"{what} has changes that aren't saved.\nSave them, discard them, or stay here?",
            OkButtonText = saveLabel ?? "Save",
            CancelButtonText = "Stay",
            Exclusive = true,
        };
        Button ok = d.GetOkButton();
        ok.Name = SaveName;
        ok.TooltipText = "Save the changes, then go on.";
        ok.SetMeta("pad_first", true);
        Button stay = d.GetCancelButton();
        stay.Name = StayName;
        stay.TooltipText = "Stay here and keep editing (B does the same).";
        Button discardButton = d.AddButton(discardLabel ?? "Discard", true, "discard");
        discardButton.Name = DiscardName;
        discardButton.TooltipText = "Throw the changes away and go on. They can't be got back.";
        if (save == null) ok.Visible = false;
        bool done = false;
        void Close() { done = true; d.Hide(); d.QueueFree(); }
        d.Confirmed += () => { if (done) return; Close(); save?.Invoke(); };
        d.CustomAction += a => { if (done || a != "discard") return; Close(); discard(); };
        d.Canceled += () => { if (!done) Close(); };
        parent.AddChild(d);
        d.PopupCentered();
        // The keyboard / pad highlight goes on Save (or Discard when there's nothing to save to).
        (save != null ? ok : discardButton).CallDeferred(Control.MethodName.GrabFocus);
        return d;
    }
}
