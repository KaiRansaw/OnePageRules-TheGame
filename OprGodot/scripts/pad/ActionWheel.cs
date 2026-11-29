using Godot;
using OprGodot.Hud;
using FdgRaylib.Controller;

namespace OprGodot.Pads;

/// <summary>
/// The battle's action wheel on a controller (Kai, 2026-11-28, decision 7): hold RT and the picked unit's actions ring
/// round it; the left stick points at one, letting go of RT picks it, letting go with the stick in the middle cancels.
/// Disabled actions show greyed, and the middle says why. Plain drawing - what shows, not how it looks (rental code).
/// </summary>
public partial class ActionWheel : Control
{
    private const float Button = 92f;
    private IReadOnlyList<PadWheelItem> _items = Array.Empty<PadWheelItem>();
    private Vector2 _centre;
    private float _radius;
    private readonly Dictionary<string, Texture2D?> _icons = new();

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
        _items = items;
        _radius = Math.Max(135f, RadialMenu.Radius(items.Count, Button));
        // Keep the whole wheel (and its middle text) on screen.
        Vector2 view = GetViewportRect().Size;
        float m = _radius + Button * 0.75f + 10;
        _centre = new Vector2(Math.Clamp(centre.X, m, Math.Max(m, view.X - m)), Math.Clamp(centre.Y, m, Math.Max(m, view.Y - m - 40)));
        Selected = -1;
        Visible = true;
        UiSound.Click();
        QueueRedraw();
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
        QueueRedraw();
    }

    /// <summary>Test driver: point straight at slice <paramref name="i"/>.</summary>
    public void PointAt(int i)
    {
        if (i < 0 || i >= _items.Count) { Selected = -1; QueueRedraw(); return; }
        var d = RadialMenu.Direction(i, _items.Count);
        Point(new Vector2(d.X, d.Y));
    }

    private Texture2D? Icon(string name)
    {
        if (_icons.TryGetValue(name, out var t)) return t;
        t = ResourceLoader.Exists($"res://icons/{name}.svg") ? HudKit.IconTex(name) : null;
        _icons[name] = t;
        return t;
    }

    public override void _Draw()
    {
        if (_items.Count == 0) return;
        Font font = GetThemeDefaultFont();
        // A soft veil round the wheel so it reads over the table.
        DrawCircle(_centre, _radius + Button * 0.78f, new Color(0.01f, 0.02f, 0.03f, 0.82f));
        DrawArc(_centre, _radius + Button * 0.78f, 0, Mathf.Tau, 96, HudKit.Teal with { A = 0.5f }, 2f, true);
        for (int i = 0; i < _items.Count; i++)
        {
            PadWheelItem it = _items[i];
            var dir = RadialMenu.Direction(i, _items.Count);
            Vector2 c = _centre + new Vector2(dir.X, dir.Y) * _radius;
            bool sel = i == Selected;
            float r = Button / 2 * (sel ? 1.08f : 1f);
            Color edge = !it.Enabled ? new Color(0.45f, 0.45f, 0.45f, 0.8f) : sel ? HudKit.Lime : HudKit.Teal;
            DrawCircle(c, r, sel ? new Color(0.08f, 0.14f, 0.06f, 0.96f) : new Color(0.05f, 0.06f, 0.07f, 0.94f));
            DrawArc(c, r, 0, Mathf.Tau, 48, edge, sel ? 3.5f : 2f, true);
            Color ink = !it.Enabled ? new Color(0.5f, 0.5f, 0.5f) : it.Dim ? HudKit.Dim : sel ? HudKit.Lime : HudKit.Fg;
            if (Icon(it.Icon) is { } tex)
            {
                const float s = 34f;
                DrawTextureRect(tex, new Rect2(c - new Vector2(s / 2, s / 2 + 10), new Vector2(s, s)), false, ink);
            }
            Centred(font, it.Label, c + new Vector2(0, 26), 14, ink, Button - 8);
        }
        // The middle: what is pointed at and what it does (or why it can't), else how to cancel.
        string title = Selected >= 0 ? _items[Selected].Label : "Cancel";
        string body = Selected >= 0
            ? (_items[Selected].Enabled ? _items[Selected].Why ?? "" : "Can't: " + (_items[Selected].Why ?? "not available."))
            : "Point the left stick at an action and let go of RT. Let go here to cancel.";
        float w = Math.Max(150f, _radius * 2 - Button - 16);
        Centred(font, title, _centre + new Vector2(0, -18), 18, Selected >= 0 && !_items[Selected].Enabled ? Palette.WoundsRed : HudKit.Lime, w);
        DrawMultiline(font, body, _centre + new Vector2(-w / 2, 2), w, 13, HudKit.Fg);
    }

    private void Centred(Font font, string text, Vector2 at, int size, Color col, float width)
    {
        while (text.Length > 4 && font.GetStringSize(text, HorizontalAlignment.Left, -1, size).X > width) text = text[..^4] + "...";
        Vector2 sz = font.GetStringSize(text, HorizontalAlignment.Left, -1, size);
        DrawString(font, new Vector2(at.X - sz.X / 2, at.Y + font.GetAscent(size) / 2), text, HorizontalAlignment.Left, -1, size, col);
    }

    private void DrawMultiline(Font font, string text, Vector2 at, float width, int size, Color col)
    {
        // Up to four lines, centred, so a long reason doesn't spill over the slices.
        var lines = new List<string>();
        string line = "";
        foreach (string word in text.Split(' '))
        {
            string next = line.Length == 0 ? word : line + " " + word;
            if (font.GetStringSize(next, HorizontalAlignment.Left, -1, size).X > width && line.Length > 0) { lines.Add(line); line = word; }
            else line = next;
        }
        if (line.Length > 0) lines.Add(line);
        if (lines.Count > 4) { lines = lines.Take(4).ToList(); lines[3] += "..."; }
        float h = font.GetHeight(size);
        for (int i = 0; i < lines.Count; i++)
            Centred(font, lines[i], new Vector2(at.X + width / 2, at.Y + h * i + h / 2), size, col, width + 20);
    }
}
