namespace BazaarPlusPlus.Game.ChoiceGuide;

/// <summary>Breaks overlay lines that would be wider than a share of the window (at " · " joins).</summary>
public static class LineWrap
{
    public const double WindowShare = 0.9;

    public static string Wrap(string text, Func<string, float> width, float windowWidth)
    {
        var max = (float)(windowWidth * WindowShare);
        var output = new List<string>();
        foreach (var line in text.Split('\n'))
        {
            var current = string.Empty;
            foreach (var piece in line.Split(new[] { " · " }, StringSplitOptions.None))
            {
                var joined = current.Length == 0 ? piece : current + " · " + piece;
                if (current.Length > 0 && width(joined) > max)
                {
                    output.Add(current);
                    current = piece;
                }
                else
                    current = joined;
            }
            output.Add(current);
        }
        return string.Join("\n", output);
    }
}
