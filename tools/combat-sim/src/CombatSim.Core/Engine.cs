using System.Text.Json;

namespace CombatSim.Core;

public enum Outcome
{
    PlayerWins,
    OpponentWins,
    Timeout,
    Unsupported,
}

public sealed record SimulationResult(Outcome Outcome, int Frames, string? Reason)
{
    /// <summary>이 계산에서 카드 변신이 일어났는지. 일어났으면 모르는 가정을 모두 돌려 봐야 한다.</summary>
    public bool Transformed { get; init; }

    /// <summary>물려받을 등급이 새 카드에 없는 변신이 있었는지. 있으면 「다시 뽑기」 가정도 돌려 봐야 한다.</summary>
    public bool TierMissing { get; init; }

    /// <summary>물려받을 등급이 없는 후보가 있고 바뀔 카드가 하나로 정해진 변신이 있었는지(다시 뽑기 가정이 성립하지 않음).</summary>
    public bool TierSingle { get; init; }

    /// <summary>물려받을 등급이 없는 후보가 있고 다른 후보가 있어 「다시 뽑기」로 결과가 달라질 수 있었는지.</summary>
    public bool TierRedraw { get; init; }

    /// <summary>
    /// 이 계산에서 결과에 닿은 가정 칸(TransformAssumption.Read* 비트). 여기 없는 칸만 다른 가정은 같은 시드에서 같은 결과를 낸다
    /// (값을 읽은 자리에서만 갈림이 생기므로). 같은 계산을 되풀이하지 않는 데에만 쓴다.
    /// </summary>
    public int AssumptionReads { get; init; }
}

/// <summary>
/// 카드 변신에서 정의로 정해지지 않는 규칙 세 가지. 저장된 전투에 변신 장면이 없어 확인하지 못했다(미확인).
/// 정의의 InheritTier·InheritEnchantment가 있으면 그 값을 쓰고 이 가정은 쓰지 않는다.
/// </summary>
public sealed record TransformAssumption(bool KeepEnchant, bool KeepCooldownProgress, bool KeepOriginalTier)
{
    /// <summary>
    /// 물려받을 등급이 새 카드에 없을 때만 쓰는 가정. false(가정 A): 새 카드가 가진 가장 가까운 등급으로 나온다.
    /// true(가정 B): 그 등급을 가진 카드만 후보로 남기고 다시 뽑는다. 남는 후보가 없으면 계산 불가다.
    /// 바뀔 카드가 하나로 정해진 효과에는 B가 성립하지 않아 A로 계산한다.
    /// </summary>
    public bool RedrawMissingTier { get; init; }

    public static readonly TransformAssumption Default = new(false, false, false);

    public const int ReadEnchant = 1, ReadCooldown = 2, ReadTier = 4, ReadRedraw = 8;

    /// <summary>reads에 든 칸이 모두 같으면 true: 그 칸만 결과에 닿은 계산은 두 가정에서 같은 결과를 낸다.</summary>
    public bool SameOn(TransformAssumption other, int reads) =>
        ((reads & ReadEnchant) == 0 || KeepEnchant == other.KeepEnchant)
        && ((reads & ReadCooldown) == 0 || KeepCooldownProgress == other.KeepCooldownProgress)
        && ((reads & ReadTier) == 0 || KeepOriginalTier == other.KeepOriginalTier)
        && ((reads & ReadRedraw) == 0 || RedrawMissingTier == other.RedrawMissingTier);

    public static IReadOnlyList<TransformAssumption> All { get; } =
        [.. from e in new[] { false, true } from c in new[] { false, true } from t in new[] { false, true } select new TransformAssumption(e, c, t)];

    public override string ToString() =>
        $"인챈트 {(KeepEnchant ? "유지" : "버림")}, 쿨다운 {(KeepCooldownProgress ? "진행 비율 유지" : "0부터")}, 등급 {(KeepOriginalTier ? "원래 카드" : "새 카드 시작")}"
        + (RedrawMissingTier ? ", 등급 없으면 다시 뽑기" : "");
}

/// <summary>
/// 50ms 프레임 단위 전투 계산기. 같은 입력과 시드는 항상 같은 결과를 낸다.
/// 규칙마다 근거는 RESULTS.md 「확인된 규칙」에 있다.
/// </summary>
public sealed class Engine
{
    public const int FrameMs = 50;
    private const int MaxFrames = 2400;
    private const int MulticastGap = 5;
    private const int AbilityGap = 5;
    private const int BurnPeriod = 10;
    private const int SecondPeriod = 20;
    private const int SandstormStart = 600;

    private readonly JsonElement _cards;
    private readonly Compiler _compiler;
    private readonly List<Card> _all = [];
    private readonly Dictionary<string, Card> _byId = [];
    private readonly List<Card> _cooldownOrder;
    private readonly Dictionary<string, List<Ability>> _byKind = [];
    private readonly List<Aura> _auras = [];
    private readonly List<PendingEffect> _pending = [];
    private readonly List<(Card Card, int Frame)> _casts = [];
    private readonly List<(Card Card, int Frame)> _used = [];
    private int _sandstormTicks;
    private int _nextSandstorm = SandstormStart;
    private int _eventDepth;

    public Player Player { get; } = new() { IsPlayer = true };
    public Player Opponent { get; } = new() { IsPlayer = false };
    public Random Random { get; }
    public int Day { get; }
    public int Frame { get; private set; } = -1;
    private readonly List<(int Frame, Action Undo)> _expiries = [];
    /// <summary>ms 뒤 프레임 끝에 되돌림을 실행한다(「N초 동안」 효과).</summary>
    public void Expire(int ms, Action undo)
    {
        Interlocked.Increment(ref ExpireScheduled);
        _expiries.Add((Frame + Math.Max(1, ms / FrameMs), undo));
    }
    /// <summary>확인용 셈: 「N초 동안」 효과가 걸린 수와 전투 중 되돌린 수(모든 엔진 합계).</summary>
    public static int ExpireScheduled, ExpireRun;
    public bool SandstormActive => _sandstormTicks > 0;

    /// <summary>지금까지 모래폭풍이 한쪽 플레이어에게 준 피해 합계(양쪽 같음).</summary>
    public int SandstormDamage { get; private set; }
    public IReplayOracle? Oracle { get; init; }

    /// <summary>참이면 상대는 체력이 0 아래로 내려가도 쓰러지지 않는다(허수아비 계산용).</summary>
    public bool OpponentImmortal { get; init; }

    /// <summary>실행된 효과를 받아 보는 곳(대조·시험용).</summary>
    public Action<int, Card, string, string, IReadOnlyList<string>>? Trace { get; init; }

    /// <summary>힘 재기용 관찰: (플레이어, 종류, 양). 종류는 direct·poison·burn(받은 피해), absorbed(방어막이 막은 양), heal·regen(실제로 찬 체력). 결과는 바꾸지 않는다.</summary>
    public Action<Player, string, int>? Measured { get; init; }

    /// <summary>힘 재기용 관찰: 모든 이벤트. 결과는 바꾸지 않는다.</summary>
    public Action<GameEvent>? Observed { get; init; }

    /// <summary>프레임이 끝날 때마다 불린다(대조용).</summary>
    public Action<Engine>? FrameEnded { get; init; }

    public IReadOnlyList<Card> AllCards => _all;

    public Engine(BattleData battle, JsonElement cards, int seed)
    {
        _cards = cards;
        Random = new Random(seed);
        Day = battle.Day;
        _compiler = new Compiler(this);
        Player.Foe = Opponent;
        Opponent.Foe = Player;
        Player.Hero = battle.PlayerHero;
        Opponent.Hero = battle.OpponentHero;
        LoadPlayer(Player, battle.Player);
        LoadPlayer(Opponent, battle.Opponent);
        Player.BaseGiven = battle.PlayerAttrsAreBase;
        Opponent.BaseGiven = battle.OpponentAttrsAreBase;
        foreach (var data in battle.Cards)
            LoadCard(data);
        foreach (var player in new[] { Player, Opponent })
        {
            player.Hand.Sort((a, b) => a.Left.CompareTo(b.Left));
            player.Stash.Sort((a, b) => a.Left.CompareTo(b.Left));
            player.SocketEffects.Sort((a, b) => a.Left.CompareTo(b.Left));
        }
        // 같은 우선순위 안의 카드 순서는 전투마다 고정이지만 기준을 찾지 못했다. 시드마다 섞어 승률에 반영한다.
        _cooldownOrder = [.. _all.OrderBy(_ => Random.Next())];
        InferBases();
    }

    public Card? Find(string id) => _byId.GetValueOrDefault(id);

    /// <summary>변신에서 정의로 정해지지 않는 규칙.</summary>
    public TransformAssumption Assumption { get; init; } = TransformAssumption.Default;

    public bool Transformed { get; private set; }

    /// <summary>물려받을 등급이 새 카드에 없는 변신이 있었는지.</summary>
    public bool TierMissing { get; set; }

    /// <summary>다시 뽑기 가정이 성립하지 않아 가정 A로 계산했는지.</summary>
    public bool TierSingle { get; set; }

    /// <summary>다시 뽑기로 결과가 달라질 수 있는 변신이 있었는지.</summary>
    public bool TierRedraw
    {
        get => _tierRedraw;
        // 다시 뽑기 가정은 이 값을 켠 바로 뒤에만 읽는다(ActionBuilder 변신 후보 고르기).
        set { _tierRedraw = value; if (value) _assumptionReads |= TransformAssumption.ReadRedraw; }
    }
    private bool _tierRedraw;

    /// <summary>이 계산에서 결과에 닿은 가정 칸(SimulationResult.AssumptionReads).</summary>
    private int _assumptionReads;

    /// <summary>변신이 원래 카드의 등급을 물려받는지(정의에 없으면 가정).</summary>
    public bool InheritsTier(bool? inheritTier)
    {
        if (inheritTier is { } fixedTier)
            return fixedTier;
        _assumptionReads |= TransformAssumption.ReadTier;
        return Assumption.KeepOriginalTier;
    }

    private static readonly string[] TierOrder = ["Bronze", "Silver", "Gold", "Diamond", "Legendary"];

    /// <summary>카드 자료 전체(변신 후보 검색용).</summary>
    public IEnumerable<(string Id, JsonElement Definition)> Definitions() =>
        _cards.EnumerateObject().Select(p => (p.Name, p.Value));

    public JsonElement Definition(string id) => _cards.GetProperty(id);

    /// <summary>
    /// 카드를 다른 카드로 바꾼다. 새 카드는 같은 자리에 왼쪽부터 놓고, 너비 합이 원래 카드와 다르면 계산 불가다.
    /// inheritTier·inheritEnchant가 null이면 Assumption을 쓴다.
    /// </summary>
    public void Transform(Card old, IReadOnlyList<string> templates, bool? inheritTier, bool? inheritEnchant)
    {
        if (!old.Alive || templates.Count == 0)
            return;
        if (_byKind.ContainsKey("CardTransformed") || _byKind.ContainsKey("CardAfterTransform"))
            throw new UnsupportedEffectException("변신 뒤 발동");
        var list = old.Data.Type == "SocketEffect" ? old.Owner.SocketEffects : old.InStash ? old.Owner.Stash : old.Owner.Hand;
        var index = list.IndexOf(old);
        var definitions = templates.Select(t => _cards.GetProperty(t)).ToList();
        int WidthOf(string size) => size switch { "Large" => 3, "Medium" => 2, _ => 1 };
        if (index < 0 || definitions.Sum(d => WidthOf(d.GetProperty("Size").GetString()!)) != old.Width)
            throw new UnsupportedEffectException("변신 자리 맞지 않음");
        Transformed = true;
        old.Alive = false;
        list.RemoveAt(index);
        var order = _cooldownOrder.IndexOf(old);
        var socket = old.Data.Socket;
        var made = new List<Card>();
        for (var n = 0; n < templates.Count; n++)
        {
            var definition = definitions[n];
            var tier = InheritsTier(inheritTier) ? old.Data.Tier : definition.GetProperty("StartingTier").GetString()!;
            if (!definition.GetProperty("Tiers").TryGetProperty(tier, out _))
            {
                // 가정 A: 그 카드가 가진 가장 가까운 등급(원래가 낮으면 시작 등급, 높으면 가장 높은 등급).
                TierMissing = true;
                var have = TierOrder.Where(t => definition.GetProperty("Tiers").TryGetProperty(t, out _)).ToList();
                if (have.Count == 0)
                    throw new UnsupportedEffectException("변신 카드에 등급 없음");
                var want = Array.IndexOf(TierOrder, tier);
                tier = have.MinBy(t => Math.Abs(Array.IndexOf(TierOrder, t) - want))!;
            }
            var attrs = new Dictionary<string, int>();
            foreach (var name in TierOrder.TakeWhile(t => t != tier).Append(tier))
                if (definition.GetProperty("Tiers").TryGetProperty(name, out var step))
                    foreach (var attribute in step.GetProperty("Attributes").EnumerateObject())
                        attrs[attribute.Name] = (int)attribute.Value.GetDouble();
            // 원래 카드에 인챈트가 없으면 가정과 상관없이 null이다.
            if (inheritEnchant == null && old.Enchant != null)
                _assumptionReads |= TransformAssumption.ReadEnchant;
            var enchant = (inheritEnchant ?? Assumption.KeepEnchant) ? old.Enchant : null;
            var size = definition.GetProperty("Size").GetString()!;
            var data = new CardData
            {
                Id = $"{old.Id}~{n}",
                Template = templates[n],
                Name = definition.GetProperty("InternalName").GetString()!,
                Type = definition.GetProperty("Type").GetString()!,
                IsPlayer = old.Data.IsPlayer,
                Section = old.Data.Section,
                Socket = socket,
                Size = size,
                Tier = tier,
                Tags = [.. Compiler.Strings(definition, "Tags")],
                HiddenTags = [.. Compiler.Strings(definition, "HiddenTags")],
                Heroes = [.. Compiler.Strings(definition, "Heroes")],
                Attrs = attrs,
            };
            socket += WidthOf(size);
            var card = new Card
            {
                Data = data,
                Owner = old.Owner,
                Width = WidthOf(size),
                BaseTags = [.. data.Tags],
                HiddenTags = [.. data.HiddenTags],
                Heroes = [.. data.Heroes],
            };
            card.Tags = card.BaseTags;
            foreach (var (name, value) in attrs)
                card.Set(Attr.Id(name), value);
            var max = card.Base[Attr.CooldownMax];
            // 두 카드 모두 쿨다운이 있을 때만 진행 비율 가정이 값에 닿는다.
            if (max > 0 && old.V[Attr.CooldownMax] > 0)
                _assumptionReads |= TransformAssumption.ReadCooldown;
            var progress = Assumption.KeepCooldownProgress && old.V[Attr.CooldownMax] > 0
                ? (double)old.V[Attr.Cooldown] / old.V[Attr.CooldownMax]
                : 1;
            if (max > 0)
                card.Set(Attr.Cooldown, Math.Round(max * progress));
            list.Insert(index + n, card);
            _all.Add(card);
            _byId[card.Id] = card;
            if (order >= 0)
                _cooldownOrder.Insert(order + n + 1, card);
            AddEffects(card, Effects(definition, card));
            if (enchant != null)
            {
                if (!HasEnchantment(card, enchant))
                    throw new UnsupportedEffectException("변신 카드에 같은 인챈트 없음");
                Enchant(card, enchant);
            }
            made.Add(card);
        }
        foreach (var card in made)
            for (var i = 0; i < Attr.Max; i++)
                card.V[i] = card.Unscaled[i] = (int)card.Base[i];
        Recompute();
    }

    // ---- 읽어 들이기 ----

    private static void LoadPlayer(Player player, Dictionary<string, int> attributes)
    {
        foreach (var (name, value) in attributes)
        {
            var id = Attr.Id(name);
            player.Set(id, value);
        }
        if (player.Base[Attr.FlatDamageReduction] != 0 || player.Base[Attr.PercentDamageReduction] != 0)
            throw new UnsupportedEffectException("플레이어 피해 감소");
    }

    private void LoadCard(CardData data)
    {
        if (!_cards.TryGetProperty(data.Template, out var definition))
            throw new UnsupportedEffectException($"카드 정의 없음({data.Type})");
        var owner = data.IsPlayer ? Player : Opponent;
        var card = new Card
        {
            Data = data,
            Owner = owner,
            Width = data.Size switch { "Large" => 3, "Medium" => 2, _ => 1 },
            BaseTags = [.. data.Tags],
            HiddenTags = [.. data.HiddenTags],
            Heroes = [.. data.Heroes],
            Enchant = data.Enchant,
            BaseGiven = data.AttrsAreBase,
        };
        card.Tags = card.BaseTags;
        foreach (var (name, value) in data.Attrs)
            card.Set(Attr.Id(name), value);
        (data.Type switch
        {
            "Skill" => owner.Skills,
            "SocketEffect" => owner.SocketEffects,
            _ => card.InStash ? owner.Stash : owner.Hand,
        }).Add(card);
        _all.Add(card);
        _byId[card.Id] = card;

        AddEffects(card, Effects(definition, card));
    }

    private void AddEffects(Card card, IEnumerable<(string Kind, string Id, JsonElement Effect)> effects)
    {
        foreach (var (kind, id, effect) in effects)
        {
            var active = effect.GetProperty("ActiveIn").GetString();
            if (card.InStash ? active == "HandOnly" : active == "StashOnly")
                continue;
            if (kind == "Ability")
                AddAbility(card, id, effect);
            else
                AddAura(card, id, effect);
        }
        card.CanCrit = card.HiddenTags.Contains("CanCrit") || (card.IsItem && card.Abilities.Any(a => a.CanCrit));
    }

    /// <summary>카드 등급에서 켜진 효과와 인챈트 효과.</summary>
    private static IEnumerable<(string Kind, string Id, JsonElement Effect)> Effects(JsonElement definition, Card card)
    {
        if (definition.GetProperty("Tiers").TryGetProperty(card.Data.Tier, out var tier))
            foreach (var (kind, ids, table) in new[] { ("Ability", "AbilityIds", "Abilities"), ("Aura", "AuraIds", "Auras") })
                foreach (var id in tier.GetProperty(ids).EnumerateArray())
                    if (definition.GetProperty(table).TryGetProperty(id.GetString()!, out var effect))
                        yield return (kind, id.GetString()!, effect);
        if (card.Enchant != null)
            foreach (var effect in EnchantEffects(Enchantment(definition, card.Enchant)))
                yield return effect;
        // 전투 전에 끝난 퀘스트(진행값이 목표 이상)는 보상 효과를 켠다. 보상 속성은 저장된 값에 이미 들어 있다
        // (관찰: Blank Slate Quest_1 30/30 → 사용할 때 독 q1, Quest_3 10/20 → 화상 q3 없음).
        if (definition.TryGetProperty("Quests", out var quests) && quests.ValueKind == JsonValueKind.Array)
            foreach (var quest in quests.EnumerateArray())
                foreach (var entry in quest.GetProperty("Entries").EnumerateArray())
                {
                    if (!entry.TryGetProperty("Target", out var target) || target.ValueKind != JsonValueKind.Number)
                        continue;
                    var progress = entry.GetProperty("AttributeType").GetString()!;
                    if (card.Base[Attr.Id(progress)] < target.GetDouble())
                    {
                        // 끝나지 않은 퀘스트는 발동 조건마다 진행값을 바로 올린다(관찰: Rainbow Potion 화상 부여와 같은 프레임에 Quest_3 10 → 11).
                        if (entry.TryGetProperty("Update", out var update) && update.ValueKind == JsonValueKind.Object)
                            yield return ("Ability", "quest:" + progress, JsonDocument.Parse(
                                "{\"Trigger\":" + entry.GetProperty("Trigger").GetRawText() + ",\"ActiveIn\":\"HandOnly\",\"Priority\":\"Immediate\",\"Action\":{\"$type\":\"TActionCardModifyAttribute\",\"Value\":" + update.GetProperty("Value").GetRawText() + ",\"AttributeType\":\"" + progress + "\",\"Operation\":\"Add\",\"Target\":{\"$type\":\"TTargetCardSelf\"}}}").RootElement);
                        continue;
                    }
                    if (!entry.TryGetProperty("Reward", out var reward) || reward.ValueKind != JsonValueKind.Object)
                        continue;
                    foreach (var (kind, table) in new[] { ("Ability", "Abilities"), ("Aura", "Auras") })
                        if (reward.TryGetProperty(table, out var list) && list.ValueKind == JsonValueKind.Object)
                            foreach (var effect in list.EnumerateObject())
                                yield return (kind, effect.Name, effect.Value);
                }
    }

    private static JsonElement Enchantment(JsonElement definition, string name) =>
        definition.TryGetProperty("Enchantments", out var all) && all.ValueKind == JsonValueKind.Object
            && all.TryGetProperty(name, out var enchantment)
            ? enchantment
            : throw new UnsupportedEffectException($"인챈트 정의 없음({name})");

    /// <summary>카드 정의에 그 이름의 인챈트가 있는지.</summary>
    public bool HasEnchantment(Card card, string name) =>
        _cards.TryGetProperty(card.Data.Template, out var definition)
        && definition.TryGetProperty("Enchantments", out var all) && all.ValueKind == JsonValueKind.Object
        && all.TryGetProperty(name, out _);

    public string RollEnchantment(Card card, List<(string Name, double Weight)> pool)
    {
        var definitions = _cards.GetProperty(card.Data.Template).GetProperty("Enchantments");
        if (Oracle?.Enchantment(Frame, card, pool.Select(x => x.Name).ToList(), definitions) is { } known)
            return known;
        // 그 카드에 정의가 없는 인챈트는 붙을 수 없다.
        pool = pool.Where(x => definitions.TryGetProperty(x.Name, out _)).ToList();
        if (pool.Count == 0)
            throw new UnsupportedEffectException("붙일 수 있는 인챈트 없음");
        var roll = Random.NextDouble() * pool.Sum(x => x.Weight);
        return pool.First(x => (roll -= x.Weight) < 0).Name;
    }

    /// <summary>전투 중 인챈트. 정의에 있는 속성·효과·숨은 태그를 카드에 더한다.</summary>
    public void Enchant(Card card, string name)
    {
        var enchantment = Enchantment(_cards.GetProperty(card.Data.Template), name);
        card.Enchant = name;
        card.HiddenTags.UnionWith(Compiler.Strings(enchantment, "HiddenTags"));
        card.BaseTags = [.. card.BaseTags, .. Compiler.Strings(enchantment, "Tags")];
        foreach (var attribute in enchantment.GetProperty("Attributes").EnumerateObject())
        {
            var id = Attr.Id(attribute.Name);
            card.Set(id, card.Base[id] + attribute.Value.GetDouble());
            Refresh(card, id);
        }
        AddEffects(card, EnchantEffects(enchantment));
        Recompute();
        Raise(new GameEvent { Kind = "CardEnchanted", Source = card, TargetCards = [card] });
    }

    private static IEnumerable<(string Kind, string Id, JsonElement Effect)> EnchantEffects(JsonElement enchantment)
    {
        foreach (var effect in enchantment.GetProperty("Abilities").EnumerateObject())
            yield return ("Ability", effect.Name, effect.Value);
        foreach (var effect in enchantment.GetProperty("Auras").EnumerateObject())
            yield return ("Aura", effect.Name, effect.Value);
    }

    private void AddAbility(Card card, string id, JsonElement effect)
    {
        if (_compiler.Trigger(effect.GetProperty("Trigger")) is not { } trigger)
            return;
        var action = effect.GetProperty("Action");
        var ability = new Ability
        {
            Id = id,
            Card = card,
            Priority = effect.GetProperty("Priority").GetString() switch
            {
                "Lowest" => 0,
                "Low" => 1,
                "High" => 3,
                "Highest" => 4,
                "Immediate" => Ability.Immediate,
                _ => 2,
            },
            Kinds = trigger.Kinds,
            Matches = trigger.Matches,
            Prerequisite = _compiler.Prerequisites(effect),
            Execute = new ActionBuilder(this, _compiler).Build(card, id, action),
            CanCrit = trigger.Kinds.Contains("CardFired") && ActionBuilder.CritActions.Contains(Compiler.Type(action)),
        };
        card.Abilities.Add(ability);
        foreach (var kind in trigger.Kinds)
            (_byKind.TryGetValue(kind, out var list) ? list : _byKind[kind] = []).Add(ability);
    }

    private void AddAura(Card card, string id, JsonElement effect)
    {
        var action = effect.GetProperty("Action");
        var type = Compiler.Type(action);
        var onPlayer = type.StartsWith("TAuraActionPlayer");
        var aura = new Aura
        {
            Id = id,
            Card = card,
            Prerequisite = _compiler.Prerequisites(effect),
            ActionType = type,
            Attribute = action.TryGetProperty("AttributeType", out var attribute) ? Attr.Id(attribute.GetString()!) : -1,
            Operation = action.TryGetProperty("Operation", out var operation) ? operation.GetString()! : "Add",
            Value = action.TryGetProperty("Value", out var value) ? _compiler.Value(value) : null,
            Cards = onPlayer ? null : _compiler.Cards(action.GetProperty("Target")),
            Players = onPlayer ? _compiler.Players(action.GetProperty("Target")) : null,
            Tags = Compiler.Strings(action, "Tags"),
            TagSource = type.EndsWith("TagsBySource") ? _compiler.Cards(action.GetProperty("Source")) : null,
        };
        card.Auras.Add(aura);
        _auras.Add(aura);
    }

    // ---- 오라 ----

    private static readonly HashSet<int> Untouched = [Attr.Cooldown, Attr.Haste, Attr.Slow, Attr.Freeze, Attr.Ammo];

    private void CollectModifiers()
    {
        foreach (var entity in Entities())
            entity.NextMods.Clear();
        foreach (var card in _all)
            card.Tags = card.BaseTags;
        foreach (var aura in _auras)
        {
            if (!aura.Card.Alive || !aura.Prerequisite(new Context(aura.Card, null)))
                continue;
            var context = new Context(aura.Card, null);
            if (aura.Attribute < 0)
            {
                var tags = aura.TagSource == null ? aura.Tags : aura.TagSource(context).SelectMany(x => x.Tags).ToHashSet();
                foreach (var target in aura.Cards!(context))
                    target.Tags = aura.ActionType.Contains("AddTags")
                        ? [.. target.Tags, .. tags]
                        : [.. target.Tags.Except(tags)];
                continue;
            }
            IEnumerable<Entity> targets = aura.Cards != null ? aura.Cards(context) : aura.Players!(context);
            foreach (var target in targets)
                target.NextMods.Add(new Modifier(aura.Attribute, aura.Operation, aura.Value!(context)));
        }
        // 비행 중인 아이템은 감속과 빙결을 절반만 받는다.
        foreach (var card in _all)
            if (card.V[Attr.Flying] > 0)
            {
                card.NextMods.Add(new Modifier(Attr.PercentSlowReduction, "Add", 50));
                card.NextMods.Add(new Modifier(Attr.PercentFreezeReduction, "Add", 50));
            }
    }

    private IEnumerable<Entity> Entities() => _all.Cast<Entity>().Append(Player).Append(Opponent);

    private static (int Value, int Unscaled) Evaluate(double value, int attribute, List<Modifier> mods)
    {
        double add = 0, scale = 1, additive = 0;
        foreach (var mod in mods)
        {
            if (mod.Attribute != attribute)
                continue;
            switch (mod.Operation)
            {
                case "Add":
                    add += mod.Value;
                    break;
                case "Subtract":
                    add -= mod.Value;
                    break;
                case "Multiply":
                    scale *= mod.Value;
                    break;
                case "AdditiveMultiply":
                    additive += mod.Value;
                    break;
                default:
                    throw new UnsupportedEffectException($"오라 연산 {mod.Operation}");
            }
        }
        var unscaled = value + add;
        // 기본값은 소수까지 들고 있다가 마지막에 버린다(836.2 → 836, 1242.7 → 1242 관찰).
        return (Floor(unscaled * scale * (1 + additive)), Floor(unscaled));
    }

    private static int Floor(double value) => (int)Math.Clamp(Math.Truncate(value + (value < 0 ? -1e-4 : 1e-4)), int.MinValue, int.MaxValue);

    private static int Clamp(double value) => (int)Math.Clamp(Math.Round(value, MidpointRounding.ToEven), int.MinValue, int.MaxValue);

    /// <summary>감소율은 float 정밀도로 두고 곱한 뒤 버림한다(3000ms, 6% → 2819ms / 4000ms, 8% → 3680ms 관찰).</summary>
    private static int ReducedCooldown(double baseValue, int flat, int percent)
    {
        double factor = (100 - percent) / 100f;
        var value = (int)((baseValue - flat) * factor);
        // 쿨다운은 1초 아래로 내려가지 않는다.
        return baseValue > 0 ? Math.Max(1000, value) : 0;
    }

    /// <summary>
    /// 기록된 시작 값은 오라가 이미 더해진 값이다(BaseGiven이면 기본값이라 건너뛴다). 오라를 뺀 기본값을 거꾸로 구해
    /// 전투 중 오라가 바뀌어도 다시 계산할 수 있게 한다.
    /// </summary>
    private void InferBases()
    {
        foreach (var entity in Entities())
            for (var i = 0; i < Attr.Max; i++)
                entity.V[i] = entity.Unscaled[i] = (int)entity.Base[i];
        CollectModifiers();
        foreach (var entity in Entities())
        {
            (entity.Mods, entity.NextMods) = (entity.NextMods, entity.Mods);
            // 기본값으로 받은 것은 거꾸로 구하지 않는다(오라는 아래 Recompute에서 더한다).
            if (entity.BaseGiven)
            {
                // 카드 자체에 붙은 쿨다운 감소(오라가 아님)는 Recompute가 다시 계산하지 않으므로 여기서 한 번 줄인다(8c38: Darts 3000 → 2849).
                if (entity is Card given && given.Has[Attr.CooldownMax]
                    && (given.V[Attr.PercentCooldownReduction] != 0 || given.V[Attr.FlatCooldownReduction] != 0))
                    Refresh(given, Attr.CooldownMax);
                continue;
            }
            foreach (var attribute in entity.Mods.Select(m => m.Attribute).Distinct().ToList())
            {
                if (Untouched.Contains(attribute) || attribute == Attr.CooldownMax)
                    continue;
                var observed = entity.V[attribute];
                var zero = Evaluate(0, attribute, entity.Mods).Value;
                var slope = Evaluate(1000, attribute, entity.Mods).Value - zero;
                var estimate = slope == 0 ? observed : Math.Round((observed - zero) * 1000.0 / slope);
                // 소수를 버리면서 1 작아졌을 수 있으므로 기록된 값이 그대로 나오는 기본값을 고른다.
                entity.Base[attribute] = new[] { estimate, estimate + 1, estimate - 1 }
                    .FirstOrDefault(x => Evaluate(x, attribute, entity.Mods).Value == observed, estimate);
                entity.Has[attribute] = true;
                entity.Unscaled[attribute] = Evaluate(entity.Base[attribute], attribute, entity.Mods).Unscaled;
            }
            if (entity is Card card && card.V[Attr.CooldownMax] > 0)
                card.Base[Attr.CooldownMax] = InferCooldown(card);
        }
        var fullHealth = new[] { Player, Opponent }.Where(p => p.BaseGiven && p.Base[Attr.Health] >= p.Base[Attr.HealthMax]).ToList();
        Recompute();
        // 기본값으로 받은 플레이어는 가득 찬 체력으로 시작한다: 최대 체력 오라가 더해지면 체력도 그만큼 채운다(가정, 게임은 전투 시작 때 체력이 가득 참).
        foreach (var p in fullHealth.Where(p => p.V[Attr.HealthMax] > p.V[Attr.Health]))
        {
            p.Base[Attr.Health] = p.V[Attr.HealthMax];
            Recompute();
        }
        // 저장된 남은 쿨다운이 쿨다운 최대값보다 길면 최대값에서 시작한다.
        // 관찰: Kitchen Scale 저장값 Cooldown=6000, CooldownMax=3000 → 1프레임에 2950.
        foreach (var card in _all.Where(c => c.V[Attr.CooldownMax] > 0 && c.V[Attr.Cooldown] > c.V[Attr.CooldownMax]))
            card.V[Attr.Cooldown] = card.V[Attr.CooldownMax];
    }

    private static double InferCooldown(Card card)
    {
        var observed = card.V[Attr.CooldownMax];
        var flat = card.V[Attr.FlatCooldownReduction];
        var percent = card.V[Attr.PercentCooldownReduction];
        var factor = 1 - (percent / 100.0);
        if (factor <= 0)
            return observed;
        var estimate = Math.Round((observed / factor) + flat);
        // 원래 쿨다운은 대개 100ms 단위다. 버림 오차를 감안해 같은 결과를 내는 단위 값을 먼저 고른다.
        foreach (var unit in new[] { 100, 50, 10, 1 })
        {
            var candidate = Math.Round(estimate / unit) * unit;
            if (Math.Abs(ReducedCooldown(candidate, flat, percent) - observed) == 0)
                return candidate;
        }
        return estimate;
    }

    /// <summary>오라와 기본값으로 현재 값을 다시 구한다. 오라가 서로 물리면 값이 멈출 때까지 반복한다.</summary>
    public void Recompute()
    {
        for (var round = 0; round < 8; round++)
        {
            CollectModifiers();
            var changed = false;
            foreach (var entity in Entities())
            {
                var touched = entity.Mods.Concat(entity.NextMods).Select(m => m.Attribute).ToHashSet();
                (entity.Mods, entity.NextMods) = (entity.NextMods, entity.Mods);
                foreach (var attribute in touched)
                {
                    entity.Has[attribute] = true;
                    changed |= Refresh(entity, attribute);
                }
            }
            if (!changed)
                return;
        }
    }

    private bool Refresh(Entity entity, int attribute)
    {
        var old = entity.V[attribute];
        var (value, unscaled) = Evaluate(entity.Base[attribute], attribute, entity.Mods);
        if (attribute == Attr.CooldownMax)
            value = ReducedCooldown(value, entity.V[Attr.FlatCooldownReduction], entity.V[Attr.PercentCooldownReduction]);
        entity.V[attribute] = value;
        entity.Unscaled[attribute] = unscaled;
        // 쿨다운 길이가 바뀌면 남은 시간도 같은 ms만큼 바뀐다(4000→3680이면 3900→3580 관찰).
        if (attribute == Attr.CooldownMax && entity is Card && Frame >= 0)
            entity.V[Attr.Cooldown] = Math.Max(0, entity.V[Attr.Cooldown] + value - old);
        if (entity is Card && (attribute == Attr.PercentCooldownReduction || attribute == Attr.FlatCooldownReduction)
            && old != value && entity.Has[Attr.CooldownMax])
            Refresh(entity, Attr.CooldownMax);
        if (entity is Player player && attribute == Attr.HealthMax && value != old)
        {
            // 최대 체력이 늘면 현재 체력도 같은 양만큼 는다.
            var gain = Math.Min(value, player.V[Attr.Health] + Math.Max(0, value - old)) - player.V[Attr.Health];
            if (gain > 0 && Frame >= 0)
                Measured?.Invoke(player, "maxgain", gain);
            player.V[Attr.Health] = Math.Min(value, player.V[Attr.Health] + Math.Max(0, value - old));
        }
        return value != old;
    }

    // ---- 값 바꾸기 ----

    /// <summary>카드 기본값을 바꾸고 오라를 다시 계산한 뒤 변화 이벤트를 낸다.</summary>
    public void ChangeCard(Card card, int attribute, double newBase)
    {
        var old = card.V[attribute];
        card.Set(attribute, newBase);
        if (Untouched.Contains(attribute))
            card.V[attribute] = Math.Max(0, Clamp(newBase));
        else
            Refresh(card, attribute);
        if (card.V[attribute] == old)
            return;
        Recompute();
        Raise(new GameEvent
        {
            Kind = "CardAttributeChanged",
            Source = card,
            Attribute = attribute,
            Delta = card.V[attribute] - old,
        });
    }

    public void ChangePlayer(Player player, int attribute, double newBase, Card? source = null)
    {
        var old = player.V[attribute];
        player.Set(attribute, newBase);
        Refresh(player, attribute);
        if (player.V[attribute] == old)
            return;
        Recompute();
        PlayerChanged(player, attribute, player.V[attribute] - old, source);
    }

    private void PlayerChanged(Player player, int attribute, double delta, Card? source) =>
        Raise(new GameEvent
        {
            Kind = "PlayerAttributeChanged",
            Player = player,
            Source = source,
            Attribute = attribute,
            Delta = delta,
        });

    private void SetVital(Player player, int attribute, int value, Card? source = null)
    {
        var old = player.V[attribute];
        if (old == value)
            return;
        player.V[attribute] = value;
        player.Base[attribute] = value;
        Recompute();
        PlayerChanged(player, attribute, value - old, source);
    }

    /// <summary>방어막이 먼저 줄고 나머지가 체력에 들어간다.</summary>
    public void DealDamage(Player target, int amount, Card? source = null)
    {
        var absorbed = Math.Min(target.V[Attr.Shield], amount);
        Measured?.Invoke(target, "direct", amount);
        if (absorbed > 0)
            Measured?.Invoke(target, "absorbed", absorbed);
        if (absorbed > 0)
            SetVital(target, Attr.Shield, target.V[Attr.Shield] - absorbed, source);
        if (amount > absorbed)
        {
            Measured?.Invoke(target, "directHealth", amount - absorbed);
            SetVital(target, Attr.Health, target.V[Attr.Health] - (amount - absorbed), source);
        }
        if (amount > 0)
            Raise(new GameEvent { Kind = "PlayerDamaged", Player = target, Source = source, Delta = amount });
    }

    /// <summary>카드 자료에서 그 id의 종류(Item, Skill, EventEncounter …). 없으면 null.</summary>
    public string? CardType(string id) =>
        _cards.TryGetProperty(id, out var d) && d.TryGetProperty("Type", out var t) ? t.GetString() : null;

    public void AddStatus(Player target, int attribute, int amount, Card source) =>
        ChangePlayer(target, attribute, target.Base[attribute] + amount, source);

    public void Heal(Player target, int amount, Card source, bool cleanse = true)
    {
        var before = target.V[Attr.Health];
        var after = Math.Min(target.V[Attr.HealthMax], before + amount);
        SetVital(target, Attr.Health, Math.Max(before, after), source);
        Measured?.Invoke(target, "heal", Math.Max(0, after - before));
        // 회복량의 5%만큼 화상과 독을 줄인다. 남는 값을 짝수 쪽으로 반올림하고, 적어도 1은 줄인다
        // (192, 회복 90 → 188 / 화상 8, 회복 5 → 7 관찰).
        foreach (var status in new[] { Attr.Burn, Attr.Poison })
            if (cleanse && amount > 0 && target.V[status] > 0)
                SetVital(target, status, Math.Max(0, Math.Min(target.V[status] - 1, Clamp(target.V[status] - (amount * 0.05)))), source);
        if (before + amount > target.V[Attr.HealthMax])
            Raise(new GameEvent
            {
                Kind = "CardPerformedOverHeal",
                Source = source,
                Player = target,
                Delta = before + amount - target.V[Attr.HealthMax],
            });
    }

    public void GainRage(Player target, int amount, Card source)
    {
        if (target.V[Attr.Enraged] > 0)
            return;
        var max = target.V[Attr.RageMax];
        SetVital(target, Attr.Rage, Math.Min(max, target.V[Attr.Rage] + amount), source);
        if (target.V[Attr.Rage] < max)
            return;
        SetVital(target, Attr.EnragedDuration, target.V[Attr.EnragedDurationMax], source);
        SetVital(target, Attr.Enraged, 1, source);
        Raise(new GameEvent { Kind = "PlayerEnraged", Player = target, Source = source });
        target.CleanseAt = Frame + 1;
    }

    // ---- 이벤트와 효과 대기열 ----

    public void Raise(GameEvent ev)
    {
        Observed?.Invoke(ev);
        if (!_byKind.TryGetValue(ev.Kind, out var listeners))
            return;
        if (++_eventDepth > 64)
            throw new UnsupportedEffectException("효과가 서로를 끝없이 부름");
        // 스킬의 효과는 정의의 순서(AbilityIds)대로 조건을 본다. 앞의 즉시 효과가 바꾼 값을 뒤 효과의 조건이 본다
        // (관찰: Sick Burn [+1, 충전, 초기화]는 +1 뒤에 판정, Rigged [가속, +1]은 +1 전에 판정).
        // 아이템과 다른 카드의 조건은 이벤트가 난 순간 값으로 본다(관찰: Darts [+1, …, 초기화]·Bubble Gum은 +1 전 값으로 판정).
        var snapshot = listeners.ToDictionary(a => a, a => a.Card.Alive && a.Matches(new Context(a.Card, ev), ev));
        var matched = new List<Ability>();
        var done = new HashSet<Ability>();
        foreach (var group in listeners.GroupBy(a => a.Card))
        {
            var ready = group.Where(a => snapshot[a]).ToList();
            var first = ready.Where(a => a.Prerequisite(new Context(a.Card, ev))).ToList();
            if (group.Key.Data.Type != "Skill" || !ready.Any(a => a.Priority == Ability.Immediate))
            {
                matched.AddRange(first);
                continue;
            }
            foreach (var ability in ready)
                if (ability.Prerequisite(new Context(ability.Card, ev)))
                {
                    if (ability.Priority == Ability.Immediate)
                    {
                        ability.Execute(new Context(ability.Card, ev));
                        done.Add(ability);
                    }
                    matched.Add(ability);
                }
        }
        if (ev.Kind == "CardFired")
            ev.Last = matched.Where(a => a.Priority != Ability.Immediate)
                .OrderBy(a => a.Card.Abilities.IndexOf(a)).LastOrDefault();
        foreach (var ability in matched)
        {
            if (ability.Priority == Ability.Immediate)
            {
                if (!done.Contains(ability))
                    ability.Execute(new Context(ability.Card, ev));
                continue;
            }
            _pending.Add(new PendingEffect(ev.Kind == "FightStarted" ? Frame : Frame + 1, ability, ev));
        }
        _eventDepth--;
    }

    /// <summary>준비된 효과를 우선순위 순으로 실행한다. 같은 능력은 5프레임에 한 번만 나간다.</summary>
    private void RunPending()
    {
        var due = _pending.Where(x => x.Ready <= Frame).OrderByDescending(x => x.Ability.Priority).ToList();
        if (Oracle != null)
            due = Oracle.Order(Frame, due);
        foreach (var effect in due)
        {
            var ability = effect.Ability;
            if (ability.NextAllowed > Frame)
                continue;
            _pending.Remove(effect);
            if (!ability.Card.Alive && effect.Event.Kind != "BeforeCardDestroyed")
                continue;
            ability.NextAllowed = Frame + AbilityGap;
            ability.Execute(new Context(ability.Card, effect.Event));
            if (effect.Event.Last == ability)
                RaiseUsed(ability.Card);
        }
    }

    /// <summary>「사용됨」 이벤트는 그 아이템에 마지막으로 적힌 효과가 실행된 직후에 난다.</summary>
    private void RaiseUsed(Card card)
    {
        if (_used.Remove((card, Frame)))
            Raise(new GameEvent { Kind = "ItemUsed", Source = card });
    }

    // ---- 아이템 사용 ----

    /// <summary>아이템을 쓴다. 효과는 다음 프레임에 나가고, 멀티캐스트는 5프레임 간격으로 반복한다.</summary>
    public void Use(Card card)
    {
        if (card.V[Attr.AmmoMax] > 0)
        {
            if (card.V[Attr.Ammo] <= 0)
                return;
            ChangeCard(card, Attr.Ammo, card.V[Attr.Ammo] - 1);
        }
        // 멀티캐스트는 사용 순간에 「사용 시」 이벤트를 횟수만큼 한꺼번에 낸다. 즉시 효과는 그 프레임에 횟수만큼 나가고,
        // 나머지 효과는 같은 효과 5프레임 간격 규칙으로 f+1, f+6, …에 나간다(관찰: Gatling Gun 멀티캐스트 2, 횟수 값 0 → 2).
        for (var i = 0; i < Math.Max(1, card.V[Attr.Multicast]); i++)
            Cast(card, Frame + 1 + (i * MulticastGap));
    }

    private void Cast(Card card, int usedAt)
    {
        _used.Add((card, usedAt));
        Raise(new GameEvent { Kind = "BeforeItemUsed", Source = card });
        Raise(new GameEvent { Kind = "CardFired", Source = card });
    }

    private void ResolveDeath(Player dead)
    {
        var ev = new GameEvent { Kind = "PlayerDied", Player = dead };
        Raise(ev);
        foreach (var effect in _pending.Where(x => x.Event == ev).OrderByDescending(x => x.Ability.Priority).ToList())
        {
            _pending.Remove(effect);
            if (effect.Ability.Card.Alive)
                effect.Ability.Execute(new Context(effect.Ability.Card, ev));
        }
    }

    /// <summary>부활: 체력을 회복량으로 맞춘다(최대 체력 이하). 카드 정의만 보고 정했다(미확인).</summary>
    public void Revive(Player target, int amount, Card source) =>
        SetVital(target, Attr.Health, Math.Min(target.V[Attr.HealthMax], Math.Max(target.V[Attr.Health], amount)), source);

    /// <summary>기본 효과 「Base Rage Effect」: 분노한 다음 프레임에 자기 아이템의 감속과 빙결이 풀린다.</summary>
    private void Cleanse(Player player)
    {
        if (player.CleanseAt != Frame)
            return;
        foreach (var card in player.Hand)
            card.V[Attr.Slow] = card.V[Attr.Freeze] = 0;
    }

    private void RunMulticasts()
    {
        var casts = _casts.Where(x => x.Frame == Frame).ToList();
        _casts.RemoveAll(x => x.Frame <= Frame);
        foreach (var (card, _) in casts)
            if (card.Alive)
                Cast(card, Frame + 1);
    }

    public void Charge(Card card, int amount)
    {
        if (card.V[Attr.CooldownMax] <= 0)
            return;
        card.V[Attr.Cooldown] = Math.Max(0, card.V[Attr.Cooldown] - amount);
        if (card.V[Attr.Cooldown] == 0 && card.V[Attr.Freeze] <= 0)
            Ready(card);
    }

    private void Ready(Card card)
    {
        if (card.V[Attr.AmmoMax] > 0 && card.V[Attr.Ammo] <= 0)
            return;
        card.V[Attr.Cooldown] = card.V[Attr.CooldownMax];
        Use(card);
    }

    /// <summary>
    /// 남은 시간이 정확히 한 프레임(50ms)인 가속·감속은 그 프레임에 적용되지 않는다(50ms 남은 가속 → 50만 감소 관찰).
    /// 빙결은 마지막 프레임까지 멈춘다. 50ms보다 짧게 남으면 그 시간만큼만 적용된다(추정).
    /// </summary>
    public static double Progress(double time, int haste, int slow, int freeze)
    {
        if (haste == time)
            haste = 0;
        if (slow == time)
            slow = 0;
        double progress = 0;
        while (time > 0)
        {
            var step = time;
            foreach (var left in new[] { haste, slow, freeze })
                if (left > 0)
                    step = Math.Min(step, left);
            progress += freeze > 0 ? 0 : step * (haste > 0 ? 2.0 : 1.0) * (slow > 0 ? 0.5 : 1.0);
            time -= step;
            haste -= (int)step;
            slow -= (int)step;
            freeze -= (int)step;
        }
        return progress;
    }

    /// <summary>한 프레임 동안 가속(2배)·감속(0.5배)·빙결(정지)을 적용해 쿨다운을 줄인다.</summary>
    private void TickCooldowns()
    {
        foreach (var card in _cooldownOrder)
        {
            if (!card.IsItem || card.InStash || !card.Alive)
                continue;
            int haste = card.V[Attr.Haste], slow = card.V[Attr.Slow], freeze = card.V[Attr.Freeze];
            var frozen = freeze > 0;
            double progress = Progress(FrameMs, haste, slow, freeze);
            haste = Math.Max(0, haste - FrameMs);
            slow = Math.Max(0, slow - FrameMs);
            freeze = Math.Max(0, freeze - FrameMs);
            card.V[Attr.Haste] = haste;
            card.V[Attr.Slow] = slow;
            card.V[Attr.Freeze] = freeze;
            if (card.V[Attr.CooldownMax] <= 0 || card.V[Attr.CooldownDisabled] > 0)
                continue;
            // 아무리 빨라도 한 번 쓰는 데 1초(20프레임)는 걸린다(쿨다운 1850ms에 가속 중 프레임당 92 관찰).
            progress = Math.Min(progress, card.V[Attr.CooldownMax] / 20);
            card.V[Attr.Cooldown] = Math.Max(0, card.V[Attr.Cooldown] - (int)progress);
            if (card.V[Attr.Cooldown] == 0 && !frozen)
                Ready(card);
        }
    }

    // ---- 지속 효과 ----

    private void TickPlayer(Player player)
    {
        if (player.V[Attr.Enraged] > 0)
        {
            player.V[Attr.EnragedDuration] -= FrameMs;
            if (player.V[Attr.EnragedDuration] <= 0)
            {
                player.V[Attr.EnragedDuration] = 0;
                SetVital(player, Attr.Enraged, 0);
                SetVital(player, Attr.Rage, 0);
                Raise(new GameEvent { Kind = "PlayerEnrageEnded", Player = player });
            }
        }
        if (player.V[Attr.TempoGainCooldownMax] is > 0 and < 1_000_000)
        {
            // 첫 증가 시점은 전투마다 1~20프레임으로 다르고(관찰 1, 6, 9, 10, 17, 20), 그 뒤로는 21프레임 간격이다.
            // 시작 위상은 무작위로 보고, 남은 시간이 0인 프레임에 1 올린 뒤 쿨다운을 다시 채운다.
            if (Frame == 0)
                player.TempoTimer = Oracle?.TempoPhase(player.Side) ?? (Random.Next(20) * FrameMs);
            else if (player.TempoTimer <= 0)
            {
                SetVital(player, Attr.Tempo, player.V[Attr.Tempo] + 1);
                player.TempoTimer = player.V[Attr.TempoGainCooldownMax];
            }
            else
                player.TempoTimer -= FrameMs;
        }
        if (Frame % SecondPeriod == 0 && player.V[Attr.Poison] > 0)
            Measured?.Invoke(player, "poison", player.V[Attr.Poison]);
        if (Frame % SecondPeriod == 0 && player.V[Attr.Poison] > 0)
            SetVital(player, Attr.Health, player.V[Attr.Health] - player.V[Attr.Poison]);
        if (Frame % BurnPeriod == 0 && player.V[Attr.Burn] > 0)
        {
            // 방어막에는 화상이 절반만 들어간다. 매번 3%(최소 1)씩 준다. 절반이 0이면 틱 자체가 없다.
            var burn = player.V[Attr.Burn];
            var absorbed = Math.Min(player.V[Attr.Shield], burn / 2);
            Measured?.Invoke(player, "burn", player.V[Attr.Shield] > 0 && burn < 2 ? 0 : burn);
            if (absorbed > 0)
                Measured?.Invoke(player, "absorbed", absorbed);
            if (player.V[Attr.Shield] > 0 && burn < 2)
                burn = 0;
            else if (player.V[Attr.Shield] <= 0)
            {
                Measured?.Invoke(player, "burnHealth", burn);
                SetVital(player, Attr.Health, player.V[Attr.Health] - burn);
            }
            else
            {
                SetVital(player, Attr.Shield, player.V[Attr.Shield] - absorbed);
                if (absorbed < burn / 2)
                {
                    Measured?.Invoke(player, "burnHealth", burn - (2 * absorbed));
                    SetVital(player, Attr.Health, player.V[Attr.Health] - (burn - (2 * absorbed)));
                }
            }
            if (burn > 0)
                SetVital(player, Attr.Burn, burn - Math.Max(1, (int)(burn * 0.03f)));
        }
        if (Frame % SecondPeriod == 0 && player.V[Attr.HealthRegen] > 0)
            Measured?.Invoke(player, "regen", Math.Min(player.V[Attr.HealthMax], player.V[Attr.Health] + player.V[Attr.HealthRegen]) - player.V[Attr.Health]);
        if (Frame % SecondPeriod == 0 && player.V[Attr.HealthRegen] > 0)
            SetVital(player, Attr.Health,
                Math.Min(player.V[Attr.HealthMax], player.V[Attr.Health] + player.V[Attr.HealthRegen]));
    }

    /// <summary>카드 효과로 모래폭풍을 바로 시작한다. 진행(간격·피해)은 30초에 시작할 때와 같다(관찰: 223, 228, 233프레임 피해 1).</summary>
    public bool BeginSandstorm()
    {
        if (_sandstormTicks > 0)
            return false;
        _nextSandstorm = Frame;
        TickSandstorm();
        return true;
    }

    /// <summary>파괴: 그 카드는 쿨다운·효과·오라가 멈추고 가속·감속·빙결이 0이 된다(관찰: Haste 950 → 0, State 0 → 2).</summary>
    public void Disable(Card card)
    {
        // 파괴 직전 효과는 카드가 살아 있을 때 발동하고, 파괴된 뒤에도 실행된다(관찰: Boom Boom Bot 파괴와 같은 프레임에 피해 100).
        Raise(new GameEvent { Kind = "BeforeCardDestroyed", Source = card, TargetCards = [card] });
        // 날던 카드는 내려오고 「비행을 멈출 때」 효과가 발동한다(관찰: Flying 1 → 0 뒤 Bird Cage 방어막, b5f5 89·93프레임).
        if (card.V[Attr.Flying] > 0)
        {
            ChangeCard(card, Attr.Flying, 0);
            Raise(new GameEvent { Kind = "CardStoppedFlying", Source = card });
        }
        card.Alive = false;
        foreach (var attribute in new[] { Attr.Haste, Attr.Slow, Attr.Freeze })
            if (card.V[attribute] != 0)
                ChangeCard(card, attribute, 0);
        Recompute();
    }

    /// <summary>수리: 다시 살아나고 쿨다운이 처음부터 시작한다(관찰: Cooldown 5950 → 6000, State 2 → 0).</summary>
    public void Repair(Card card)
    {
        card.Alive = true;
        if (card.Has[Attr.CooldownMax])
            ChangeCard(card, Attr.Cooldown, card.V[Attr.CooldownMax]);
        Recompute();
    }

    /// <summary>30초부터 모래폭풍. 간격은 5→4→3프레임, 피해는 처음 10번은 1, 이후 2씩 는다.</summary>
    private void TickSandstorm()
    {
        if (Frame != _nextSandstorm)
            return;
        if (_sandstormTicks == 0)
            Raise(new GameEvent { Kind = "Sandstorm" });
        _sandstormTicks++;
        var damage = _sandstormTicks <= 10 ? 1 : 1 + (2 * (_sandstormTicks - 10));
        SandstormDamage += damage;
        DealDamage(Player, damage);
        DealDamage(Opponent, damage);
        _nextSandstorm += _sandstormTicks < 5 ? 5 : _sandstormTicks < 10 ? 4 : 3;
    }

    // ---- 진행 ----

    public SimulationResult Run()
    {
        try
        {
            for (Frame = 0; Frame < MaxFrames; Frame++)
            {
                if (Frame == 0)
                {
                    Raise(new GameEvent { Kind = "FightStarted" });
                    RunPending();
                }
                TickPlayer(Player);
                TickPlayer(Opponent);
                TickSandstorm();
                TickCooldowns();
                RunMulticasts();
                RunPending();
                Cleanse(Player);
                Cleanse(Opponent);
                // 「N초 동안」(TCombatDuration) 효과가 끝나면 그만큼 되돌린다(관찰 없음: 카드 정의의 DurationInMs만 보고 정함, 미확인).
                foreach (var undo in _expiries.Where(x => x.Frame <= Frame).ToList())
                {
                    _expiries.Remove(undo);
                    Interlocked.Increment(ref ExpireRun);
                    undo.Undo();
                }
                // 사용 효과가 없는 아이템의 「사용됨」 이벤트.
                foreach (var (card, _) in _used.Where(x => x.Frame <= Frame).ToList())
                    RaiseUsed(card);
                // 쓰러진 쪽의 「사망 시」 효과를 그 자리에서 모두 실행한다(우선순위 무시). 부활로 체력이 0보다 커지면 전투를 이어 간다.
                // 저장된 전투에 쓰러진 뒤 부활한 기록이 없어 카드 정의만 보고 정한 시점이다(미확인).
                foreach (var dead in new[] { Player, Opponent }.Where(p => p.V[Attr.Health] <= 0 && !(OpponentImmortal && p == Opponent)))
                    ResolveDeath(dead);
                FrameEnded?.Invoke(this);
                var playerDead = Player.V[Attr.Health] <= 0;
                var opponentDead = !OpponentImmortal && Opponent.V[Attr.Health] <= 0;
                if (playerDead || opponentDead)
                {
                    var playerWins = opponentDead
                        && (!playerDead || Player.V[Attr.Health] >= Opponent.V[Attr.Health]);
                    return new SimulationResult(playerWins ? Outcome.PlayerWins : Outcome.OpponentWins, Frame + 1, null) { Transformed = Transformed, TierMissing = TierMissing, TierSingle = TierSingle, TierRedraw = TierRedraw, AssumptionReads = _assumptionReads };
                }
            }
            return new SimulationResult(Outcome.Timeout, MaxFrames, "120초 초과") { Transformed = Transformed, TierMissing = TierMissing, TierSingle = TierSingle, TierRedraw = TierRedraw, AssumptionReads = _assumptionReads };
        }
        catch (UnsupportedEffectException e)
        {
            return new SimulationResult(Outcome.Unsupported, Frame, e.Message) { Transformed = Transformed, TierMissing = TierMissing, TierSingle = TierSingle, TierRedraw = TierRedraw, AssumptionReads = _assumptionReads };
        }
    }

    public static SimulationResult Simulate(BattleData battle, JsonElement cards, int seed) =>
        Simulate(battle, cards, seed, TransformAssumption.Default);

    public static SimulationResult Simulate(BattleData battle, JsonElement cards, int seed, TransformAssumption assumption)
    {
        try
        {
            return new Engine(battle, cards, seed) { Assumption = assumption }.Run();
        }
        catch (UnsupportedEffectException e)
        {
            return new SimulationResult(Outcome.Unsupported, 0, e.Message);
        }
    }
}
