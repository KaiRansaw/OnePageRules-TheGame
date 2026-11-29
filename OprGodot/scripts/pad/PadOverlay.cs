using Godot;
using OprGodot.Hud;

namespace OprGodot.Pads;

/// <summary>
/// What the controller puts on screen, over everything: the menu highlight's outline (every kind of control, not only
/// the buttons that draw their own), the pointer ring, the Y-held info box, a short toast, and the strip of button
/// hints along the bottom. Plain drawing - the decision is what shows, not how it looks.
/// </summary>
public partial class PadOverlay : Control
{
    private static PadDriver _pad => PadDriver.I!;
    private readonly PanelContainer _info, _toast;
    private readonly Label _infoText, _toastText;
    private double _toastLeft;

    public PadOverlay()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsPreset(LayoutPreset.FullRect);
        (_info, _infoText) = Box(HudKit.Lime, 520);
        (_toast, _toastText) = Box(HudKit.Teal, 760);
    }

    private (PanelContainer, Label) Box(Color edge, float width)
    {
        var text = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(width, 0), MouseFilter = MouseFilterEnum.Ignore };
        text.AddThemeFontSizeOverride("font_size", 17);
        var box = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore, Visible = false };
        box.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.02f, 0.03f, 0.04f, 0.94f), BorderColor = edge,
            BorderWidthLeft = 2, BorderWidthTop = 2, BorderWidthRight = 2, BorderWidthBottom = 2,
            ContentMarginLeft = 14, ContentMarginRight = 14, ContentMarginTop = 10, ContentMarginBottom = 10,
        });
        box.AddChild(text);
        AddChild(box);
        return (box, text);
    }

    public void Toast(string text)
    {
        _toastText.Text = text;
        _toast.ResetSize();
        _toast.Visible = true;
        _toastLeft = 3.0;
    }

    public override void _Process(double delta)
    {
        if (_toastLeft > 0)
        {
            _toastLeft -= delta;
            if (_toastLeft <= 0) _toast.Visible = false;
            Vector2 size = GetViewportRect().Size;
            _toast.Position = new Vector2((size.X - _toast.Size.X) / 2, 70);
        }
        bool menus = PadDriver.Active && !_pad.PointerMode;
        // A new highlight is scrolled into view in every list it sits in (Godot's ScrollContainers don't follow focus
        // unless told; the pad's own moves skipped rows below the fold). Only on a change, so the right stick can still
        // scroll a list away from the highlight to read it.
        Control? focus = menus ? _pad.Focused() : null;
        if (focus != _lastFocus)
        {
            _lastFocus = focus;
            if (focus != null && focus.IsVisibleInTree()) ScrollIntoView(focus);
        }
        UpdateWindowMark(menus, focus);
        string? tip = menus && _pad.InfoHeld ? _pad.FocusedInfo(out Rect2 at) : null;
        _info.Visible = tip != null;
        if (tip != null)
        {
            _infoText.Text = tip;
            _info.ResetSize();
            Rect2 r = _pad.FocusedInfo(out at) != null ? at : default;
            Vector2 size = GetViewportRect().Size;
            float y = r.End.Y + 10 + _info.Size.Y < size.Y - 60 ? r.End.Y + 10 : r.Position.Y - _info.Size.Y - 10;
            _info.Position = new Vector2(Math.Clamp(r.Position.X, 10, size.X - _info.Size.X - 10), Math.Max(10, y));
        }
        QueueRedraw();
    }

    private Control? _lastFocus;

    private bool _tabs;
    private double _tabsAge = 99;

    /// <summary>The screen in front has tabs (LB / RB) - looked up twice a second.</summary>
    private bool HasTabs()
    {
        _tabsAge += GetProcessDeltaTime();
        if (_tabsAge < 0.5) return _tabs;
        _tabsAge = 0;
        static bool Any(Node n)
        {
            foreach (Node c in n.GetChildren())
                if (c is TabContainer { Visible: true } t && t.GetTabCount() > 1 && t.IsVisibleInTree() || Any(c)) return true;
            return false;
        }
        _tabs = App.I.TopScreen is { } top && Any(top);
        return _tabs;
    }

    private WindowMark? _mark;

    /// <summary>Dialogs (embedded windows) are drawn above every layer of the main screen, so the highlight and pointer
    /// drawn here would sit hidden under them (lane 7: the highlight vanished on the unsaved-changes dialog's buttons).
    /// While a dialog is open, a small mark inside it draws them there instead.</summary>
    private void UpdateWindowMark(bool menus, Control? focus)
    {
        Window? w = PadDriver.Active && Pad.Prefs.Enabled ? _pad.OpenWindows().FirstOrDefault(x => x.IsEmbedded() && x is not PopupMenu && (x is AcceptDialog || x.Exclusive || x.GetChildCount() > 1)) : null;
        if (w == null)
        {
            if (_mark != null && IsInstanceValid(_mark)) _mark.QueueFree();
            _mark = null;
            return;
        }
        if (_mark == null || !IsInstanceValid(_mark) || _mark.GetParent() != w)
        {
            if (_mark != null && IsInstanceValid(_mark)) _mark.QueueFree();
            _mark = new WindowMark();
            w.AddChild(_mark, false, InternalMode.Back);
        }
        Vector2 off = WindowOffset(_mark);
        _mark.Highlight = menus && focus != null && w.IsAncestorOf(focus) && focus is not (Tree or ItemList) && OnScreen(focus) is { } r
            ? new Rect2(r.Position - off, r.Size) : null;
        _mark.Pointer = _pad.PointerMode && new Rect2(off, w.Size).HasPoint(_pad.Pointer) ? _pad.Pointer - off : null;
        _mark.QueueRedraw();
    }

    /// <summary>True when the highlight / pointer is drawn inside a dialog this frame (not on the main screen).</summary>
    private bool InWindow(bool pointer) => _mark != null && IsInstanceValid(_mark) && (pointer ? _mark.Pointer != null : _mark.Highlight != null);

    /// <summary>Scrolls every list round <paramref name="c"/> so it shows (innermost list first).</summary>
    public static void ScrollIntoView(Control c)
    {
        for (Node? n = c.GetParent(); n != null; n = n.GetParent())
            if (n is ScrollContainer sc && sc.IsVisibleInTree()) sc.EnsureControlVisible(c);
    }

    /// <summary>The part of <paramref name="c"/> that is actually on screen: its rect cut down by every scrolling or
    /// clipping panel it sits in, and by the window. Null when none of it shows.</summary>
    public static Rect2? OnScreen(Control c)
    {
        Rect2 r = c.GetGlobalRect();
        for (Node? n = c.GetParent(); n != null; n = n.GetParent())
        {
            if (n is Control k && (k is ScrollContainer || k.ClipContents))
            {
                Rect2 clip = k.GetGlobalRect();
                if (!clip.Intersects(r)) return null;
                r = r.Intersection(clip);
            }
            if (n is Window) break;
        }
        Rect2 view = c.GetViewportRect();
        if (!view.Intersects(r)) return null;
        r = r.Intersection(view);
        if (r.Size.X < 2 || r.Size.Y < 2) return null;
        // In a dialog (an embedded window) the rect so far is the window's own; the highlight and pointer live on the
        // main screen, so move it to where the window sits (lane 7: the highlight floated off a dialog's buttons).
        return new Rect2(r.Position + WindowOffset(c), r.Size);
    }

    /// <summary>Where the dialog (embedded window) a control is in sits on the main screen - zero on the screen itself.</summary>
    public static Vector2 WindowOffset(Node c)
    {
        Vector2 off = Vector2.Zero;
        for (Viewport? vp = c.GetViewport(); vp is Window w && w.IsEmbedded(); vp = w.GetParent()?.GetViewport())
            off += w.Position;
        return off;
    }

    /// <summary>A control's rect on the main screen (its own rect moved out of any dialog it is in).</summary>
    public static Rect2 RootRect(Control c)
    {
        Rect2 r = c.GetGlobalRect();
        return new Rect2(r.Position + WindowOffset(c), r.Size);
    }

    public override void _Draw()
    {
        if (!PadDriver.Active || !Pad.Prefs.Enabled) return;
        if (_pad.PointerMode) { if (!InWindow(true) && !_pad.WheelOpen) DrawPointer(_pad.Pointer); }
        else if (InWindow(false)) { }
        // A list or table shows the highlight on its picked row - no glow round the whole box (Kai, 2026-11-24).
        else if (_pad.Focused() is { } f && f.IsVisibleInTree() && f is not (Tree or ItemList))
        {
            // Kai, 2026-11-25: in a battle the panel the highlight is in glows, so LB / RB show where you are.
            if (_pad.ActivePanelRect() is { } panel)
            {
                Rect2 p = panel.Grow(2);
                for (int i = 1; i <= 6; i++) DrawRect(p.Grow(i * 2), HudKit.Lime with { A = 0.16f / i }, false, 2f);
                DrawRect(p, HudKit.Lime with { A = 0.85f }, false, 2f);
            }
            // Kai, 2026-11-28 (screenshot: a lime box floating above the Army Forge upgrade list): the highlight was drawn
            // at the control's full rect even when that control was scrolled out of its list, so it floated over
            // whatever sat there. Now it is clipped to every scrolling / clipping panel round it, and not drawn at all
            // when nothing of the control is on screen (focus changes scroll it into view - see _Process).
            if (OnScreen(f) is { } shown)
            {
                Rect2 r = shown.Grow(3);
                DrawRect(r, HudKit.Lime with { A = 0.10f });
                DrawRect(r, HudKit.Lime, false, 2.5f);
            }
        }
        if (Pad.Prefs.ShowHints) DrawHints();
    }

    /// <summary>The controller cursor (Kai, 2026-11-24, from his Destiny picture): a soft, pale blue-grey disc with a
    /// lighter rim, see-through enough to read what's under it, with a faint shadow so it shows on light backgrounds.</summary>
    public static void DrawPointer(CanvasItem ci, Vector2 p)
    {
        const float r = 13f;
        ci.DrawCircle(p + new Vector2(1, 2), r + 2, new Color(0, 0, 0, 0.22f));
        ci.DrawCircle(p, r, new Color(0.72f, 0.80f, 0.84f, 0.62f));
        ci.DrawCircle(p, r * 0.55f, new Color(0.86f, 0.92f, 0.95f, 0.35f));
        ci.DrawArc(p, r, 0, Mathf.Tau, 48, new Color(0.93f, 0.97f, 1f, 0.95f), 2f, true);
    }

    private void DrawPointer(Vector2 p)
    {
        const float r = 13f;
        DrawCircle(p + new Vector2(1, 2), r + 2, new Color(0, 0, 0, 0.22f));             // shadow
        DrawCircle(p, r, new Color(0.72f, 0.80f, 0.84f, 0.62f));                         // the disc
        DrawCircle(p, r * 0.55f, new Color(0.86f, 0.92f, 0.95f, 0.35f));                 // brighter middle
        DrawArc(p, r, 0, Mathf.Tau, 48, new Color(0.93f, 0.97f, 1f, 0.95f), 2f, true);  // rim
    }

    // ---------------------------------------------------------------- hints

    private void DrawHints()
    {
        // Kai, 2026-11-28 (decision 10): only what works right now - 3 to 5 hints for this screen and this moment
        // (FdgApp Controller.PadHints decides which; the buttons come from Pad.cs, so a remapped button shows its own).
        var hints = new List<(PadButton[] Buttons, string Text)>();
        bool pointer = _pad.PointerMode;
        FdgRaylib.Controller.PadHintContext ctx;
        if (_pad.WheelOpen) ctx = new(FdgRaylib.Controller.PadMoment.Wheel, pointer);
        else if (_pad.OpenWindows().Any(w => w.IsEmbedded() && w is AcceptDialog or { Exclusive: true }))
            ctx = new(FdgRaylib.Controller.PadMoment.Dialog, pointer);
        else if (App.I.TopScreen is Battle.BattleScreen battle) ctx = battle.PadHintMoment(pointer);
        else ctx = new(FdgRaylib.Controller.PadMoment.Menu, pointer, HasTabs: HasTabs(), InList: _pad.InLongList());
        if (_pad.InBattle && _pad.TurnName() is { } who) hints.Add((Array.Empty<PadButton>(), $"{who}'s turn"));
        foreach (var (id, text) in FdgRaylib.Controller.PadHints.For(ctx))
        {
            if (Pad.All.FirstOrDefault(b => b.Id == id) is not { } bind) continue;
            PadButton[] buttons = id switch
            {
                "menu.move" when ctx.Moment == FdgRaylib.Controller.PadMoment.Wheel => new[] { PadButton.LStick },
                "menu.tabr" => new[] { Pad.All.First(b => b.Id == "menu.tabl").Button, bind.Button },
                "menu.paged" => new[] { Pad.All.First(b => b.Id == "menu.pageu").Button, bind.Button },
                "ptr.paged" => new[] { Pad.All.First(b => b.Id == "ptr.pageu").Button, bind.Button },
                _ => new[] { bind.Button },
            };
            hints.Add((buttons, text));
        }

        // View held in a battle: the strip lists what each face button does with it (Pad.cs chords).
        if (_pad.InBattle && Pad.Holding is { } held)
        {
            hints.Clear();
            foreach (PadBinding c in Pad.All.Where(x => x.With == held))
                hints.Add((new[] { c.Button }, c.Does[(c.Does.IndexOf(':') + 1)..].Trim().Split(" (")[0].Split(" - ")[0]));
        }
        Font font = GetThemeDefaultFont();
        const int size = 14;
        const float r = 11, gap = 18;
        float width = 0;
        foreach (var h in hints) width += h.Buttons.Length * (r * 2 + 3) + 5 + font.GetStringSize(h.Text, HorizontalAlignment.Left, -1, size).X + gap;
        Vector2 view = GetViewportRect().Size;
        float x = (view.X - width) / 2, y = view.Y - 15;
        var strip = new Rect2(x - 12, y - 14, width + 12, 29);
        // Never cover what the player is on: the strip steps aside while the highlight or pointer is under it.
        Rect2? on = _pad.PointerMode ? new Rect2(_pad.Pointer - new Vector2(16, 16), new Vector2(32, 32))
            : _pad.Focused() is { } fo ? OnScreen(fo) : null;
        if (on is { } o && o.Intersects(strip)) return;
        DrawRect(strip, new Color(0, 0, 0, 0.6f));
        foreach (var (buttons, text) in hints)
        {
            foreach (PadButton b in buttons) { PadGlyph.Draw(this, new Vector2(x + r, y), r, b, font); x += r * 2 + 3; }
            x += 5;
            DrawString(font, new Vector2(x, y + 5), text, HorizontalAlignment.Left, -1, size, HudKit.Fg);
            x += font.GetStringSize(text, HorizontalAlignment.Left, -1, size).X + gap;
        }
    }
}

/// <summary>A button's picture, drawn: Xbox face buttons as coloured letters, PlayStation as their shapes, the rest
/// as labelled pills. Used by the hint strip and the Controls tab.</summary>
public static class PadGlyph
{
    public static void Draw(CanvasItem ci, Vector2 c, float r, PadButton b, Font font)
    {
        bool ps = Pad.Style == Pad.EStyle.PlayStation;
        Color ring = new(0.85f, 0.88f, 0.9f);
        switch (b)
        {
            case PadButton.A or PadButton.B or PadButton.X or PadButton.Y:
                ci.DrawCircle(c, r, new Color(0.08f, 0.09f, 0.1f));
                ci.DrawArc(c, r, 0, Mathf.Tau, 24, ring with { A = 0.5f }, 1.5f, true);
                if (ps) Shape(ci, c, r * 0.5f, b);
                else
                {
                    Color col = b switch { PadButton.A => new(0.45f, 0.8f, 0.3f), PadButton.B => new(0.9f, 0.3f, 0.3f), PadButton.X => new(0.3f, 0.55f, 0.95f), _ => new(0.95f, 0.8f, 0.25f) };
                    Centered(ci, font, c, b.ToString(), (int)(r * 1.25f), col);
                }
                break;
            case PadButton.DUp or PadButton.DDown or PadButton.DLeft or PadButton.DRight:
            {
                float a = r * 0.36f;
                Color dim = ring with { A = 0.35f };
                ci.DrawRect(new Rect2(c.X - a, c.Y - r, a * 2, r * 2), dim);
                ci.DrawRect(new Rect2(c.X - r, c.Y - a, r * 2, a * 2), dim);
                Rect2 arm = b switch
                {
                    PadButton.DUp => new(c.X - a, c.Y - r, a * 2, r - a),
                    PadButton.DDown => new(c.X - a, c.Y + a, a * 2, r - a),
                    PadButton.DLeft => new(c.X - r, c.Y - a, r - a, a * 2),
                    _ => new(c.X + a, c.Y - a, r - a, a * 2),
                };
                ci.DrawRect(arm, ring);
                break;
            }
            default:
            {
                string label = b switch
                {
                    PadButton.LB => ps ? "L1" : "LB", PadButton.RB => ps ? "R1" : "RB",
                    PadButton.LT => ps ? "L2" : "LT", PadButton.RT => ps ? "R2" : "RT",
                    PadButton.LStick => "L3", PadButton.RStick => "R3",
                    PadButton.Back => ps ? "CR" : "VW", _ => ps ? "OPT" : "MENU",
                };
                var rect = new Rect2(c.X - r, c.Y - r * 0.72f, r * 2, r * 1.44f);
                ci.DrawRect(rect, new Color(0.08f, 0.09f, 0.1f));
                ci.DrawRect(rect, ring with { A = 0.6f }, false, 1.5f);
                Centered(ci, font, c, label, label.Length > 2 ? (int)(r * 0.62f) : (int)(r * 0.85f), ring);
                break;
            }
        }
    }

    private static void Shape(CanvasItem ci, Vector2 c, float s, PadButton b)
    {
        switch (b)
        {
            case PadButton.A: // cross, blue
                Color blue = new(0.45f, 0.65f, 1f);
                ci.DrawLine(c + new Vector2(-s, -s), c + new Vector2(s, s), blue, 2.5f, true);
                ci.DrawLine(c + new Vector2(-s, s), c + new Vector2(s, -s), blue, 2.5f, true);
                break;
            case PadButton.B: // circle, red
                ci.DrawArc(c, s, 0, Mathf.Tau, 20, new Color(1f, 0.4f, 0.4f), 2.5f, true);
                break;
            case PadButton.X: // square, pink
                ci.DrawRect(new Rect2(c.X - s * 0.85f, c.Y - s * 0.85f, s * 1.7f, s * 1.7f), new Color(1f, 0.5f, 0.8f), false, 2.5f);
                break;
            default: // triangle, green
                Vector2[] t = { c + new Vector2(0, -s), c + new Vector2(s, s * 0.75f), c + new Vector2(-s, s * 0.75f), c + new Vector2(0, -s) };
                ci.DrawPolyline(t, new Color(0.35f, 0.9f, 0.7f), 2.5f, true);
                break;
        }
    }

    private static void Centered(CanvasItem ci, Font font, Vector2 c, string text, int size, Color col)
    {
        Vector2 s = font.GetStringSize(text, HorizontalAlignment.Left, -1, size);
        ci.DrawString(font, new Vector2(c.X - s.X / 2, c.Y + font.GetAscent(size) / 2 - 1), text, HorizontalAlignment.Left, -1, size, col);
    }
}

/// <summary>A control that shows one button's picture (the Controls tab's list).</summary>
public partial class PadGlyphView : Control
{
    public PadButton Button { get; set; }
    public PadGlyphView() { CustomMinimumSize = new Vector2(30, 30); MouseFilter = MouseFilterEnum.Ignore; }
    public override void _Draw() => PadGlyph.Draw(this, Size / 2, Math.Min(Size.X, Size.Y) / 2 - 1, Button, GetThemeDefaultFont());
}

/// <summary>The highlight / pointer drawn inside an open dialog (see <see cref="PadOverlay"/>).</summary>
public partial class WindowMark : Control
{
    public Rect2? Highlight { get; set; }
    public Vector2? Pointer { get; set; }

    public WindowMark()
    {
        Name = "PadMark";
        MouseFilter = MouseFilterEnum.Ignore;
        TopLevel = true;
        ZIndex = 4000;
    }

    public override void _Process(double delta)
    {
        if (GetParent() is Window w) Size = w.Size;
    }

    public override void _Draw()
    {
        if (Highlight is { } h)
        {
            Rect2 r = h.Grow(3);
            DrawRect(r, HudKit.Lime with { A = 0.10f });
            DrawRect(r, HudKit.Lime, false, 2.5f);
        }
        if (Pointer is { } p) PadOverlay.DrawPointer(this, p);
    }
}
