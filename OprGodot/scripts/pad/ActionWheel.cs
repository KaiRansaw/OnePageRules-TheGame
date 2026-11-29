using Godot;
using OprGodot.Hud;
using FdgRaylib.Controller;

namespace OprGodot.Pads;

/// <summary>
/// The battle's action wheel on a controller (Kai, 2026-11-28, decision 7): hold RT and the picked unit's actions ring
/// round it; the left stick points at one, letting go of RT picks it, letting go with the stick in the middle cancels.
/// Disabled actions show greyed, and the middle says why.
///
/// <para>Kai, 2026-11-29 ("janky ... use some of the assets we have ... better word wrapping for the longer texts, like
/// 'Bane in Melee'"): each action is the same framed square as the Actions grid (the UI theme's ChamferBox art, the
/// game's icon set), names wrap onto two lines instead of being cut, and the middle is a framed panel.</para>
/// </summary>
public partial class ActionWheel : Control
{
    private const float Slot = 104f;
    private IReadOnlyList<PadWheelItem> _items = Array.Empty<PadWheelItem>();
    private readonly List<(PanelContainer Box, TextureRect? Icon, Label Name)> _slots = new();
    private PanelContainer? _middle;
    private ReferenceRect? _mark;
    private Label? _title, _body;
    private Vector2 _centre;
    private float _radius;

    /// <summary>The slice pointed at (-1 = the middle).</summary>
    public int Selected { get; private set; } = -1;
    public bool IsOpen => Visible;
    public IReadOnlyList<PadWheelItem> Items => _items;

    public ActionWheel()
    {
        Name = "ActionWheel";
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsPreset(LayoutPreset.FullRect);
        Visible = false;
    }

    public void Open(IReadOnlyList<PadWheelItem> items, Vector2 centre)
    {
        foreach (Node c in GetChildren()) { RemoveChild(c); c.QueueFree(); }
        _slots.Clear();
        _items = items;
        _radius = Math.Max(205f, RadialMenu.Radius(items.Count, Slot));
        // Keep the whole wheel on screen.
        Vector2 view = GetViewportRect().Size;
        float m = _radius + Slot * 0.6f + 12;
        _centre = new Vector2(Math.Clamp(centre.X, m, Math.Max(m, view.X - m)), Math.Clamp(centre.Y, m, Math.Max(m, view.Y - m - 40)));

        for (int i = 0; i < items.Count; i++)
        {
            PadWheelItem it = items[i];
            var box = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore, CustomMinimumSize = new Vector2(Slot, Slot) };
            var col = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.Center };
            col.AddThemeConstantOverride("separation", 2);
            TextureRect? icon = ResourceLoader.Exists($"res://icons/{it.Icon}.svg") ? HudKit.Icon(it.Icon, 38, HudKit.Fg) : null;
            if (icon != null) { icon.SizeFlagsHorizontal = SizeFlags.ShrinkCenter; col.AddChild(icon); }
            // Long names ("Bane in Melee", "Set a building on fire") wrap onto two lines inside the square.
            var name = HudKit.Text(it.Label.ToUpperInvariant(), 12, HudKit.Fg, HudKit.Tracked(HudKit.Bold, 1), HorizontalAlignment.Center);
            name.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            name.CustomMinimumSize = new Vector2(Slot - 14, 0);
            name.MaxLinesVisible = 2;
            name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            name.MouseFilter = MouseFilterEnum.Ignore;
            col.AddChild(name);
            box.AddChild(HudKit.Pad(col, 6, 6, 6, 6));
            AddChild(box);
            _slots.Add((box, icon, name));
        }

        _middle = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore };
        _middle.AddThemeStyleboxOverride("panel", HudKit.ModalBox(10).With(b => { b.ContentMarginLeft = 12; b.ContentMarginRight = 12; b.ContentMarginTop = 8; b.ContentMarginBottom = 8; }));
        var mid = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        mid.AddThemeConstantOverride("separation", 4);
        float w = Math.Max(170f, _radius * 2 - Slot - 90);
        _title = HudKit.Text("", 17, HudKit.Lime, HudKit.Bold, HorizontalAlignment.Center);
        _title.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _title.CustomMinimumSize = new Vector2(w, 0);
        _body = HudKit.Text("", 13, HudKit.Fg, HudKit.Medium, HorizontalAlignment.Center);
        _body.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _body.CustomMinimumSize = new Vector2(w, 0);
        _body.MaxLinesVisible = 5;
        _body.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        mid.AddChild(_title);
        mid.AddChild(_body);
        _middle.AddChild(mid);
        AddChild(_middle);
        // A bright frame round the action pointed at, on top of the theme's art.
        _mark = new ReferenceRect { EditorOnly = false, BorderWidth = 3, MouseFilter = MouseFilterEnum.Ignore, Visible = false };
        AddChild(_mark);

        Selected = -1;
        Visible = true;
        Restyle();
        UiSound.Click();
    }

    public void Close()
    {
        Visible = false;
        Selected = -1;
    }

    /// <summary>The left stick, each frame while open.</summary>
    public void Point(Vector2 stick)
    {
        int s = RadialMenu.SliceAt(new System.Numerics.Vector2(stick.X, stick.Y), _items.Count, Selected);
        if (s == Selected) return;
        Selected = s;
        if (s >= 0) UiSound.Click();
        Restyle();
    }

    /// <summary>Test driver: point straight at slice <paramref name="i"/>.</summary>
    public void PointAt(int i)
    {
        if (i < 0 || i >= _items.Count) { Selected = -1; Restyle(); return; }
        var d = RadialMenu.Direction(i, _items.Count);
        Point(new Vector2(d.X, d.Y));
    }

    /// <summary>Frames, colours and the middle text for what is pointed at now.</summary>
    private void Restyle()
    {
        for (int i = 0; i < _slots.Count; i++)
        {
            var (box, icon, name) = _slots[i];
            PadWheelItem it = _items[i];
            bool sel = i == Selected;
            // The theme's own states: the "go" colour picks the pack's active art, a faint border its disabled art.
            ChamferBox frame = new() { Fill = HudKit.GlassLight with { A = 0.96f }, Border = it.Enabled ? HudKit.Edge : HudKit.Edge with { A = 0.3f }, Cut = 12, Solid = true };
            if (sel) frame = frame.With(x => { x.Border = it.Enabled ? Looks.Current.Go : Palette.WoundsRed; x.Glow = (it.Enabled ? HudKit.Lime : Palette.WoundsRed) with { A = 0.6f }; x.Fill = HudKit.Picked; x.BorderWidth = 2.5f; });
            box.AddThemeStyleboxOverride("panel", frame);
            Color ink = !it.Enabled ? HudKit.Dim with { A = 0.45f } : it.Dim ? HudKit.Dim : sel ? HudKit.Lime : HudKit.Fg;
            if (icon != null) icon.Modulate = ink;
            name.AddThemeColorOverride("font_color", ink);
            float grow = sel ? 1.1f : 1f;
            box.Scale = new Vector2(grow, grow);
            box.PivotOffset = new Vector2(Slot / 2, Slot / 2);
            var d = RadialMenu.Direction(i, _items.Count);
            box.Position = _centre + new Vector2(d.X, d.Y) * _radius - new Vector2(Slot / 2, Slot / 2);
            box.Size = new Vector2(Slot, Slot);
        }
        if (_mark != null)
        {
            _mark.Visible = Selected >= 0 && Selected < _slots.Count;
            if (_mark.Visible)
            {
                var (box, _, _) = _slots[Selected];
                float g = Slot * 0.1f / 2 + 4;
                _mark.Position = box.Position - new Vector2(g, g);
                _mark.Size = new Vector2(Slot, Slot) + new Vector2(g * 2, g * 2);
                _mark.BorderColor = _items[Selected].Enabled ? HudKit.Lime : Palette.WoundsRed;
            }
        }
        if (_title != null && _body != null && _middle != null)
        {
            bool sel = Selected >= 0 && Selected < _items.Count;
            PadWheelItem? it = sel ? _items[Selected] : null;
            _title.Text = it?.Label ?? "Cancel";
            _title.AddThemeColorOverride("font_color", it is { Enabled: false } ? Palette.WoundsRed : HudKit.Lime);
            _body.Text = it == null ? $"Point the left stick at an action, let go of {Pad.Name(Pad.All.First(b => b.Id == "bat.wheel").Button)} to pick it. Let go here to cancel."
                : it.Enabled ? it.Why ?? "" : "Can't: " + (it.Why ?? "not available.");
            _middle.ResetSize();
            _middle.Position = _centre - _middle.Size / 2;
        }
        QueueRedraw();
    }

    public override void _Draw()
    {
        if (_items.Count == 0) return;
        // A dark ring behind the squares so the wheel reads over the table, and a line from the middle to the pick.
        DrawCircle(_centre, _radius + Slot * 0.72f, new Color(0.01f, 0.02f, 0.03f, 0.7f));
        DrawArc(_centre, _radius + Slot * 0.72f, 0, Mathf.Tau, 96, HudKit.Edge with { A = 0.8f }, 2f, true);
        DrawArc(_centre, _radius, 0, Mathf.Tau, 96, HudKit.Edge with { A = 0.35f }, 1.5f, true);
        if (Selected >= 0 && Selected < _items.Count)
        {
            var d = RadialMenu.Direction(Selected, _items.Count);
            Color c = _items[Selected].Enabled ? HudKit.Lime : Palette.WoundsRed;
            DrawLine(_centre, _centre + new Vector2(d.X, d.Y) * (_radius - Slot * 0.55f), c with { A = 0.8f }, 3f, true);
        }
    }
}
