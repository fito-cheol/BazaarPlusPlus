#nullable enable

using System.Globalization;

namespace BazaarPlusPlus.Game.ChoiceGuide;

/// <summary>Facts the shop rule table is matched against (worked out in code).</summary>
public sealed record ShopFacts(
    bool Gold,
    bool Sample,
    bool Match,
    bool Similar,
    bool Passes,
    bool Priced,
    bool Afford,
    bool Room,
    string Econ,
    bool Next
);

public sealed record ShopRule(string Id, string Name, IReadOnlyDictionary<string, string> When, ShopActionKind Kind, string Basis);

/// <summary>
/// The shop suggestion rules (embedded shop-rules.txt): the first row whose filled cells all match
/// the facts wins (DMN "first" hit policy). Thresholds live in the same file. Calculations stay in
/// code; the table only picks the row.
/// </summary>
public sealed class ShopRules
{
    public static readonly string[] Columns = { "gold", "sample", "match", "similar", "passes", "priced", "afford", "room", "econ", "next" };
    public static readonly IReadOnlyDictionary<string, string[]> Values = new Dictionary<string, string[]>
    {
        ["gold"] = new[] { "Y", "N" },
        ["sample"] = new[] { "Y", "N" },
        ["match"] = new[] { "Y", "N" },
        ["similar"] = new[] { "Y", "N" },
        ["passes"] = new[] { "Y", "N" },
        ["priced"] = new[] { "Y", "N" },
        ["afford"] = new[] { "Y", "N" },
        ["room"] = new[] { "Y", "N" },
        ["econ"] = new[] { "none", "buy", "nofit" },
        ["next"] = new[] { "Y", "N" },
    };
    private static readonly string[] Required = { "minimum_percent", "last_economy_day", "save_margin", "nearest_count", "minimum_median_shared", "shop_minimum_median_shared", "hero_mix_weight" };

    private static readonly Lazy<(ShopRules? Rules, string? Error)> Embedded = new(() =>
    {
        try
        {
            using var stream = typeof(ShopRules).Assembly.GetManifestResourceStream("BazaarPlusPlus.ShopRules.txt");
            if (stream == null)
                return (null, "embedded table missing");
            using var reader = new StreamReader(stream);
            return (Parse(reader.ReadToEnd()), null);
        }
        catch (Exception error)
        {
            return (null, error.Message);
        }
    });

    /// <summary>The embedded table, or null when it cannot be read (see <see cref="Error"/>).</summary>
    public static ShopRules? Current => Embedded.Value.Rules;

    public static string? Error => Embedded.Value.Error;

    public IReadOnlyList<ShopRule> Rules { get; }

    public IReadOnlyDictionary<string, double> Thresholds { get; }

    private ShopRules(IReadOnlyList<ShopRule> rules, IReadOnlyDictionary<string, double> thresholds)
    {
        Rules = rules;
        Thresholds = thresholds;
    }

    public double Threshold(string name) => Thresholds[name];

    /// <summary>The same rules with one threshold changed (tools and tests compare settings).</summary>
    public ShopRules With(string name, double value) =>
        new(Rules, new Dictionary<string, double>(Thresholds.ToDictionary(p => p.Key, p => p.Value)) { [name] = value });

    /// <summary>The first matching rule, or null if none matches.</summary>
    public ShopRule? Pick(ShopFacts facts)
    {
        var values = Cells(facts);
        return Rules.FirstOrDefault(rule => rule.When.All(cell => values[cell.Key] == cell.Value));
    }

    public static IReadOnlyDictionary<string, string> Cells(ShopFacts f)
    {
        static string B(bool b) => b ? "Y" : "N";
        return new Dictionary<string, string>
        {
            ["gold"] = B(f.Gold),
            ["sample"] = B(f.Sample),
            ["match"] = B(f.Match),
            ["similar"] = B(f.Similar),
            ["passes"] = B(f.Passes),
            ["priced"] = B(f.Priced),
            ["afford"] = B(f.Afford),
            ["room"] = B(f.Room),
            ["econ"] = f.Econ,
            ["next"] = B(f.Next),
        };
    }

    /// <summary>Reads the table text; throws FormatException with the line on any invalid value.</summary>
    public static ShopRules Parse(string text)
    {
        var rules = new List<ShopRule>();
        var thresholds = new Dictionary<string, double>();
        string? section = null;
        string[]? header = null;
        var lineNo = 0;
        foreach (var raw in text.Split('\n'))
        {
            lineNo++;
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal))
                continue;
            if (line.StartsWith("[", StringComparison.Ordinal))
            {
                section = line;
                header = null;
                continue;
            }
            var cells = line.Split('|').Select(c => c.Trim()).ToArray();
            if (header == null)
            {
                header = cells;
                continue;
            }
            if (cells.Length != header.Length)
                throw new FormatException($"line {lineNo}: {cells.Length} cells, header has {header.Length}");
            string Cell(string name) =>
                Array.IndexOf(header, name) is var i and >= 0 ? cells[i] : throw new FormatException($"line {lineNo}: no column {name}");
            if (section == "[규칙]")
            {
                var when = new Dictionary<string, string>();
                foreach (var column in Columns)
                {
                    var value = Cell(column);
                    if (value.Length == 0)
                        continue;
                    if (!Values[column].Contains(value))
                        throw new FormatException($"line {lineNo}: {column} = '{value}'");
                    when[column] = value;
                }
                if (!Enum.TryParse<ShopActionKind>(Cell("추천"), out var kind))
                    throw new FormatException($"line {lineNo}: 추천 = '{Cell("추천")}'");
                var id = Cell("id");
                if (id.Length == 0 || rules.Any(r => r.Id == id))
                    throw new FormatException($"line {lineNo}: id '{id}' empty or repeated");
                rules.Add(new ShopRule(id, Cell("이름"), when, kind, Cell("근거")));
            }
            else if (section == "[기준]")
            {
                if (!double.TryParse(Cell("값"), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || value < 0)
                    throw new FormatException($"line {lineNo}: 값 = '{Cell("값")}'");
                thresholds[Cell("이름")] = value;
            }
            else
                throw new FormatException($"line {lineNo}: outside a section");
        }
        if (rules.Count == 0)
            throw new FormatException("no rules");
        foreach (var name in Required)
            if (!thresholds.ContainsKey(name))
                throw new FormatException("missing threshold " + name);
        if (thresholds["save_margin"] > 1)
            throw new FormatException("save_margin above 1");
        return new ShopRules(rules, thresholds);
    }
}
