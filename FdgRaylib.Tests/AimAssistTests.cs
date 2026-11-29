using System.Collections.Generic;
using System.Numerics;
using FdgRaylib.Controller;
using NUnit.Framework;

namespace FdgRaylib.Tests;

/// <summary>
/// The controller cursor's aim assist (Kai, 2026-11-28, decision 2): slower over anything clickable, a gentle pull onto
/// it, and it never fights the stick.
/// </summary>
[TestFixture]
public class AimAssistTests
{
    private static readonly AimAssist.Target SmallButton = new(100, 100, 24, 24);
    private static readonly List<AimAssist.Target> One = new() { SmallButton };

    [Test]
    public void FarFromEverything_FullSpeedAndNoPull()
    {
        var p = new Vector2(400, 400);
        Assert.That(AimAssist.SpeedScale(p, One, 1f), Is.EqualTo(1f));
        Assert.That(AimAssist.Pull(p, new Vector2(5, 0), One, 1f), Is.EqualTo(Vector2.Zero));
    }

    [Test]
    public void OverAButton_TheCursorSlows_AndEasesIntoIt()
    {
        float on = AimAssist.SpeedScale(new Vector2(112, 112), One, 1f);
        float near = AimAssist.SpeedScale(new Vector2(135, 112), One, 1f); // 11 px outside
        Assert.That(on, Is.EqualTo(AimAssist.SlowInside).Within(0.001f));
        Assert.That(near, Is.GreaterThan(on).And.LessThan(1f));
    }

    [Test]
    public void StrengthZero_TurnsItOff()
    {
        Assert.That(AimAssist.SpeedScale(new Vector2(112, 112), One, 0f), Is.EqualTo(1f));
        Assert.That(AimAssist.Pull(new Vector2(130, 100), new Vector2(0, 4), One, 0f), Is.EqualTo(Vector2.Zero));
    }

    [Test]
    public void PassingBesideASmallButton_PullsTowardsIt()
    {
        // Moving straight down, 10 px to the right of the button: the pull leans left, onto it.
        Vector2 pull = AimAssist.Pull(new Vector2(134, 90), new Vector2(0, 6), One, 1f);
        Assert.That(pull.X, Is.LessThan(0));
    }

    [Test]
    public void ThePull_IsGentle_AtMostAShareOfTheStick()
    {
        var move = new Vector2(0, 6);
        Vector2 pull = AimAssist.Pull(new Vector2(134, 90), move, One, 1f);
        Assert.That(pull.Length(), Is.LessThanOrEqualTo(move.Length() * AimAssist.PullShare + 0.001f));
    }

    [Test]
    public void ThePull_NeverPointsAgainstTheStick()
    {
        // Pushing away from the button from its middle: no part of the pull may drag the cursor back.
        var rnd = new System.Random(3);
        for (int i = 0; i < 2000; i++)
        {
            var p = new Vector2(60 + (float)rnd.NextDouble() * 100, 60 + (float)rnd.NextDouble() * 100);
            float a = (float)(rnd.NextDouble() * System.Math.PI * 2);
            var move = new Vector2(System.MathF.Cos(a), System.MathF.Sin(a)) * (1 + (float)rnd.NextDouble() * 15);
            Vector2 pull = AimAssist.Pull(p, move, One, 1f);
            Assert.That(Vector2.Dot(pull, move), Is.GreaterThanOrEqualTo(-0.0001f), $"at {p} moving {move}");
        }
    }

    [Test]
    public void AStillStick_NeverMovesTheCursor()
    {
        Assert.That(AimAssist.Pull(new Vector2(130, 112), Vector2.Zero, One, 1f), Is.EqualTo(Vector2.Zero));
    }

    [Test]
    public void AlongAWideRow_ThePullOnlyCentresItAcross_NotAlong()
    {
        var row = new List<AimAssist.Target> { new(0, 200, 600, 30) };
        // Moving right along the row, a little above its middle line: pulled down onto the line, not sideways.
        Vector2 pull = AimAssist.Pull(new Vector2(300, 205), new Vector2(6, 0), row, 1f);
        Assert.That(pull.Y, Is.GreaterThan(0));
        Assert.That(System.Math.Abs(pull.X), Is.LessThan(0.001f));
    }

    [Test]
    public void AButtonInsideARow_IsAimedAtBeforeTheRow()
    {
        var targets = new List<AimAssist.Target> { new(0, 200, 400, 40), new(300, 208, 24, 24) };
        Assert.That(AimAssist.Nearest(new Vector2(310, 215), targets, 10), Is.EqualTo(targets[1]));
    }

    [Test]
    public void AWholePanel_IsNotATarget()
    {
        var panel = new List<AimAssist.Target> { new(0, 0, 1200, 900) };
        Assert.That(AimAssist.Nearest(new Vector2(10, 10), panel, 10), Is.Null);
    }

    [Test]
    public void OddSizedTargets_NeverThrow()
    {
        // A unit's box on screen at 1085.0878 + rounding threw "min greater than max" and froze the battle cursor.
        var rnd = new System.Random(11);
        for (int i = 0; i < 20000; i++)
        {
            float x = (float)(rnd.NextDouble() * 1900), y = (float)(rnd.NextDouble() * 1080);
            float w = (float)(rnd.NextDouble() * 60 + 0.01), h = (float)(rnd.NextDouble() * 60 + 0.01);
            var t = new List<AimAssist.Target> { new(x, y, w, h) };
            var p = new Vector2(x + (float)(rnd.NextDouble() * 80 - 40), y + (float)(rnd.NextDouble() * 80 - 40));
            Assert.DoesNotThrow(() => AimAssist.Pull(p, new Vector2(3, 2), t, 1f));
        }
        Assert.DoesNotThrow(() => new AimAssist.Target(1085.0878f - 14.000001f, 600, 28.000002f, 28).AimPoint(new Vector2(1090, 600)));
    }
}
