using System.Numerics;

namespace FdgRaylib.Controller;

/// <summary>
/// The controller cursor's aim assist (Kai, 2026-11-28, decision 2: "slow down over anything clickable AND a gentle
/// pull onto it - Destiny-style. Small buttons easy to hit, but it never fights the stick").
///
/// <para>Two parts, both only while the stick is pushed (a resting cursor never moves by itself):</para>
/// <list type="bullet">
/// <item><b>Slow-down</b> - over something clickable the cursor moves at <see cref="SlowInside"/> of its speed, and it
/// eases into that from <see cref="SlowRadius"/> pixels away, so the cursor doesn't skate past a small button.</item>
/// <item><b>Pull</b> - within <see cref="PullRadius"/> pixels of a target the cursor is drawn towards the target's middle
/// line (the centre of a small button; the middle row line of a wide one - never along a wide row). The pull is at
/// most <see cref="PullShare"/> of the stick's own movement this frame, and any part of it that points against the
/// stick is dropped - so pushing away from a button always gets you away from it.</item>
/// </list>
/// Pure maths on screen pixels, so it is tested without Godot (FdgRaylib.Tests AimAssistTests).
/// </summary>
public static class AimAssist
{
    /// <summary>Speed over a target, as a share of normal (at strength 1).</summary>
    public const float SlowInside = 0.5f;
    /// <summary>The slow-down starts this many pixels outside a target.</summary>
    public const float SlowRadius = 26f;
    /// <summary>The pull reaches this many pixels outside a target.</summary>
    public const float PullRadius = 34f;
    /// <summary>The pull per frame is at most this share of the stick's own movement (at strength 1).</summary>
    public const float PullShare = 0.4f;
    /// <summary>A target bigger than this on both sides (a whole panel, the table) is not aimed at.</summary>
    public const float MaxTargetSide = 520f;

    /// <summary>Something the cursor can click, in screen pixels.</summary>
    public readonly record struct Target(float X, float Y, float W, float H)
    {
        public Vector2 Centre => new(X + W / 2, Y + H / 2);
        public bool Contains(Vector2 p) => p.X >= X && p.X <= X + W && p.Y >= Y && p.Y <= Y + H;

        /// <summary>Pixels from <paramref name="p"/> to the nearest edge (0 inside).</summary>
        public float Distance(Vector2 p)
        {
            float dx = Math.Max(Math.Max(X - p.X, 0), p.X - (X + W));
            float dy = Math.Max(Math.Max(Y - p.Y, 0), p.Y - (Y + H));
            return MathF.Sqrt(dx * dx + dy * dy);
        }

        /// <summary>Where the pull draws the cursor: the centre of a small target; on a wide (or tall) one, the middle
        /// line across its short side, at the cursor's own place along it (kept a little inside the ends).</summary>
        public Vector2 AimPoint(Vector2 p)
        {
            float insetX = Math.Min(W / 2, Math.Max(H / 2, 10f));
            float insetY = Math.Min(H / 2, Math.Max(W / 2, 10f));
            // Float rounding can put the low end a hair above the high end on a thin target (it threw - lane 7 bug,
            // the cursor froze in the battle): then the middle is the aim.
            return new Vector2(Between(p.X, X + insetX, X + W - insetX), Between(p.Y, Y + insetY, Y + H - insetY));
        }

        private static float Between(float v, float lo, float hi) => lo >= hi ? (lo + hi) / 2 : Math.Clamp(v, lo, hi);
    }

    /// <summary>The target the cursor is on or nearest to (the smallest one it is inside, for a button inside a row),
    /// within <paramref name="reach"/> pixels; null when none is.</summary>
    public static Target? Nearest(Vector2 p, IReadOnlyList<Target> targets, float reach)
    {
        Target? best = null;
        float bestD = float.MaxValue, bestArea = float.MaxValue;
        foreach (Target t in targets)
        {
            if (t.W < 1 || t.H < 1 || (t.W > MaxTargetSide && t.H > MaxTargetSide)) continue;
            float d = t.Distance(p);
            if (d > reach) continue;
            float area = t.W * t.H;
            if (d < bestD - 0.01f || (d <= 0 && bestD <= 0 && area < bestArea)) { best = t; bestD = d; bestArea = area; }
        }
        return best;
    }

    /// <summary>How much of its speed the cursor keeps here: 1 away from targets, down to
    /// 1 - (1 - <see cref="SlowInside"/>) x strength on one.</summary>
    public static float SpeedScale(Vector2 p, IReadOnlyList<Target> targets, float strength)
    {
        strength = Math.Clamp(strength, 0, 1);
        if (strength <= 0 || Nearest(p, targets, SlowRadius) is not { } t) return 1f;
        float d = t.Distance(p);
        float inside = 1 - d / SlowRadius;                       // 1 on the target, 0 at the edge of the slow zone
        float slowest = 1 - (1 - SlowInside) * strength;
        return 1 - (1 - slowest) * inside;
    }

    /// <summary>
    /// The pull to add to this frame's move. <paramref name="move"/> is what the stick moved the cursor this frame
    /// (already slowed). Zero with the stick still, away from targets, or once on the target's aim line.
    /// </summary>
    public static Vector2 Pull(Vector2 p, Vector2 move, IReadOnlyList<Target> targets, float strength)
    {
        strength = Math.Clamp(strength, 0, 1);
        float speed = move.Length();
        if (strength <= 0 || speed < 0.001f) return Vector2.Zero;
        // Judge from where the stick is taking the cursor, so a button being approached pulls before it's reached.
        Vector2 next = p + move;
        if (Nearest(next, targets, PullRadius) is not { } t) return Vector2.Zero;
        Vector2 to = t.AimPoint(next) - next;
        float gap = to.Length();
        if (gap < 0.5f) return Vector2.Zero;
        // Stronger the closer it is: full at the target, nothing at the edge of the pull zone.
        float near = 1 - Math.Clamp(t.Distance(next) / PullRadius, 0, 1);
        float most = speed * PullShare * strength * (0.35f + 0.65f * near);
        Vector2 pull = to / gap * Math.Min(gap, most);
        // Never against the stick: drop the part of the pull that points back the way the stick pushes.
        Vector2 dir = move / speed;
        float back = Vector2.Dot(pull, dir);
        if (back < 0) pull -= dir * back;
        return pull;
    }
}
