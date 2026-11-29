using FdgRaylib.Controller;
using Godot;

namespace OprGodot.Pads;

/// <summary>
/// Kai, 2026-11-29: "when the game detects keyboard input, show keyboard inputs as the tooltips. When it detects controller
/// input, show the controller inputs ... update quickly and seamlessly" and "nowhere does it say 'press X to confirm'".
///
/// <para>Every instruction in the game is written once, for the keyboard and mouse. While the controller is the thing in
/// use (<see cref="PadDriver.Active"/>), this swaps the words on screen for the controller's buttons
/// (<see cref="PromptWords.ForPad"/>: "Space to confirm" -> "X to confirm", "Confirm (Space)" -> "Confirm (X)",
/// "right-click" -> "B"...), and the hotkey letters in button corners for the pad button that does the same; the moment the
/// mouse or keyboard is touched again it puts the keyboard words back. Labels, buttons and dialog text are re-checked four
/// times a second and at once on a switch, so text a screen rewrites (the battle prompt) follows too; hover texts are
/// swapped as they open (<see cref="Hud.TextWrap"/>).</para>
/// </summary>
public partial class InputPrompts : Node
{
    private const string KbText = "kb_text", Shown = "kb_shown", HotKey = "hotkey";
    private bool _wasPad;
    private double _next;

    /// <summary>True while the controller's words are showing.</summary>
    public static bool PadWords => PadDriver.Active && Pad.Prefs.Enabled;

    public override void _Ready() => ProcessMode = ProcessModeEnum.Always;

    /// <summary>The button names as the instructions should say them (from Pad.cs, in this pad's own words).</summary>
    public static PadNames Names()
    {
        string N(string id) => Pad.All.FirstOrDefault(b => b.Id == id) is { } b ? Short(b) : id;
        return new PadNames(N("bat.confirm"), N("ptr.right"), N("ptr.click"), N("bat.next"), N("ptr.esc"), N("bat.wheel"), N("bat.box"));
    }

    /// <summary>A button (or chord) in a few letters: "X", "LB", "R3", "View + Y", "Square".</summary>
    public static string Short(PadBinding b) => b.With is { } w ? $"{Short(w)}+{Short(b.Button)}" : Short(b.Button);

    public static string Short(PadButton b) => b switch
    {
        PadButton.LStick => "L3",
        PadButton.RStick => "R3",
        _ => Pad.Name(b),
    };

    /// <summary>Text as it should read right now (keyboard words, or the controller's while it is in use).</summary>
    public static string Say(string text) => PadWords ? PromptWords.ForPad(text, Names()) : text;

    /// <summary>Marks a button-corner hotkey ("T", "1", "Esc") so it shows the pad button for the same key while the pad is in use.</summary>
    public static void MarkHotkey(Label label, string key) => label.SetMeta(HotKey, key);

    public override void _Process(double delta)
    {
        bool pad = PadWords;
        _next -= delta;
        if (pad == _wasPad && _next > 0) return;
        bool switched = pad != _wasPad;
        _wasPad = pad;
        _next = 0.25;
        // Nothing has been swapped yet and the keyboard is in use: nothing to do (most of the time).
        if (!pad && !switched && !_any) return;
        PadNames names = Names();
        foreach (Node n in GetTree().Root.GetChildren()) Walk(n, pad, names);
    }

    private bool _any;

    private void Walk(Node n, bool pad, PadNames names)
    {
        switch (n)
        {
            case Node3D:
            case SubViewport:
                return;
            case CanvasItem { Visible: false }:
                return;
            case Label l:
                if (l.HasMeta(HotKey)) l.Text = pad ? PadKey(l.GetMeta(HotKey).AsString()) : l.GetMeta(HotKey).AsString();
                else l.Text = Swap(l, l.Text, pad, names);
                break;
            case Button b when !string.IsNullOrEmpty(b.Text):
                b.Text = Swap(b, b.Text, pad, names);
                break;
            case AcceptDialog d when d.Visible && !string.IsNullOrEmpty(d.DialogText):
                d.DialogText = Swap(d, d.DialogText, pad, names);
                break;
        }
        foreach (Node c in n.GetChildren()) Walk(c, pad, names);
    }

    /// <summary>The text to show on <paramref name="o"/>: remembers the keyboard words (also when a screen rewrote them since),
    /// shows the pad's while the pad is in use.</summary>
    private string Swap(GodotObject o, string now, bool pad, PadNames names)
    {
        string kb = o.HasMeta(KbText) && o.HasMeta(Shown) && o.GetMeta(Shown).AsString() == now ? o.GetMeta(KbText).AsString() : now;
        string want = pad ? PromptWords.ForPad(kb, names) : kb;
        if (want == kb && !o.HasMeta(KbText)) return now; // no keyboard words in it: leave it untouched
        o.SetMeta(KbText, kb);
        o.SetMeta(Shown, want);
        _any = true;
        return want;
    }

    /// <summary>The pad button for a keyboard hotkey shown in a button's corner (the binding that presses that key), or
    /// nothing when the pad has none (the action grid's 1-4: the action wheel does those).</summary>
    private static string PadKey(string key)
    {
        if (key.Equals("Esc", StringComparison.OrdinalIgnoreCase)) key = "Escape";
        if (!Enum.TryParse(key, true, out Key k)) return "";
        return Pad.All.FirstOrDefault(b => b.Act == PadDo.Key && b.Key == k) is { } bind ? Short(bind) : "";
    }
}
