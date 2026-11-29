using System.Numerics;

namespace FdgRaylib.Controller;

/// <summary>
/// The battle's action wheel on a controller (Kai, 2026-11-28, decision 7: "with a unit picked, hold RT -> a radial
/// wheel of that unit's actions pops up round the unit; point the left stick at one, let go to pick; let go in the
/// middle = cancel"). Which slice the stick points at - pure maths, tested in FdgRaylib.Tests RadialMenuTests.
///
/// <para>Slice 0 is straight up, the rest go clockwise, each centred on its direction. A stick pushed less than
/// <see cref="PickRadius"/> is "in the middle" (no slice). Once a slice is pointed at, the stick drifting back towards
/// the middle on its own (a spring-loaded stick being let go) keeps it until it is well inside
/// <see cref="KeepRadius"/> - so letting go of the stick and the trigger together still picks.</para>
/// </summary>
public static class RadialMenu
{
    /// <summary>How far the stick must lean to point at a slice.</summary>
    public const float PickRadius = 0.5f;
    /// <summary>A slice already pointed at stays picked until the stick is back inside this.</summary>
    public const float KeepRadius = 0.2f;
    /// <summary>The stick and the trigger let go together: a slice pointed at this recently still counts (seconds).</summary>
    public const double ReleaseGrace = 0.18;

    /// <summary>The slice a stick direction points at (screen axes: y down), or -1 in the middle.</summary>
    public static int SliceAt(Vector2 stick, int count, int current = -1)
    {
        if (count <= 0) return -1;
        float len = stick.Length();
        if (len < KeepRadius) return -1;
        if (len < PickRadius) return current;
        // Angle clockwise from straight up.
        double a = Math.Atan2(stick.X, -stick.Y);
        if (a < 0) a += Math.PI * 2;
        double slice = Math.PI * 2 / count;
        return (int)Math.Floor((a + slice / 2) / slice) % count;
    }

    /// <summary>The direction (unit vector, screen axes) slice <paramref name="i"/> of <paramref name="count"/> sits at.</summary>
    public static Vector2 Direction(int i, int count)
    {
        double a = Math.PI * 2 * i / Math.Max(1, count);
        return new Vector2((float)Math.Sin(a), (float)-Math.Cos(a));
    }

    /// <summary>The wheel's radius for <paramref name="count"/> slices of buttons <paramref name="button"/> pixels wide,
    /// so neighbours don't touch.</summary>
    public static float Radius(int count, float button) =>
        Math.Max(button * 1.15f, count <= 1 ? button : button * 1.1f / (2 * (float)Math.Sin(Math.PI / count)));
}
