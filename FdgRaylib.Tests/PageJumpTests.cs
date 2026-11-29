using FdgRaylib.Controller;
using NUnit.Framework;

namespace FdgRaylib.Tests;

/// <summary>LT / RT page jumps in long lists (Kai, 2026-11-28, decision 5).</summary>
[TestFixture]
public class PageJumpTests
{
    [Test]
    public void APageDown_MovesNearlyAWholePage_KeepingALineOfTheOldOne()
    {
        double next = PageJump.Scroll(0, 500, 3000, +1);
        Assert.That(next, Is.EqualTo(450).Within(0.01));
    }

    [Test]
    public void PageJumps_StopAtTheEnds()
    {
        Assert.That(PageJump.Scroll(2400, 500, 3000, +1), Is.EqualTo(2500));
        Assert.That(PageJump.Scroll(100, 500, 3000, -1), Is.EqualTo(0));
        Assert.That(PageJump.Scroll(0, 500, 300, +1), Is.EqualTo(0), "a list that fits doesn't scroll");
    }

    [Test]
    public void AtEnd_KnowsWhenNothingMoreCanScroll()
    {
        Assert.That(PageJump.AtEnd(2500, 500, 3000, +1), Is.True);
        Assert.That(PageJump.AtEnd(2000, 500, 3000, +1), Is.False);
        Assert.That(PageJump.AtEnd(0, 500, 3000, -1), Is.True);
    }

    [Test]
    public void RowJumps_MoveAPageOfRows_ClampedToTheList()
    {
        Assert.That(PageJump.Row(0, 100, 10, +1), Is.EqualTo(9));
        Assert.That(PageJump.Row(95, 100, 10, +1), Is.EqualTo(99));
        Assert.That(PageJump.Row(5, 100, 10, -1), Is.EqualTo(0));
        Assert.That(PageJump.Row(-1, 100, 10, +1), Is.EqualTo(8), "no row picked yet: lands inside the first page");
        Assert.That(PageJump.Row(0, 0, 10, +1), Is.EqualTo(-1));
    }
}
