using System;
using System.Linq;
using FdgRaylib.Controller;
using NUnit.Framework;

namespace FdgRaylib.Tests;

/// <summary>The controller hint strip (Kai, 2026-11-28, decision 10: 3 to 5 hints, only what works right now).</summary>
[TestFixture]
public class PadHintsTests
{
    private static readonly PadHintContext[] Every =
        Enum.GetValues<PadMoment>().SelectMany(m => new[]
        {
            new PadHintContext(m), new PadHintContext(m, Pointer: false), new PadHintContext(m, CanConfirm: true, CanBack: false),
            new PadHintContext(m, Pointer: false, HasTabs: true, InList: true),
        }).ToArray();

    [Test]
    public void EveryMoment_ShowsThreeToFiveHints()
    {
        foreach (PadHintContext c in Every)
            Assert.That(PadHints.For(c).Count, Is.InRange(3, PadHints.Most), c.ToString());
    }

    [Test]
    public void NoButtonIsListedTwice()
    {
        foreach (PadHintContext c in Every)
        {
            var ids = PadHints.For(c).Select(h => h.Id).ToList();
            Assert.That(ids.Distinct().Count(), Is.EqualTo(ids.Count), c.ToString());
        }
    }

    [Test]
    public void APickedUnit_LeadsWithTheActionWheel()
    {
        Assert.That(PadHints.For(new PadHintContext(PadMoment.ActivatePicked))[0].Id, Is.EqualTo("bat.wheel"));
    }

    [Test]
    public void Confirm_OnlyShowsWhenThereIsSomethingToConfirm()
    {
        Assert.That(PadHints.For(new PadHintContext(PadMoment.Move)).Any(h => h.Id == "bat.confirm"), Is.False);
        Assert.That(PadHints.For(new PadHintContext(PadMoment.Move, CanConfirm: true)).Any(h => h.Id == "bat.confirm"), Is.True);
    }

    [Test]
    public void Deploying_OffersAutoPlace_ThenConfirmOnceDown()
    {
        Assert.That(PadHints.For(new PadHintContext(PadMoment.Deploy)).Any(h => h.Id == "bat.autoplace"));
        var placed = PadHints.For(new PadHintContext(PadMoment.DeployPlaced));
        Assert.That(placed.Any(h => h.Id == "bat.autoplace"), Is.False);
        Assert.That(placed[0].Id, Is.EqualTo("bat.confirm"));
    }

    [Test]
    public void PageJumps_OnlyInALongList()
    {
        Assert.That(PadHints.For(new PadHintContext(PadMoment.Menu)).Any(h => h.Text == "Page"), Is.False);
        Assert.That(PadHints.For(new PadHintContext(PadMoment.Menu, InList: true)).Any(h => h.Text == "Page"), Is.True);
    }

    [Test]
    public void TheWheelOpen_ShowsOnlyHowToUseTheWheel()
    {
        var w = PadHints.For(new PadHintContext(PadMoment.Wheel));
        Assert.That(w.Select(h => h.Id), Is.EquivalentTo(new[] { "menu.move", "bat.wheel", "menu.back" }));
    }
}
