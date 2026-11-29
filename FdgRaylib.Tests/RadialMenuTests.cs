using System.Numerics;
using FdgRaylib.Controller;
using NUnit.Framework;

namespace FdgRaylib.Tests;

/// <summary>The battle's controller action wheel (Kai, 2026-11-28, decision 7).</summary>
[TestFixture]
public class RadialMenuTests
{
    [Test]
    public void FourSlices_UpRightDownLeft()
    {
        Assert.That(RadialMenu.SliceAt(new Vector2(0, -1), 4), Is.EqualTo(0));
        Assert.That(RadialMenu.SliceAt(new Vector2(1, 0), 4), Is.EqualTo(1));
        Assert.That(RadialMenu.SliceAt(new Vector2(0, 1), 4), Is.EqualTo(2));
        Assert.That(RadialMenu.SliceAt(new Vector2(-1, 0), 4), Is.EqualTo(3));
    }

    [Test]
    public void TheMiddle_IsCancel()
    {
        Assert.That(RadialMenu.SliceAt(new Vector2(0.1f, -0.2f), 6), Is.EqualTo(-1));
        Assert.That(RadialMenu.SliceAt(Vector2.Zero, 6), Is.EqualTo(-1));
    }

    [Test]
    public void ASliceIsKept_WhileTheStickSpringsBack_ThenDropsInTheMiddle()
    {
        Assert.That(RadialMenu.SliceAt(new Vector2(0.35f, 0), 4, current: 1), Is.EqualTo(1), "half let go: still picked");
        Assert.That(RadialMenu.SliceAt(new Vector2(0.35f, 0), 4), Is.EqualTo(-1), "not yet pointed at: needs a real lean");
        Assert.That(RadialMenu.SliceAt(new Vector2(0.05f, 0), 4, current: 1), Is.EqualTo(-1));
    }

    [Test]
    public void EverySlice_IsReachedByPointingAtItsOwnDirection()
    {
        for (int count = 1; count <= 12; count++)
            for (int i = 0; i < count; i++)
                Assert.That(RadialMenu.SliceAt(RadialMenu.Direction(i, count), count), Is.EqualTo(i), $"{i} of {count}");
    }

    [Test]
    public void SliceBoundaries_AreHalfWayBetweenNeighbours()
    {
        // 4 slices: up covers -45..45 degrees, so 40 degrees right of up is still up, 50 is right.
        Vector2 At(double deg) => new((float)System.Math.Sin(deg * System.Math.PI / 180), (float)-System.Math.Cos(deg * System.Math.PI / 180));
        Assert.That(RadialMenu.SliceAt(At(40), 4), Is.EqualTo(0));
        Assert.That(RadialMenu.SliceAt(At(50), 4), Is.EqualTo(1));
        Assert.That(RadialMenu.SliceAt(At(-40), 4), Is.EqualTo(0));
    }

    [Test]
    public void MoreSlices_MakeAWiderWheel()
    {
        Assert.That(RadialMenu.Radius(10, 90), Is.GreaterThan(RadialMenu.Radius(4, 90)));
    }
}
