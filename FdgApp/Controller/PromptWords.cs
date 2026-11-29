using System.Text.RegularExpressions;

namespace FdgRaylib.Controller;

/// <summary>The controller's button names to put into on-screen instructions (from the Pad.cs layout, so a remapped
/// button reads right, and in the pad's own words: "X" on Xbox, "Square" on PlayStation).</summary>
public sealed record PadNames(string Confirm, string Back, string Click, string Next, string Menu, string Wheel, string Box);

/// <summary>
/// Kai, 2026-11-29: "when the game detects keyboard input, show keyboard inputs ... when it detects controller input,
/// show the controller inputs ... nowhere does it say 'press X to confirm'". Every instruction on screen is written for
/// the keyboard and mouse ("Space to confirm - right-click to clear", "Confirm (Space)", "Click where to go"); while the
/// controller is in use the same text is shown with the controller's buttons instead. One translation for the whole game,
/// so no screen needs two sets of words. Pure text, tested in FdgRaylib.Tests PromptWordsTests.
/// </summary>
public static class PromptWords
{
    /// <summary>The text as a controller player should read it. Text with no keyboard or mouse words comes back unchanged.</summary>
    public static string ForPad(string text, PadNames n)
    {
        if (string.IsNullOrEmpty(text) || !Likely.IsMatch(text)) return text;
        string s = text;
        // Whole phrases first, before their words are swapped one by one.
        s = Regex.Replace(s, @"Ctrl\+click or Shift\+drag picks several", $"hold {n.Box} picks several");
        s = Regex.Replace(s, @"Ctrl\+click or Shift\+drag", $"hold {n.Box}");
        s = Regex.Replace(s, @"\(keys 1-4\)", $"(hold {n.Wheel} for the action wheel)", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\bKeys 1-4\b", $"Hold {n.Wheel} for the action wheel");
        s = Regex.Replace(s, @"\bkeys 1-4\b", $"hold {n.Wheel} for the action wheel");
        s = Regex.Replace(s, @"\bTab\b", n.Next);
        s = Regex.Replace(s, @"hold the left button and drag", $"hold {n.Click} and move");
        s = Regex.Replace(s, @"\bthe left button\b", n.Click);
        s = Regex.Replace(s, @"\b[Ll]eft-click\b", n.Click);
        s = Regex.Replace(s, @"\bdouble-click( it)?", $"press {n.Click} twice");
        s = Regex.Replace(s, @"\b[Rr]ight-click(ing)?\b", n.Back);
        s = Regex.Replace(s, @"\bSpace\b", n.Confirm);
        s = Regex.Replace(s, @"\bEsc\b", n.Menu);
        // "click" in its usual shapes: a noun ("each click"), then a verb.
        s = Regex.Replace(s, @"\b([Ee]ach|[Aa]|[Oo]ne|[Ee]very|[Tt]he) click\b", m => $"{m.Groups[1].Value} {n.Click} press");
        s = Regex.Replace(s, @"\b([Cc])lick on\b", m => Cap(m, $"press {n.Click} on"));
        s = Regex.Replace(s, @"\b([Cc])lick (to|where|elsewhere|again|inside|up to|\d)", m => Cap(m, $"press {n.Click} {m.Groups[2].Value}"));
        s = Regex.Replace(s, @"\b([Cc])licks?\b", m => Cap(m, $"press {n.Click} on"));
        s = Regex.Replace(s, @"\b([Dd])rag\b", m => Cap(m, $"hold {n.Click} and move"));
        return s;
    }

    private static readonly Regex Likely = new(@"[Cc]lick|\bSpace\b|\bEsc\b|\bTab\b|[Dd]rag\b|[Kk]eys 1-4|left button", RegexOptions.Compiled);

    private static string Cap(Match m, string text) => m.Groups[1].Value == "C" || m.Groups[1].Value == "D"
        ? char.ToUpperInvariant(text[0]) + text[1..] : text;
}
