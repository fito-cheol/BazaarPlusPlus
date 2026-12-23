#nullable enable

using Newtonsoft.Json.Linq;

namespace BazaarPlusPlus.Game.ChoiceGuide;

/// <summary>Run facts a merchant's group prerequisites can ask about.</summary>
/// <param name="Heroes">Every name the hero goes by in card data (e.g. "TheDragons" and "Hero8").</param>
/// <param name="Day">The day the prerequisites are checked for.</param>
/// <param name="Skills">The player's skill template ids.</param>
/// <param name="Items">The player's board and stash item template ids.</param>
public sealed record MerchantState(
    IReadOnlyCollection<string> Heroes,
    int Day,
    IReadOnlyCollection<Guid> Skills,
    IReadOnlyCollection<Guid> Items
);

public enum MerchantPoolKind
{
    /// <summary>The encounter does not sell items.</summary>
    NotShop,

    /// <summary>A shop whose offer cannot be worked out (an unsupported rule): no odds.</summary>
    Unknown,

    Shop,
}

/// <summary>Encounter card facts from the data: its type, whether the pick is free, and the amounts it names.</summary>
public sealed record EncounterFacts(
    string? Type,
    bool Free,
    int? Experience,
    int? CombatGold,
    int? CombatExperience,
    int? Limit
)
{
    /// <summary>RerollRules of the selection (merchants): allowed rerolls, first cost, cost increase.</summary>
    public int Rerolls { get; init; }

    public int RerollCost { get; init; }

    public int RerollIncrease { get; init; }

    /// <summary>The card data's own description text (English in the data file).</summary>
    public string? Description { get; init; }
}

/// <summary>
/// What one encounter card (an event or one of its steps) does when picked, read from its abilities:
/// fixed gold, income and max health, and whether it upgrades or enchants cards. Amounts that are not
/// a fixed number in the data are not read (left at 0, <see cref="Unread"/> set).
/// </summary>
public sealed record EncounterEffect(
    Guid Card,
    int Gold,
    int Income,
    int IncomeLoss,
    int MaxHealth,
    bool Upgrade,
    bool UpgradeAny,
    bool Enchant,
    bool Unread
)
{
    /// <summary>Fixed experience from the card's abilities (not ExperienceAwardUponSelection).</summary>
    public int Experience { get; init; }

    /// <summary>The attribute change lasts only until the end of the day (Duration UntilEndOfDay: Jules' Cafe Relax).</summary>
    public bool Today { get; init; }

    /// <summary>Fixed health regeneration from the abilities (Regenerative Tincture).</summary>
    public int HealthRegen { get; init; }

    /// <summary>Amounts that scale with a player attribute (Snack Time: max health + Level × 20).</summary>
    public IReadOnlyList<ScaledAmount> Scaled { get; init; } = Array.Empty<ScaledAmount>();

    /// <summary>Card ids an ability spawns or deals from a fixed id list (Gumball Machine: four gumballs).</summary>
    public IReadOnlyList<Guid> SpawnedCards { get; init; } = Array.Empty<Guid>();

    /// <summary>The pick turns one of my cards into a random card (TActionCardTransform: Mandala).</summary>
    public bool Transform { get; init; }

    /// <summary>Action types in the abilities that are not read (for counting why an event shows no facts).</summary>
    public IReadOnlyList<string> OtherActions { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Target attribute (Gold, Income, HealthMax, Experience) changes by Sign × round(Source attribute × Factor + Add).
/// Resolved against the player's attributes when they are known; otherwise shown as "value unknown".
/// </summary>
public sealed record ScaledAmount(
    string Target,
    int Sign,
    string Source,
    double Factor,
    double Add,
    bool Round
)
{
    public int? Resolve(IReadOnlyDictionary<string, int>? attributes)
    {
        if (attributes == null || !attributes.TryGetValue(Source, out var v))
            return null;
        var x = v * Factor + Add;
        return Sign * (int)(Round ? Math.Round(x, MidpointRounding.AwayFromZero) : Math.Floor(x));
    }
}

/// <summary>An encounter that offers upgraded copies of the player's own cards (Grandmaster: skills, Bronze-Gold, up to 2).</summary>
public sealed record UpgradeOffer(string CardType, int MaxShown, IReadOnlyList<string> FromTiers);

/// <summary>Cards an encounter hands out (Kind Shop = items), or its skills; Unknown with the rule it could not read.</summary>
public sealed record GiftResult(
    MerchantPoolKind Kind,
    IReadOnlyList<MerchantCard> Cards,
    IReadOnlyList<Guid> Skills,
    string? Reason = null
);

public sealed record MerchantPoolResult(
    MerchantPoolKind Kind,
    IReadOnlyList<MerchantGroup> Groups,
    string? Reason = null
);

/// <summary>
/// Works out what a merchant can offer from the card data: its spawn groups with prerequisites
/// applied, each group's item cards and the tiers they can come at. Any rule it does not know makes
/// the merchant Unknown rather than a guess. Cards are read one at a time (<see cref="Add"/>) and
/// only the few facts it needs are kept, so the full card JSON is never held. JSON nulls are
/// treated as missing everywhere. Checked against recorded shops: 854 of 854 offered cards were
/// inside the worked-out list.
/// </summary>
public sealed class MerchantPool
{
    private static readonly string[] TierNames = { "Bronze", "Silver", "Gold", "Diamond" };

    private sealed record Item(
        string? Size,
        string[] Heroes,
        string[] Tags,
        string[] HiddenTags,
        int StartTier,
        int[] Tiers,
        int?[] OwnPrice
    )
    {
        public int?[] OwnSell { get; init; } = new int?[4];
    }

    private readonly Dictionary<Guid, Item> _items = new();
    private readonly Dictionary<Guid, (string[] Tags, string[] HiddenTags)> _tags = new();
    private readonly Dictionary<Guid, JObject> _contexts = new();
    private readonly Dictionary<Guid, EncounterFacts> _encounters = new();
    private readonly HashSet<Guid> _skills = new();
    private readonly Dictionary<Guid, EncounterEffect> _effects = new();
    private readonly Dictionary<Guid, UpgradeOffer> _upgradeOffers = new();
    private readonly Dictionary<Guid, JObject> _skillData = new();
    private readonly HashSet<Guid> _itemCards = new();
    private readonly Dictionary<Guid, (string? Size, JObject? Tiers)> _itemData = new();
    private readonly Dictionary<Guid, string> _combatNames = new();
    private readonly Dictionary<string, (Guid Card, int Tier, bool Skill)[]> _monsterLoot = new(
        StringComparer.Ordinal
    );
    private readonly Dictionary<Guid, Guid[]> _steps = new();
    private readonly Dictionary<(Guid Encounter, Guid Step), JObject[]> _stepPrerequisites = new();
    private readonly Dictionary<string, string> _strings = new(StringComparer.Ordinal);
    private readonly int?[,] _standard = new int?[3, 4];
    private readonly int?[,] _standardSell = new int?[3, 4];

    /// <param name="standardPrices">The game mode's StandardPrices (ItemBuyPrices by size and tier).</param>
    public MerchantPool(JToken? standardPrices = null)
    {
        var sizes = new[] { "Small", "Medium", "Large" };
        for (var s = 0; s < 3; s++)
        for (var t = 0; t < 4; t++)
        {
            _standard[s, t] = Int(
                Child(Child(Child(standardPrices, "ItemBuyPrices"), sizes[s]), TierNames[t])
            );
            _standardSell[s, t] = Int(
                Child(Child(Child(standardPrices, "ItemSellPrices"), sizes[s]), TierNames[t])
            );
        }
    }

    /// <summary>Builds a pool from parsed cards (tests and tools).</summary>
    public MerchantPool(IReadOnlyDictionary<Guid, JObject> cards, JToken? standardPrices = null)
        : this(standardPrices)
    {
        foreach (var pair in cards)
            Add(pair.Key, pair.Value);
    }

    public int ItemCount => _items.Count;

    public int MerchantCount => _contexts.Count;

    /// <summary>Null-safe child access: a JSON null is a JValue, not a C# null, and counts as missing.</summary>
    public static JToken? Child(JToken? token, string key) =>
        token is JObject o && o.TryGetValue(key, out var v) && v.Type != JTokenType.Null ? v : null;

    private static string? Str(JToken? token) =>
        token is JValue { Type: JTokenType.String } v ? (string?)v : null;

    private static int? Int(JToken? token) =>
        token is JValue { Type: JTokenType.Integer or JTokenType.Float } v
            ? (int)Convert.ToDouble(v.Value, System.Globalization.CultureInfo.InvariantCulture)
            : null;

    private static double? Num(JToken? token) =>
        token is JValue { Type: JTokenType.Integer or JTokenType.Float } v
            ? Convert.ToDouble(v.Value, System.Globalization.CultureInfo.InvariantCulture)
            : null;

    private static bool Bool(JToken? token) =>
        token is JValue { Type: JTokenType.Boolean } v && (bool)v;

    private static IEnumerable<JObject> Objects(JToken? token) =>
        token is JArray a ? a.OfType<JObject>() : Enumerable.Empty<JObject>();

    private static IEnumerable<string> Strings(JToken? token) =>
        token is JArray a
            ? a.OfType<JValue>().Where(v => v.Type == JTokenType.String).Select(v => (string)v!)
            : Enumerable.Empty<string>();

    private string[] Interned(JToken? token) =>
        Strings(token)
            .Select(s => _strings.TryGetValue(s, out var x) ? x : _strings[s] = s)
            .ToArray();

    public static int TierIndex(string? name) => Array.IndexOf(TierNames, name);

    private static void StripNulls(JContainer token)
    {
        foreach (
            var property in token
                .DescendantsAndSelf()
                .OfType<JProperty>()
                .Where(p => p.Value.Type == JTokenType.Null)
                .ToList()
        )
            property.Remove();
    }

    /// <summary>Keeps what the pools need from one card, then lets the JSON go.</summary>
    /// <summary>What each skill asks of the player's items (skill choice screens).</summary>
    public SkillConditions SkillConditions { get; } = new();

    public void Add(Guid id, JObject card)
    {
        SkillConditions.Add(id, card);
        _tags[id] = (Interned(Child(card, "Tags")), Interned(Child(card, "HiddenTags")));
        if (
            Str(Child(card, "$type")) == "TCardItem"
            && Str(Child(card, "SpawningEligibility")) == "Always"
        )
        {
            var start = Math.Max(0, TierIndex(Str(Child(card, "StartingTier"))));
            var tiers = Child(card, "Tiers") as JObject;
            var listed =
                tiers
                    ?.Properties()
                    .Where(p => p.Value.Type != JTokenType.Null)
                    .Select(p => TierIndex(p.Name))
                    .Where(t => t >= start)
                    .OrderBy(t => t)
                    .ToArray()
                ?? Array.Empty<int>();
            var prices = new int?[4];
            var sells = new int?[4];
            int? price = null,
                sell = null;
            for (var t = 0; t < 4; t++)
            {
                prices[t] = price =
                    Int(Child(Child(Child(tiers, TierNames[t]), "Attributes"), "BuyPrice"))
                    ?? price;
                sells[t] = sell =
                    Int(Child(Child(Child(tiers, TierNames[t]), "Attributes"), "SellPrice"))
                    ?? sell;
            }
            _items[id] = new Item(
                Str(Child(card, "Size")) is { } size ? string.Intern(size) : null,
                Interned(Child(card, "Heroes")),
                _tags[id].Tags,
                _tags[id].HiddenTags,
                start,
                listed,
                prices
            )
            {
                OwnSell = sells,
            };
        }
        var type = Str(Child(card, "$type"));
        if (type == "TCardEncounterCombat" && Str(Child(card, "InternalName")) is { } combatName)
            _combatNames[id] = combatName;
        if (type == "TCardItem")
        {
            _itemCards.Add(id);
            // Tier attributes and size, for the power estimate of an item (PowerEstimate.ItemCard).
            _itemData[id] = (Str(Child(card, "Size")), card["Tiers"] as JObject);
        }
        if (type == "TCardSkill")
        {
            _skills.Add(id);
            // Auras, abilities and tier attributes, for the power estimate of a skill upgrade (PowerEstimate).
            var keep = new JObject();
            foreach (var k in new[] { "Auras", "Abilities", "Tiers", "StartingTier" })
                if (card[k] is { } v && v.Type != JTokenType.Null)
                    keep[k] = v.DeepClone();
            _skillData[id] = keep;
        }
        if (type != null && type.StartsWith("TCardEncounter", StringComparison.Ordinal))
        {
            var rules = Child(Child(card, "SelectionContext"), "Rules");
            var reroll = Child(rules, "RerollRules");
            _encounters[id] = new EncounterFacts(
                Str(Child(card, "Type")),
                Bool(Child(rules, "SelectionIsFree")),
                Int(Child(card, "ExperienceAwardUponSelection")),
                Int(Child(card, "RewardCombatGold")),
                Int(Child(card, "RewardCombatXp")),
                Int(
                    Child(
                        Child(Child(Child(card, "SelectionContext"), "SpawnContext"), "Limit"),
                        "Value"
                    )
                )
            )
            {
                Rerolls = Int(Child(reroll, "TotalAllowedRerolls")) ?? 0,
                RerollCost = Int(Child(reroll, "StartingCost")) ?? 0,
                RerollIncrease = Int(Child(reroll, "CostIncrease")) ?? 0,
                Description = Str(Child(Child(Child(card, "Localization"), "Description"), "Text")),
            };
            _effects[id] = Effect(id, card);
            if (ReadUpgradeOffer(card) is { } offer)
                _upgradeOffers[id] = offer;
            foreach (
                var g in Objects(
                    Child(Child(Child(card, "SelectionContext"), "SpawnContext"), "Groups")
                )
            )
            foreach (
                var f in Objects(Child(g, "Filters"))
                    .Where(f => Str(Child(f, "$type")) == "TSpawnFilterIdList")
            )
            foreach (var t in Strings(Child(f, "Ids")))
                if (Guid.TryParse(t, out var stepId))
                    _stepPrerequisites[(id, stepId)] = Objects(Child(g, "Prerequisites")).ToArray();
            _steps[id] = Objects(
                    Child(Child(Child(card, "SelectionContext"), "SpawnContext"), "Groups")
                )
                .SelectMany(g => Objects(Child(g, "Filters")))
                .Where(f => Str(Child(f, "$type")) == "TSpawnFilterIdList")
                .SelectMany(f => Strings(Child(f, "Ids")))
                .Select(t => Guid.TryParse(t, out var g) ? g : Guid.Empty)
                .Where(g => g != Guid.Empty)
                .ToArray();
        }
        if (Child(Child(card, "SelectionContext"), "SpawnContext") is JObject context)
        {
            var copy = (JObject)context.DeepClone();
            StripNulls(copy);
            _contexts[id] = copy;
        }
    }

    /// <summary>The card's own BuyPrice where it sets one, else the game mode's standard price.</summary>
    public int? BuyPrice(Guid card, int tier)
    {
        if (!_items.TryGetValue(card, out var item) || tier < 0 || tier >= 4)
            return null;
        var size = item.Size switch
        {
            "Small" => 0,
            "Medium" => 1,
            "Large" => 2,
            _ => -1,
        };
        return item.OwnPrice[tier] ?? (size >= 0 ? _standard[size, tier] : null);
    }

    /// <summary>The card's own SellPrice where it sets one, else the game mode's standard sell price.</summary>
    public int? SellPrice(Guid card, int tier)
    {
        if (!_items.TryGetValue(card, out var item) || tier < 0 || tier >= 4)
            return null;
        var size = item.Size switch
        {
            "Small" => 0,
            "Medium" => 1,
            "Large" => 2,
            _ => -1,
        };
        return item.OwnSell[tier] ?? (size >= 0 ? _standardSell[size, tier] : null);
    }

    // Enchanters and upgraders pick among the player's own items: not a shop.
    private sealed class NotShopRule : Exception { }

    private sealed class UnknownRule : Exception
    {
        public UnknownRule(string rule)
            : base(rule) { }
    }

    public MerchantPoolResult Resolve(Guid merchant, MerchantState state)
    {
        if (!_contexts.TryGetValue(merchant, out var context))
            return new MerchantPoolResult(MerchantPoolKind.NotShop, Array.Empty<MerchantGroup>());
        try
        {
            if (Str(Child(context, "$type")) != "TSpawnContextQuery")
                throw new UnknownRule(Str(Child(context, "$type")) ?? "context");
            var groups = new List<MerchantGroup>();
            var anyItem = false;
            foreach (var group in Objects(Child(context, "Groups")))
            {
                if (!Objects(Child(group, "Prerequisites")).All(p => Prerequisite(p, state)))
                    continue;
                var behaviors = Objects(Child(group, "Behaviors"))
                    .Select(b => Str(Child(b, "$type")))
                    .ToArray();
                if (behaviors.Contains("TSpawnBehaviorTier"))
                    throw new UnknownRule("TSpawnBehaviorTier");
                var ignoreHero = behaviors.Contains("TSpawnBehaviorIgnoreHero");
                var ids = new HashSet<Guid>();
                foreach (var filter in Objects(Child(group, "Filters")))
                {
                    switch (Str(Child(filter, "$type")))
                    {
                        case "TSpawnFilterIdList":
                            foreach (var id in Strings(Child(filter, "Ids")))
                                if (Guid.TryParse(id, out var guid) && _items.ContainsKey(guid))
                                    ids.Add(guid);
                            break;
                        case "TSpawnFilterQuery":
                            if (Child(filter, "Constraints") is not JObject constraints)
                                throw new UnknownRule("query");
                            if (!Mentions(constraints, "Item"))
                                break;
                            anyItem = true;
                            foreach (var pair in _items)
                                if (
                                    (ignoreHero || pair.Value.Heroes.Any(state.Heroes.Contains))
                                    && Matches(constraints, pair.Value)
                                )
                                    ids.Add(pair.Key);
                            break;
                        case "TSpawnFilterUpgrade":
                            throw new NotShopRule();
                        default:
                            throw new UnknownRule(Str(Child(filter, "$type")) ?? "filter");
                    }
                }
                anyItem |= ids.Count > 0;
                groups.Add(
                    new MerchantGroup(
                        Num(Child(group, "RandomWeight")) ?? 0,
                        ids.Select(id => new MerchantCard(id, _items[id].Tiers)
                            {
                                StartTier = _items[id].StartTier,
                            })
                            .ToArray()
                    )
                );
            }
            if (!anyItem)
                return new MerchantPoolResult(
                    MerchantPoolKind.NotShop,
                    Array.Empty<MerchantGroup>()
                );
            // No random weights: an event that lays out fixed choices in order, not a merchant.
            return groups.Sum(g => g.Weight) > 0
                ? new MerchantPoolResult(MerchantPoolKind.Shop, groups)
                : new MerchantPoolResult(MerchantPoolKind.NotShop, Array.Empty<MerchantGroup>());
        }
        catch (NotShopRule)
        {
            return new MerchantPoolResult(MerchantPoolKind.NotShop, Array.Empty<MerchantGroup>());
        }
        catch (UnknownRule rule)
        {
            return new MerchantPoolResult(
                MerchantPoolKind.Unknown,
                Array.Empty<MerchantGroup>(),
                rule.Message
            );
        }
    }

    /// <summary>What the card data says about an encounter (null: not an encounter card).</summary>
    public EncounterFacts? Encounter(Guid id) =>
        _encounters.TryGetValue(id, out var facts) ? facts : null;

    public bool IsSkill(Guid id) => _skills.Contains(id);

    /// <summary>Whether the encounter's offer can hold skills: a card-type constraint naming Skill, or an id list with a skill.</summary>
    public bool OffersSkills(Guid encounter)
    {
        if (!_contexts.TryGetValue(encounter, out var context))
            return false;
        return context
            .Descendants()
            .OfType<JObject>()
            .Any(o =>
                (
                    Str(Child(o, "$type")) == "ConstraintCardType"
                    && Strings(Child(o, "Types")).Contains("Skill")
                )
                || (
                    Str(Child(o, "$type")) == "TSpawnFilterIdList"
                    && Strings(Child(o, "Ids"))
                        .Any(t => Guid.TryParse(t, out var g) && _skills.Contains(g))
                )
            );
    }

    /// <summary>
    /// The cards an encounter that hands out cards (not a merchant) can show, with the tiers each can
    /// come at. Every candidate counts equally: the data gives no weights. Items: Kind Shop with one
    /// group; skills only: NotShop with the skill ids in <see cref="GiftResult.Skills"/>. Any rule it
    /// does not know gives Unknown. Merchants keep using <see cref="Resolve"/>, unchanged.
    /// </summary>
    public GiftResult Gift(Guid encounter, MerchantState state)
    {
        if (!_contexts.TryGetValue(encounter, out var context))
            return new GiftResult(
                MerchantPoolKind.NotShop,
                Array.Empty<MerchantCard>(),
                Array.Empty<Guid>()
            );
        try
        {
            if (Str(Child(context, "$type")) != "TSpawnContextQuery")
                throw new UnknownRule(Str(Child(context, "$type")) ?? "context");
            var cards = new Dictionary<Guid, int[]>();
            var skills = new HashSet<Guid>();
            var outer = Objects(Child(context, "Behaviors")).ToArray();
            foreach (var group in Objects(Child(context, "Groups")))
            {
                if (!Objects(Child(group, "Prerequisites")).All(p => Prerequisite(p, state)))
                    continue;
                var behaviors = outer.Concat(Objects(Child(group, "Behaviors"))).ToArray();
                int[]? onlyTiers = null;
                var heroes = new HashSet<string>(state.Heroes);
                var ignoreHero = false;
                foreach (var behavior in behaviors)
                {
                    switch (Str(Child(behavior, "$type")))
                    {
                        case "TSpawnBehaviorTier":
                            if (Bool(Child(behavior, "IsNot")))
                                throw new UnknownRule("tier IsNot");
                            onlyTiers = Strings(Child(behavior, "Tiers"))
                                .Select(TierIndex)
                                .Where(t => t >= 0)
                                .ToArray();
                            break;
                        case "TSpawnBehaviorIncludeCommonAndHero":
                            heroes.Add("Common");
                            break;
                        case "TSpawnBehaviorIgnoreHero":
                            ignoreHero = true;
                            break;
                        case "TSpawnBehaviorIgnoreTierTable":
                        // Duplicates allowed: the same cards can come, the set does not change (gifts only).
                        case "TSpawnBehaviorAllowDuplicates":
                        case "TSpawnBehaviorAllowPlayerDuplicates":
                            break;
                        case var other:
                            throw new UnknownRule(other ?? "behavior");
                    }
                }
                void AddItem(Guid id)
                {
                    var tiers =
                        onlyTiers == null
                            ? _items[id].Tiers.ToArray()
                            : _items[id].Tiers.Intersect(onlyTiers).ToArray();
                    if (tiers.Length > 0)
                        cards[id] = cards.TryGetValue(id, out var have)
                            ? have.Union(tiers).ToArray()
                            : tiers;
                }
                foreach (var filter in Objects(Child(group, "Filters")))
                {
                    switch (Str(Child(filter, "$type")))
                    {
                        case "TSpawnFilterIdList":
                            foreach (var text in Strings(Child(filter, "Ids")))
                                if (Guid.TryParse(text, out var guid))
                                {
                                    if (_items.ContainsKey(guid))
                                        AddItem(guid);
                                    else if (_skills.Contains(guid))
                                        skills.Add(guid);
                                    else if (_encounters.ContainsKey(guid))
                                        throw new NotShopRule(); // Leads to further steps: an event.
                                    else
                                        throw new UnknownRule("id not an item or skill");
                                }
                            break;
                        case "TSpawnFilterQuery":
                            if (Child(filter, "Constraints") is not JObject constraints)
                                throw new UnknownRule("query");
                            if (!Mentions(constraints, "Item"))
                                throw new UnknownRule("query without items");
                            foreach (var pair in _items)
                                if (
                                    (ignoreHero || pair.Value.Heroes.Any(heroes.Contains))
                                    && Matches(constraints, pair.Value, gift: true)
                                )
                                    AddItem(pair.Key);
                            break;
                        default:
                            throw new UnknownRule(Str(Child(filter, "$type")) ?? "filter");
                    }
                }
            }
            if (cards.Count > 0 && skills.Count > 0)
                throw new UnknownRule("items and skills");
            if (cards.Count > 0)
                return new GiftResult(
                    MerchantPoolKind.Shop,
                    cards
                        .Select(p => new MerchantCard(p.Key, p.Value)
                        {
                            StartTier = _items[p.Key].StartTier,
                        })
                        .ToArray(),
                    Array.Empty<Guid>()
                );
            return new GiftResult(
                MerchantPoolKind.NotShop,
                Array.Empty<MerchantCard>(),
                skills.ToArray()
            );
        }
        catch (NotShopRule)
        {
            return new GiftResult(
                MerchantPoolKind.NotShop,
                Array.Empty<MerchantCard>(),
                Array.Empty<Guid>()
            );
        }
        catch (UnknownRule rule)
        {
            return new GiftResult(
                MerchantPoolKind.Unknown,
                Array.Empty<MerchantCard>(),
                Array.Empty<Guid>(),
                rule.Message
            );
        }
    }

    private static IEnumerable<JObject> Actions(JToken? action)
    {
        if (action is not JObject a)
            yield break;
        yield return a;
        foreach (var inner in Objects(Child(a, "Actions")))
        foreach (var x in Actions(inner))
            yield return x;
    }

    /// <summary>Item cards an event hands out from its selection list (Rest: seven drinks and Mystery Flavor), else empty.</summary>
    public IReadOnlyList<Guid> GivenItems(Guid encounter) =>
        _steps.TryGetValue(encounter, out var ids)
            ? ids.Where(_itemCards.Contains).ToArray()
            : Array.Empty<Guid>();

    /// <summary>An item's size slots (Small 1, Medium 2, Large 3) and its attributes at a tier (lower tiers carried up), or null.</summary>
    public (int Slots, Dictionary<string, double> Attributes)? ItemAt(Guid card, int tier)
    {
        if (!_itemData.TryGetValue(card, out var d))
            return null;
        var slots = d.Size switch
        {
            "Small" => 1,
            "Medium" => 2,
            "Large" => 3,
            _ => 0,
        };
        var names = new[] { "Bronze", "Silver", "Gold", "Diamond", "Legendary" };
        var attrs = new Dictionary<string, double>();
        for (var t = 0; t <= tier && t < names.Length; t++)
            if (d.Tiers?[names[t]]?["Attributes"] is JObject a)
                foreach (var p in a.Properties())
                    if (p.Value.Type is JTokenType.Integer or JTokenType.Float)
                        attrs[p.Name] = (double)p.Value;
        return slots == 0 ? null : (slots, attrs);
    }

    /// <summary>The item's starting tier (0 Bronze .. 3 Diamond) from its data, or 0 when unknown.</summary>
    public int StartTierOf(Guid card) =>
        _items.TryGetValue(card, out var item) && item.StartTier >= 0 ? item.StartTier
        : _itemData.TryGetValue(card, out var d)
        && d.Tiers?.Properties().FirstOrDefault() is { } first
            ? Array.IndexOf(new[] { "Bronze", "Silver", "Gold", "Diamond" }, first.Name) is var i
                && i >= 0
                    ? i
                : 0
        : 0;

    /// <summary>
    /// A monster from the monsters table: its hand items and skills with tiers. Linked to the combat encounter by
    /// InternalName (124 of 169 combat encounters match by name on 2026-12-23; the game's own link is not read).
    /// </summary>
    public void AddMonster(JObject monster)
    {
        if (Str(Child(monster, "InternalName")) is not { } name)
            return;
        var player = Child(monster, "Player");
        var names = new[] { "Bronze", "Silver", "Gold", "Diamond", "Legendary" };
        IEnumerable<(Guid, int, bool)> Read(JToken? list, bool skill) =>
            Objects(list)
                .Select(x =>
                    (
                        Guid.TryParse(Str(Child(x, "TemplateId")), out var g) ? g : Guid.Empty,
                        Array.IndexOf(names, Str(Child(x, "Tier"))),
                        skill
                    )
                )
                .Where(x => x.Item1 != Guid.Empty && x.Item2 >= 0);
        _monsterLoot[name] = Read(Child(Child(player, "Hand"), "Items"), false)
            .Concat(Read(Child(player, "Skills"), true))
            .ToArray();
    }

    /// <summary>The monster's items and skills (what a win can hand out), or empty when the monster is not linked.</summary>
    public IReadOnlyList<(Guid Card, int Tier, bool Skill)> MonsterLoot(Guid encounter)
    {
        if (!_combatNames.TryGetValue(encounter, out var name))
            return Array.Empty<(Guid, int, bool)>();
        if (_monsterLoot.TryGetValue(name, out var loot))
            return loot;
        // "Oasis Guardian (Silver)", "Anaconda (monster)": drop the tail and link only when exactly one monster matches.
        var bare = MonsterNameTail.Replace(name, string.Empty).Trim();
        var hits = _monsterLoot
            .Where(m =>
                string.Equals(
                    MonsterNameTail.Replace(m.Key, string.Empty).Trim(),
                    bare,
                    StringComparison.Ordinal
                )
            )
            .Take(2)
            .ToArray();
        return hits.Length == 1 ? hits[0].Value : Array.Empty<(Guid, int, bool)>();
    }

    private static readonly System.Text.RegularExpressions.Regex MonsterNameTail = new(
        @"\s*\((Bronze|Silver|Gold|Diamond|Legendary|monster)\)$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase
    );

    /// <summary>True when the card is an item card.</summary>
    public bool IsItem(Guid card) => _itemCards.Contains(card);

    /// <summary>A skill's auras, abilities and tier attributes as in the data (Auras, Abilities, Tiers), or null.</summary>
    public JObject? SkillData(Guid skill) => _skillData.TryGetValue(skill, out var d) ? d : null;

    /// <summary>A card's tags and hidden tags from the data.</summary>
    public (IReadOnlyList<string> Tags, IReadOnlyList<string> HiddenTags) TagsOf(Guid card) =>
        _tags.TryGetValue(card, out var t)
            ? (t.Tags, t.HiddenTags)
            : (Array.Empty<string>(), Array.Empty<string>());

    /// <summary>The encounter's upgraded copies of owned cards, or null (UpgradeOffer).</summary>
    public UpgradeOffer? Upgrades(Guid encounter) =>
        _upgradeOffers.TryGetValue(encounter, out var o) ? o : null;

    // Groups with a TSpawnFilterUpgrade: the card type, the tiers they take, the sum of their limits.
    private static UpgradeOffer? ReadUpgradeOffer(JObject card)
    {
        string? kind = null;
        var shown = 0;
        var tiers = new List<string>();
        foreach (
            var g in Objects(
                Child(Child(Child(card, "SelectionContext"), "SpawnContext"), "Groups")
            )
        )
        {
            var filters = Objects(Child(g, "Filters")).ToList();
            var up = filters.FirstOrDefault(f => Str(Child(f, "$type")) == "TSpawnFilterUpgrade");
            if (up == null)
                continue;
            kind ??= Str(Child(up, "CardType"));
            shown += Int(Child(Child(g, "Limit"), "Value")) ?? 1;
            foreach (var q in filters.Where(f => Str(Child(f, "$type")) == "TSpawnFilterQuery"))
            foreach (
                var c in Objects(Child(Child(q, "Constraints"), "Constraints"))
                    .Where(c => Str(Child(c, "$type")) == "ConstraintTier")
            )
                tiers.AddRange(Strings(Child(c, "Tiers")).Where(t => !tiers.Contains(t)));
        }
        return kind == null ? null : new UpgradeOffer(kind, shown, tiers);
    }

    private static EncounterEffect Effect(Guid id, JObject card)
    {
        int gold = 0,
            income = 0,
            loss = 0,
            health = 0,
            xp = 0,
            regen = 0;
        bool upgrade = false,
            any = false,
            enchant = false,
            unread = false;
        var scaled = new List<ScaledAmount>();
        var other = new List<string>();
        var today = false;
        var spawned = new List<Guid>();
        var transform = false;
        var abilities = Child(card, "Abilities") as JObject;
        foreach (
            var ability in abilities?.Properties().Select(p => p.Value).OfType<JObject>()
                ?? Enumerable.Empty<JObject>()
        )
        foreach (var action in Actions(Child(ability, "Action")))
        {
            var type = Str(Child(action, "$type"));
            if (
                type == "TActionPlayerModifyAttribute"
                && Str(Child(action, "AttributeType"))
                    is "Gold"
                        or "Income"
                        or "HealthMax"
                        or "Experience"
                        or "HealthRegen"
            )
            {
                if (Str(Child(Child(action, "Duration"), "DurationType")) == "UntilEndOfDay")
                    today = true;
                var sign =
                    Str(Child(action, "Operation")) == "Subtract" ? -1
                    : Str(Child(action, "Operation")) == "Add" ? 1
                    : 0;
                var valueNode = Child(action, "Value");
                if (
                    sign != 0
                    // Unscaled (Snack Time) and plain (Regenerative Tincture: Level x 3 regen) read alike; whether the
                    // plain one is scaled further in game is unconfirmed.
                    && Str(Child(valueNode, "$type"))
                        is "TReferenceValuePlayerAttributeUnscaled"
                            or "TReferenceValuePlayerAttribute"
                    && Str(Child(Child(valueNode, "Target"), "TargetMode")) == "Player"
                    && Str(Child(valueNode, "AttributeType")) is { } source
                )
                {
                    // Player attribute × fixed factor (Snack Time: Level × 20); any other modifier is not guessed.
                    var mod = Child(valueNode, "Modifier");
                    double factor = 1,
                        add = 0;
                    var round = true;
                    if (mod is JObject m)
                    {
                        var fixedValue =
                            Str(Child(Child(m, "Value"), "$type")) == "TFixedValue"
                                ? Num(Child(Child(m, "Value"), "Value"))
                                : null;
                        if (
                            fixedValue is not { } fv
                            || Str(Child(m, "ModifyMode")) is not ("Multiply" or "Add")
                        )
                        {
                            unread = true;
                            continue;
                        }
                        if (Str(Child(m, "ModifyMode")) == "Multiply")
                            factor = fv;
                        else
                            add = fv;
                        round = Bool(Child(m, "ShouldRound"));
                    }
                    scaled.Add(
                        new ScaledAmount(
                            Str(Child(action, "AttributeType"))!,
                            sign,
                            source,
                            factor,
                            add,
                            round
                        )
                    );
                    continue;
                }
                var value =
                    Str(Child(valueNode, "$type")) == "TFixedValue"
                        ? Int(Child(valueNode, "Value"))
                        : null;
                if (value is not { } v || sign == 0)
                {
                    unread = true;
                    continue;
                }
                switch (Str(Child(action, "AttributeType")))
                {
                    case "Gold":
                        gold += sign * v;
                        break;
                    case "Income":
                        if (sign < 0)
                            loss += v;
                        else
                            income += v;
                        break;
                    case "Experience":
                        xp += sign * v;
                        break;
                    case "HealthRegen":
                        regen += sign * v;
                        break;
                    default:
                        health += sign * v;
                        break;
                }
            }
            else if (type == "TActionCardUpgrade")
            {
                upgrade = true;
                any |= Child(Child(action, "Target"), "Conditions") == null;
            }
            else if (
                type != null
                && type.StartsWith("TActionCardEnchant", StringComparison.Ordinal)
            )
                enchant = true;
            else if (
                type == "TActionGameSpawnCards"
                && Objects(Child(Child(action, "SpawnContext"), "Groups")).ToArray()
                    is { Length: > 0 } groups
                && groups
                    .SelectMany(g => Objects(Child(g, "Filters")))
                    .All(f => Str(Child(f, "$type")) == "TSpawnFilterIdList")
            )
            {
                foreach (
                    var t in groups
                        .SelectMany(g => Objects(Child(g, "Filters")))
                        .SelectMany(f => Strings(Child(f, "Ids")))
                )
                    if (Guid.TryParse(t, out var sid) && !spawned.Contains(sid))
                        spawned.Add(sid);
            }
            else if (type == "TActionCardTransform")
                transform = true;
            else if (type == "TActionGameDealCards")
            {
                // Deals the step's own next cards (Gumball Machine's follow-up steps): not a reward by itself.
            }
            else if (type != null && !other.Contains(type))
                other.Add(
                    type == "TActionPlayerModifyAttribute"
                        ? type + ":" + Str(Child(action, "AttributeType"))
                        : type
                );
        }
        return new EncounterEffect(id, gold, income, loss, health, upgrade, any, enchant, unread)
        {
            Experience = xp,
            HealthRegen = regen,
            Scaled = scaled,
            OtherActions = other,
            Today = today,
            SpawnedCards = spawned,
            Transform = transform,
        };
    }

    /// <summary>
    /// The effects a player can pick at an event: one per step it leads to (the event's own effect
    /// when it has no steps). Steps that lead to further steps are followed one level.
    /// </summary>
    public IReadOnlyList<EncounterEffect> Choices(Guid encounter) => Choices(encounter, null, null);

    /// <summary>
    /// The picks whose group prerequisites hold now (skill tiers 0 Bronze .. 4 Legendary, day). A prerequisite that
    /// cannot be read drops its pick (Grandmaster's "No Upgrades Available" only shows with 0 Bronze-Gold skills).
    /// With no skill tiers and no day given, every pick is kept as before.
    /// </summary>
    public IReadOnlyList<EncounterEffect> Choices(
        Guid encounter,
        IReadOnlyList<int>? skillTiers,
        int? day
    )
    {
        if (!_steps.TryGetValue(encounter, out var steps) || steps.Length == 0)
            return _effects.TryGetValue(encounter, out var own)
                ? new[] { own }
                : Array.Empty<EncounterEffect>();
        var list = new List<EncounterEffect>();
        bool Holds(Guid step) =>
            (skillTiers == null && day == null)
            || !_stepPrerequisites.TryGetValue((encounter, step), out var pre)
            || pre.All(p => StepPrerequisite(p, skillTiers, day) == true);
        foreach (var step in steps.Where(_effects.ContainsKey).Where(Holds))
        {
            var effect = _effects[step];
            if (_steps.TryGetValue(step, out var next) && next.Any(_effects.ContainsKey))
                list.AddRange(
                    next.Where(_effects.ContainsKey)
                        .Select(n =>
                            _effects[n] with
                            {
                                Card = step,
                                Gold = effect.Gold + _effects[n].Gold,
                                Income = effect.Income + _effects[n].Income,
                                IncomeLoss = effect.IncomeLoss + _effects[n].IncomeLoss,
                            }
                        )
                );
            else
                list.Add(effect);
        }
        return list;
    }

    private static bool Overlaps(IEnumerable<string> have, JToken? wanted) =>
        Strings(wanted).Any(have.Contains);

    private static bool Mentions(JObject constraint, string type) =>
        Str(Child(constraint, "$type")) switch
        {
            "ConstraintCardType" => Strings(Child(constraint, "Types")).Contains(type)
                != Bool(Child(constraint, "IsNot")),
            "ConstraintAnd" => Objects(Child(constraint, "Constraints"))
                .Where(c => Str(Child(c, "$type")) == "ConstraintCardType")
                .All(c => Mentions(c, type)),
            "ConstraintOr" => Objects(Child(constraint, "Constraints")).Any(c => Mentions(c, type)),
            _ => true,
        };

    // gift: also reads ConstraintTier (encounters that hand out cards); merchants keep treating it as unknown.
    private static bool Matches(JObject constraint, Item card, bool gift = false)
    {
        bool result = Str(Child(constraint, "$type")) switch
        {
            "ConstraintAnd" => Objects(Child(constraint, "Constraints"))
                .All(c => Matches(c, card, gift)),
            "ConstraintOr" => Objects(Child(constraint, "Constraints"))
                .Any(c => Matches(c, card, gift)),
            "ConstraintTier" when gift => Strings(Child(constraint, "Tiers"))
                .Any(t => TierIndex(t) is var i && i >= 0 && card.Tiers.Contains(i)),
            "ConstraintCardType" => Strings(Child(constraint, "Types")).Contains("Item"),
            "ConstraintSize" => card.Size != null
                && Strings(Child(constraint, "Sizes")).Contains(card.Size),
            "ConstraintHero" => Overlaps(card.Heroes, Child(constraint, "Heroes")),
            "ConstraintTag" => Overlaps(card.Tags, Child(constraint, "Tags")),
            "ConstraintHiddenTag" => Overlaps(
                card.HiddenTags,
                Child(constraint, "Tags") ?? Child(constraint, "HiddenTags")
            ),
            "ConstraintEnchantmentEligible" => throw new NotShopRule(),
            var other => throw new UnknownRule(other ?? "constraint"),
        };
        return result != Bool(Child(constraint, "IsNot"));
    }

    private static bool Compare(string? op, int a, int b) =>
        op switch
        {
            "GreaterThanOrEqual" => a >= b,
            "GreaterThan" => a > b,
            "Equal" => a == b,
            "LessThan" => a < b,
            "LessThanOrEqual" => a <= b,
            var other => throw new UnknownRule(other ?? "comparison"),
        };

    private bool Condition(JObject condition, Guid id)
    {
        var tags = _tags.TryGetValue(id, out var t)
            ? t
            : (Array.Empty<string>(), Array.Empty<string>());
        JToken? Wanted() =>
            Child(condition, "Tags")
            ?? (Child(condition, "Tag") is { } one ? new JArray(one) : null);
        bool result = Str(Child(condition, "$type")) switch
        {
            "TCardConditionalId" => Guid.TryParse(Str(Child(condition, "Id")), out var want)
                && want == id,
            "TCardConditionalHiddenTag" => Overlaps(tags.Item2, Wanted()),
            "TCardConditionalTag" => Overlaps(tags.Item1, Wanted()),
            "TCardConditionalOr" => Objects(Child(condition, "Conditions"))
                .Any(c => Condition(c, id)),
            var other => throw new UnknownRule(other ?? "condition"),
        };
        return result != Bool(Child(condition, "IsNot"));
    }

    // Step prerequisites: day, and a count of owned skills by tier; anything else is unknown (null).
    private static bool? StepPrerequisite(
        JObject prerequisite,
        IReadOnlyList<int>? skillTiers,
        int? day
    )
    {
        try
        {
            switch (Str(Child(prerequisite, "$type")))
            {
                case "TPrerequisiteRun"
                    when day is { } d
                        && Child(prerequisite, "Conditions") is JObject run
                        && Str(Child(run, "$type")) == "TRunConditionalCurrentDay":
                    return Compare(
                        Str(Child(run, "ComparisonOperator")),
                        d,
                        Int(Child(run, "CurrentDay")) ?? 0
                    );
                case "TPrerequisiteCardCount"
                    when skillTiers != null
                        && Str(Child(Child(prerequisite, "Subject"), "TargetSection"))
                            is "AbsolutePlayerSkills"
                                or "SelfSkills":
                    var cond = Child(Child(prerequisite, "Subject"), "Conditions") as JObject;
                    int count;
                    if (cond == null)
                        count = skillTiers.Count;
                    else if (Str(Child(cond, "$type")) == "TCardConditionalTier")
                    {
                        var tiers = Strings(Child(cond, "Tiers"))
                            .Select(t =>
                                Array.IndexOf(
                                    new[] { "Bronze", "Silver", "Gold", "Diamond", "Legendary" },
                                    t
                                )
                            )
                            .ToHashSet();
                        count = skillTiers.Count(t =>
                            tiers.Contains(t) != Bool(Child(cond, "IsNot"))
                        );
                    }
                    else
                        return null;
                    return Compare(
                        Str(Child(prerequisite, "Comparison")),
                        count,
                        Int(Child(prerequisite, "Amount")) ?? 0
                    );
                default:
                    return null;
            }
        }
        catch (UnknownRule)
        {
            return null;
        }
    }

    private bool Prerequisite(JObject prerequisite, MerchantState state)
    {
        switch (Str(Child(prerequisite, "$type")))
        {
            case "TPrerequisiteRun":
                var run = Child(prerequisite, "Conditions") as JObject;
                if (Str(Child(run, "$type")) != "TRunConditionalCurrentDay")
                    throw new UnknownRule(Str(Child(run, "$type")) ?? "run");
                return Compare(
                    Str(Child(run, "ComparisonOperator")),
                    state.Day,
                    Int(Child(run, "CurrentDay")) ?? 0
                );
            case "TPrerequisiteCardCount":
                var subject = Child(prerequisite, "Subject");
                var section = Str(Child(subject, "TargetSection"));
                var ids = section switch
                {
                    "SelfSkills" => state.Skills,
                    "AbsolutePlayerHandAndStash" => state.Items,
                    _ => throw new UnknownRule("section " + section),
                };
                var count = Child(subject, "Conditions") is JObject conditions
                    ? ids.Count(id => Condition(conditions, id))
                    : ids.Count;
                return Compare(
                    Str(Child(prerequisite, "Comparison")),
                    count,
                    Int(Child(prerequisite, "Amount")) ?? 0
                );
            default:
                throw new UnknownRule(Str(Child(prerequisite, "$type")) ?? "prerequisite");
        }
    }
}
