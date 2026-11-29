namespace FdgRaylib.Controller;

/// <summary>
/// LT / RT in a long list jump a whole page (Kai, 2026-11-28, decision 5: "Army Forge units / upgrades, army picker,
/// any long list: LT / RT jump a whole page up / down and move the highlight / cursor with it; the right stick still
/// scrolls smoothly"). Pure maths, tested in FdgRaylib.Tests PageJumpTests.
/// </summary>
public static class PageJump
{
    /// <summary>A page keeps this share of the last one in view, so the row you were on is still on screen to read
    /// from (the way a browser's Page Down keeps a line).</summary>
    public const double Overlap = 0.1;

    /// <summary>How long a trigger is held before it starts repeating, and how often it repeats after.</summary>
    public const double RepeatAfter = 0.45, RepeatEvery = 0.22;

    /// <summary>
    /// Where a scroll box goes on a page jump. <paramref name="value"/> is its scroll now, <paramref name="page"/> how
    /// much of it shows, <paramref name="content"/> how tall all of it is; <paramref name="dir"/> -1 up, +1 down.
    /// </summary>
    public static double Scroll(double value, double page, double content, int dir)
    {
        double max = Math.Max(0, content - page);
        double step = Math.Max(1, page * (1 - Overlap));
        return Math.Clamp(value + Math.Sign(dir) * step, 0, max);
    }

    /// <summary>The row a page jump lands on in a list of <paramref name="count"/> rows showing
    /// <paramref name="perPage"/> at once (clamped to the first / last row; -1 for an empty list).</summary>
    public static int Row(int index, int count, int perPage, int dir)
    {
        if (count <= 0) return -1;
        int step = Math.Max(1, (int)Math.Floor(Math.Max(1, perPage) * (1 - Overlap)));
        if (index < 0) return dir > 0 ? Math.Min(count - 1, step - 1) : 0;
        return Math.Clamp(index + Math.Sign(dir) * step, 0, count - 1);
    }

    /// <summary>True when a jump that way can't scroll any further (the highlight / cursor goes to the end row instead).</summary>
    public static bool AtEnd(double value, double page, double content, int dir) =>
        dir < 0 ? value <= 0.5 : value >= Math.Max(0, content - page) - 0.5;
}
