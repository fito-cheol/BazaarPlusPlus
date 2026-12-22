namespace BazaarPlusPlus.Game.ChoiceGuide;

/// <summary>What the shop overlay draws in a frame: the suggestion line and the card badges are independent.</summary>
public enum OverlayDrawKind
{
    None,
    LineOnly,
    BadgesOnly,
    Both,
}

public static class OverlayDraw
{
    /// <summary>A line is drawn even with no badges (few owned cards, hero-wide basis); badges without a line too.</summary>
    public static OverlayDrawKind Decide(string? line, int badges) =>
        (!string.IsNullOrEmpty(line), badges > 0) switch
        {
            (true, true) => OverlayDrawKind.Both,
            (true, false) => OverlayDrawKind.LineOnly,
            (false, true) => OverlayDrawKind.BadgesOnly,
            _ => OverlayDrawKind.None,
        };

    /// <summary>Log name of a draw kind ("line_only" ...).</summary>
    public static string Code(OverlayDrawKind kind) =>
        kind switch
        {
            OverlayDrawKind.LineOnly => "line_only",
            OverlayDrawKind.BadgesOnly => "badges_only",
            OverlayDrawKind.Both => "line_and_badges",
            _ => "none",
        };
}
