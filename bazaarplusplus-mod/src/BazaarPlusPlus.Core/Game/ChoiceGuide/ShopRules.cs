#nullable enable

using System.Globalization;

namespace BazaarPlusPlus.Game.ChoiceGuide;

/// <summary>Facts the shop rule table is matched against (worked out in code).</summary>
public sealed record ShopFacts(
    bool Gold,
    bool Sample,
    bool Cards,
    bool Match,
    bool Similar,
    bool Share,
    bool Hero,
    bool Priced,
    bool Afford,
    bool Room,
    string Econ,
    bool Next,
    string Merge = "none"
);

/// <summary>Facts the encounter rules ([만남 규칙]) are matched against.</summary>
/// <param name="Monsters">Every candidate is a monster.</param>
/// <param name="Better">The best item chance is above 0 and at least the next-shop average.</param>
/// <param name="Close">The two best item chances differ by less than encounter_close.</param>
/// <param name="Worse">The best item chance is 0 (no wanted card the gold buys) or below the next-shop average.</param>
/// <param name="Economy">An event gives fixed gold or income and takes no income.</param>
public sealed record EncounterChoiceFacts(bool Monsters, bool Better, bool Close, bool Worse, bool Economy);

public sealed record EncounterRule(string Id, string Name, IReadOnlyDictionary<string, string> When, EncounterChoiceKind Kind, string Basis);

public sealed record ShopRule(string Id, string Name, IReadOnlyDictionary<string, string> When, ShopActionKind Kind, string Basis);

/// <summary>
/// The shop suggestion rules (embedded shop-rules.txt): the first row whose filled cells all match
/// the facts wins (DMN "first" hit policy). Thresholds live in the same file. Calculations stay in
/// code; the table only picks the row.
/// </summary>
public sealed class ShopRules
{
    public static readonly string[] Columns = { "gold", "sample", "cards", "match", "similar", "share", "hero", "priced", "afford", "room", "merge", "econ", "next" };
    public static readonly IReadOnlyDictionary<string, string[]> Values = new Dictionary<string, string[]>
    {
        ["gold"] = new[] { "Y", "N" },
        ["sample"] = new[] { "Y", "N" },
        ["cards"] = new[] { "Y", "N" },
        ["match"] = new[] { "Y", "N" },
        ["similar"] = new[] { "Y", "N" },
        ["share"] = new[] { "Y", "N" },
        ["hero"] = new[] { "Y", "N" },
        ["priced"] = new[] { "Y", "N" },
        ["afford"] = new[] { "Y", "N" },
        ["room"] = new[] { "Y", "N" },
        ["merge"] = new[] { "none", "buy", "short" },
        ["econ"] = new[] { "none", "buy", "nofit" },
        ["next"] = new[] { "Y", "N" },
    };
    private static readonly string[] Required = { "last_economy_day", "save_shops", "save_chance", "nearest_count", "minimum_median_shared", "shop_minimum_median_shared", "hero_mix_weight" };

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

    /// <summary>Buy threshold by owned card kinds: (from, to, percent; null = no suggestion).</summary>
    public IReadOnlyList<(int From, int To, double? Percent)> BuyBands { get; }

    public IReadOnlyList<EncounterRule> EncounterRules { get; private set; } = Array.Empty<EncounterRule>();

    public static readonly string[] EncounterColumns = { "monsters", "better", "close", "worse", "econ" };

    /// <summary>The first matching encounter rule, or null if none matches.</summary>
    public EncounterRule? PickEncounter(EncounterChoiceFacts facts)
    {
        static string B(bool b) => b ? "Y" : "N";
        var values = new Dictionary<string, string> { ["monsters"] = B(facts.Monsters), ["better"] = B(facts.Better), ["close"] = B(facts.Close), ["worse"] = B(facts.Worse), ["econ"] = B(facts.Economy) };
        return EncounterRules.FirstOrDefault(rule => rule.When.All(cell => values[cell.Key] == cell.Value));
    }

    private ShopRules(IReadOnlyList<ShopRule> rules, IReadOnlyDictionary<string, double> thresholds, IReadOnlyList<(int, int, double?)> bands)
    {
        Rules = rules;
        Thresholds = thresholds;
        BuyBands = bands;
    }

    /// <summary>The share of the closest builds the top card needs, for this many owned card kinds (null: none).</summary>
    public double? BuyThreshold(int ownedKinds) =>
        BuyBands.FirstOrDefault(b => ownedKinds >= b.From && ownedKinds <= b.To) is var band && band != default ? band.Percent : null;

    /// <summary>The same rules with other buy bands (tools and tests compare settings).</summary>
    public ShopRules WithBands(params (int From, int To, double? Percent)[] bands) => new(Rules, Thresholds, bands) { EncounterRules = EncounterRules };

    public double Threshold(string name) => Thresholds[name];

    /// <summary>The same rules with one threshold changed (tools and tests compare settings).</summary>
    public ShopRules With(string name, double value) =>
        new(Rules, new Dictionary<string, double>(Thresholds.ToDictionary(p => p.Key, p => p.Value)) { [name] = value }, BuyBands) { EncounterRules = EncounterRules };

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
            ["cards"] = B(f.Cards),
            ["match"] = B(f.Match),
            ["similar"] = B(f.Similar),
            ["share"] = B(f.Share),
            ["hero"] = B(f.Hero),
            ["priced"] = B(f.Priced),
            ["afford"] = B(f.Afford),
            ["room"] = B(f.Room),
            ["merge"] = f.Merge,
            ["econ"] = f.Econ,
            ["next"] = B(f.Next),
        };
    }

    /// <summary>Reads the table text; throws FormatException with the line on any invalid value.</summary>
    public static ShopRules Parse(string text)
    {
        var rules = new List<ShopRule>();
        var thresholds = new Dictionary<string, double>();
        var bands = new List<(int, int, double?)>();
        var encounterRules = new List<EncounterRule>();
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
            else if (section == "[만남 규칙]")
            {
                var when = new Dictionary<string, string>();
                foreach (var column in EncounterColumns)
                {
                    var value = Cell(column);
                    if (value.Length == 0)
                        continue;
                    if (value is not ("Y" or "N"))
                        throw new FormatException($"line {lineNo}: {column} = '{value}'");
                    when[column] = value;
                }
                if (!Enum.TryParse<EncounterChoiceKind>(Cell("추천"), out var kind) || kind == EncounterChoiceKind.Unknown)
                    throw new FormatException($"line {lineNo}: 추천 = '{Cell("추천")}'");
                var id = Cell("id");
                if (id.Length == 0 || rules.Any(r => r.Id == id) || encounterRules.Any(r => r.Id == id))
                    throw new FormatException($"line {lineNo}: id '{id}' empty or repeated");
                encounterRules.Add(new EncounterRule(id, Cell("이름"), when, kind, Cell("근거")));
            }
            else if (section == "[기준]")
            {
                if (!double.TryParse(Cell("값"), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || value < 0)
                    throw new FormatException($"line {lineNo}: 값 = '{Cell("값")}'");
                thresholds[Cell("이름")] = value;
            }
            else if (section == "[사기 기준]")
            {
                if (!int.TryParse(Cell("가진 카드 최소"), NumberStyles.None, CultureInfo.InvariantCulture, out var from)
                    || !int.TryParse(Cell("최대"), NumberStyles.None, CultureInfo.InvariantCulture, out var to)
                    || to < from)
                    throw new FormatException($"line {lineNo}: card range");
                double? percent = null;
                if (Cell("기준") != "-")
                {
                    if (!double.TryParse(Cell("기준"), NumberStyles.Float, CultureInfo.InvariantCulture, out var p) || p <= 0 || p > 100)
                        throw new FormatException($"line {lineNo}: 기준 = '{Cell("기준")}'");
                    percent = p;
                }
                bands.Add((from, to, percent));
            }
            else
                throw new FormatException($"line {lineNo}: outside a section");
        }
        if (rules.Count == 0)
            throw new FormatException("no rules");
        foreach (var name in Required)
            if (!thresholds.ContainsKey(name))
                throw new FormatException("missing threshold " + name);
        if (thresholds["save_chance"] > 1)
            throw new FormatException("save_chance above 1");
        if (thresholds["save_shops"] < 1 || thresholds["save_shops"] != Math.Floor(thresholds["save_shops"]))
            throw new FormatException("save_shops must be a whole number of shops");
        // Bands must cover 0 upward without gaps or overlaps.
        var next = 0;
        foreach (var (from, to, _) in bands.OrderBy(b => b.Item1))
        {
            if (from != next)
                throw new FormatException($"buy bands: gap or overlap at {next}");
            next = to + 1;
        }
        if (bands.Count == 0 || next <= 99)
            throw new FormatException("buy bands must reach 99 cards");
        return new ShopRules(rules, thresholds, bands) { EncounterRules = encounterRules };
    }
}
