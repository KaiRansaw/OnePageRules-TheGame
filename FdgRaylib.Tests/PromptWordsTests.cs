using FdgRaylib.Controller;
using NUnit.Framework;

namespace FdgRaylib.Tests;

/// <summary>Keyboard instructions shown with the controller's buttons while the pad is in use (Kai, 2026-11-29).</summary>
[TestFixture]
public class PromptWordsTests
{
    private static readonly PadNames Xbox = new("X", "B", "A", "Y", "Menu", "RT", "View + A");
    private static readonly PadNames Ps = new("Square", "Circle", "Cross", "Triangle", "Options", "R2", "Create + Cross");

    [TestCase("Space to confirm - right-click to clear.", "X to confirm - B to clear.")]
    [TestCase("Confirm  (Space)", "Confirm  (X)")]
    [TestCase("Back  (right-click)", "Back  (B)")]
    [TestCase("Step back (right-click).", "Step back (B).")]
    [TestCase("Pick a unit - click it in your army list or on the table (Tab cycles).", "Pick a unit - press A on it in your army list or on the table (Y cycles).")]
    [TestCase("Choose its action (keys 1-4). Pick another unit to switch, right-click to drop the pick.",
        "Choose its action (hold RT for the action wheel). Pick another unit to switch, B to drop the pick.")]
    [TestCase("Click where to go - up to 6\". Each click is a turn point.", "Press A where to go - up to 6\". Each A press is a turn point.")]
    [TestCase("Space to confirm - hold the left button and drag to turn it - right-click to take the last point back.",
        "X to confirm - hold A and move to turn it - B to take the last point back.")]
    [TestCase("Drag any model to move it (Ctrl+click or Shift+drag picks several) - Space when done.",
        "Hold A and move any model to move it (hold View + A picks several) - X when done.")]
    [TestCase("Save, load, settings, concede or leave (Esc).", "Save, load, settings, concede or leave (Menu).")]
    [TestCase("Empty - click a unit in the roster below, then + ADD (or double-click it).", "Empty - press A on a unit in the roster below, then + ADD (or press A twice).")]
    public void KeyboardWords_BecomeTheControllersButtons(string keyboard, string pad)
    {
        Assert.That(PromptWords.ForPad(keyboard, Xbox), Is.EqualTo(pad));
    }

    [Test]
    public void PlayStationPads_ReadTheirOwnButtonNames()
    {
        Assert.That(PromptWords.ForPad("Space to confirm - right-click to clear.", Ps), Is.EqualTo("Square to confirm - Circle to clear."));
    }

    [TestCase("Hold Alt to see every die.")]
    [TestCase("Spaceship Squadron")]
    [TestCase("Bane in Melee")]
    [TestCase("")]
    public void TextWithNoKeyboardWords_IsLeftAlone(string text)
    {
        Assert.That(PromptWords.ForPad(text, Xbox), Is.EqualTo(text));
    }
}
