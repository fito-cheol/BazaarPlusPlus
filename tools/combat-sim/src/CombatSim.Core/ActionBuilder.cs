using System.Text.Json;

namespace CombatSim.Core;

/// <summary>카드 효과(Action) 하나를 실행 함수로 바꾼다.</summary>
public sealed class ActionBuilder(Engine engine, Compiler compiler)
{
    /// <summary>아이템 사용으로 나갈 때 치명타가 날 수 있는 효과.</summary>
    public static readonly HashSet<string> CritActions =
    [
        "TActionPlayerDamage", "TActionPlayerShieldApply", "TActionPlayerHeal", "TActionPlayerBurnApply",
        "TActionPlayerPoisonApply", "TActionPlayerRegenApply",
    ];

    /// <summary>효과 종류 → 수치 속성, 플레이어에게 쌓이는 속성, 뒤이어 나는 이벤트, 치명타 배율 속성.</summary>
    private static readonly Dictionary<string, (string Amount, string Event, string CritBonus)> PlayerActions = new()
    {
        ["TActionPlayerDamage"] = ("DamageAmount", "CardPerformedDamage", "DamageCrit"),
        ["TActionPlayerHeal"] = ("HealAmount", "CardPerformedHeal", "HealCrit"),
        ["TActionPlayerShieldApply"] = ("ShieldApplyAmount", "CardPerformedShield", "ShieldCrit"),
        ["TActionPlayerBurnApply"] = ("BurnApplyAmount", "CardPerformedBurn", "BurnCrit"),
        ["TActionPlayerPoisonApply"] = ("PoisonApplyAmount", "CardPerformedPoison", "PoisonCrit"),
        ["TActionPlayerRegenApply"] = ("RegenApplyAmount", "CardPerformedRegen", "RegenCrit"),
        ["TActionPlayerRageApply"] = ("RageApplyAmount", "CardPerformedRage", ""),
        ["TActionPlayerTempoApply"] = ("TempoApplyAmount", "CardPerformedTempo", ""),
    };

    private static readonly CardFilter HasCooldown = (list, _) => list.Where(x => x.V[Attr.CooldownMax] > 0).ToList();
    private static readonly CardFilter NoCooldown = (list, _) => list.Where(x => x.V[Attr.CooldownMax] <= 0).ToList();
    private static readonly CardFilter CanCharge = (list, _) =>
        list.Where(x => x.V[Attr.CooldownMax] > 0 && (x.V[Attr.AmmoMax] == 0 || x.V[Attr.Ammo] > 0)).ToList();
    private static readonly CardFilter NeedsAmmo = (list, _) => list.Where(x => x.V[Attr.Ammo] < x.V[Attr.AmmoMax]).ToList();

    public Action<Context> Build(Card card, string id, JsonElement action)
    {
        var run = BuildAction(card, id, action);
        if (Compiler.Missing(action, "Cost", out var cost))
            return run;
        if (Compiler.Type(cost) != "TActionCostPlayerAttribute")
            return _ => throw new UnsupportedEffectException($"비용 {Compiler.Type(cost)}");
        var attribute = Attr.Id(cost.GetProperty("PlayerAttributeType").GetString()!);
        var price = compiler.Value(cost.GetProperty("Value"));
        return c =>
        {
            var need = (int)price(c);
            if (card.Owner.V[attribute] < need)
                return;
            engine.ChangePlayer(card.Owner, attribute, card.Owner.Base[attribute] - need, card);
            run(c);
        };
    }

    private Action<Context> BuildAction(Card card, string id, JsonElement action)
    {
        var type = Compiler.Type(action);
        if (type == "TActionAnd")
        {
            var parts = action.GetProperty("Actions").EnumerateArray().Select(a => Build(card, id, a)).ToArray();
            return c => Array.ForEach(parts, p => p(c));
        }
        if (PlayerActions.ContainsKey(type))
            return PlayerEffect(card, id, action, type);
        switch (type)
        {
            // 화상·독 제거: 대상의 화상(독)을 BurnRemoveAmount(PoisonRemoveAmount)만큼 줄이고 0 아래로는 내리지 않는다.
            // 저장된 전투에 발동 기록이 없어 카드 정의(Healthy Heart)만 보고 만들었다. 뒤이어 나는 이벤트는 모르므로 내지 않는다.
            case "TActionPlayerReviveHeal":
            {
                var targets = compiler.Players(action.GetProperty("Target"));
                return c =>
                {
                    foreach (var target in targets(c))
                    {
                        engine.Revive(target, card.V[Attr.Id("HealAmount")], card);
                        Traced(card, id, type, [target.Side]);
                    }
                };
            }
            case "TActionPlayerBurnRemove":
            case "TActionPlayerPoisonRemove":
            {
                var status = type == "TActionPlayerBurnRemove" ? Attr.Burn : Attr.Poison;
                var amountAttribute = Attr.Id(type == "TActionPlayerBurnRemove" ? "BurnRemoveAmount" : "PoisonRemoveAmount");
                if (!Compiler.Missing(action, "ReferenceValue", out _))
                    return _ => throw new UnsupportedEffectException($"{type} 참조값");
                var targets = compiler.Players(action.GetProperty("Target"));
                return c =>
                {
                    foreach (var target in targets(c))
                    {
                        var removed = Math.Min(target.V[status], card.V[amountAttribute]);
                        if (removed <= 0)
                            continue;
                        engine.ChangePlayer(target, status, target.Base[status] - removed, card);
                        Traced(card, id, type, [target.Side]);
                    }
                };
            }
            case "TActionPlayerModifyAttribute":
            {
                var targets = compiler.Players(action.GetProperty("Target"));
                var attribute = Attr.Id(action.GetProperty("AttributeType").GetString()!);
                var value = compiler.Value(action.GetProperty("Value"));
                var operation = action.GetProperty("Operation").GetString()!;
                return c =>
                {
                    foreach (var target in targets(c))
                    {
                        engine.ChangePlayer(target, attribute, Apply(target.Base[attribute], operation, value(c)), card);
                        Traced(card, id, type, [target.Side]);
                    }
                };
            }
            case "TActionCardModifyAttribute":
            {
                var limit = Compiler.Missing(action, "TargetCount", out var count) ? null : compiler.Value(count);
                var targets = compiler.Cards(
                    action.GetProperty("Target"), c => limit == null ? null : (int)limit(c), null, id);
                var attribute = Attr.Id(action.GetProperty("AttributeType").GetString()!);
                var value = compiler.Value(action.GetProperty("Value"));
                var operation = action.GetProperty("Operation").GetString()!;
                return c =>
                {
                    var list = targets(c);
                    var amount = value(c);
                    foreach (var target in list)
                        engine.ChangeCard(target, attribute, Apply(target.Base[attribute], operation, amount));
                    Traced(card, id, type, list.Select(x => x.Id).ToList());
                };
            }
            case "TActionCardHaste":
                return Timed(card, id, action, "Haste", Attr.Haste, [HasCooldown, NoCooldown], "CardPerformedHaste", "CardHasted");
            case "TActionCardSlow":
                return Timed(card, id, action, "Slow", Attr.Slow, [HasCooldown, NoCooldown], "CardPerformedSlow", "CardSlowed");
            case "TActionCardFreeze":
                return Timed(card, id, action, "Freeze", Attr.Freeze, [HasCooldown, NoCooldown], "CardPerformedFreeze", "CardFrozen");
            case "TActionCardCharge":
            {
                var (targets, amount) = Aimed(card, id, action, "Charge", [CanCharge, HasCooldown]);
                return c =>
                {
                    var list = targets(c);
                    foreach (var target in list)
                        engine.Charge(target, Reduce(amount(c), target, "PercentChargeReduction"));
                    Performed(card, id, type, list, "CardPerformedCharge", "CardCharged");
                };
            }
            case "TActionCardDisable":
            case "TActionCardRepair":
            {
                var repair = type.EndsWith("Repair");
                var name = repair ? "Repair" : "Disable";
                var count = Compiler.Missing(action, "TargetCount", out var json) ? null : compiler.Value(json);
                compiler.IncludeDisabled = repair;
                var targets = compiler.Cards(
                    action.GetProperty("Target"), c => count == null ? Count(card, name + "Targets") : (int)count(c), null, id);
                compiler.IncludeDisabled = false;
                var immunity = Attr.Id("DestroyImmunity");
                return c =>
                {
                    var list = targets(c).Where(x => repair ? !x.Alive : x.V[immunity] == 0).ToList();
                    foreach (var target in list)
                    {
                        if (repair)
                            engine.Repair(target);
                        else
                            engine.Disable(target);
                    }
                    Performed(card, id, type, list,
                        repair ? "CardPerformedRepair" : "CardPerformedDestruction", repair ? "CardRepaired" : "CardDisabled");
                };
            }
            case "TActionCardBeginSandstorm":
                return c =>
                {
                    if (engine.BeginSandstorm())
                        Traced(card, id, type, []);
                };
            case "TActionCardReload":
            {
                var (targets, amount) = Aimed(card, id, action, "Reload", [NeedsAmmo]);
                return c =>
                {
                    var list = targets(c).Where(x => x.V[Attr.Ammo] < x.V[Attr.AmmoMax]).ToList();
                    foreach (var target in list)
                        engine.ChangeCard(
                            target, Attr.Ammo, Math.Min(target.V[Attr.AmmoMax], target.V[Attr.Ammo] + amount(c)));
                    Performed(card, id, type, list, "CardPerformedReload", "CardReloaded");
                };
            }
            case "TActionCardEnchant":
            {
                // 정해진 인챈트를 붙인다. 이미 다른 인챈트가 있는 카드에 덮어쓰는 경우는 규칙을 몰라 계산 불가로 둔다.
                var name = action.GetProperty("Enchantment").GetString()!;
                var targets = compiler.Cards(
                    action.GetProperty("Target"), _ => Count(card, "EnchantTargets"), null, id);
                return c =>
                {
                    var list = targets(c);
                    foreach (var target in list)
                    {
                        if (target.Enchant != null)
                            throw new UnsupportedEffectException("인챈트 덮어쓰기");
                        engine.Enchant(target, name);
                    }
                    Traced(card, id, type, list.Select(x => x.Id).ToList());
                };
            }
            case "TActionCardEnchantRandom":
            {
                var targets = compiler.Cards(
                    action.GetProperty("Target"), _ => Count(card, "EnchantTargets"), null, id);
                var pool = action.GetProperty("Enchantments").EnumerateArray()
                    .Select(e => (Name: e.GetProperty("Enchantment").GetString()!, Weight: e.GetProperty("Weight").GetDouble()))
                    .ToList();
                return c =>
                {
                    var list = targets(c);
                    foreach (var target in list)
                        engine.Enchant(target, engine.RollEnchantment(target, pool));
                    Traced(card, id, type, list.Select(x => x.Id).ToList());
                };
            }
            case "TActionCardForceUse":
            {
                var targets = compiler.Cards(action.GetProperty("Target"), _ => null, null, id);
                return c =>
                {
                    var list = targets(c);
                    foreach (var target in list)
                        engine.Use(target);
                    Traced(card, id, type, list.Select(x => x.Id).ToList());
                };
            }
            case "TActionCardFlyingStart":
            case "TActionCardFlyingStop":
            case "TActionCardFlyingToggle":
            {
                var toggle = type.EndsWith("Toggle");
                var targets = compiler.Cards(action.GetProperty("Target"), _ => Count(card, "FlyingTargets"), null, id);
                return c =>
                {
                    var start = type.EndsWith("Start");
                    var list = targets(c).Where(x => toggle || x.V[Attr.Flying] > 0 != start).ToList();
                    foreach (var target in list)
                        engine.ChangeCard(target, Attr.Flying, target.V[Attr.Flying] > 0 ? 0 : 1);
                    Traced(card, id, type, list.Select(x => x.Id).ToList());
                    foreach (var target in list)
                        engine.Raise(new GameEvent
                        {
                            Kind = target.V[Attr.Flying] > 0 ? "CardStartedFlying" : "CardStoppedFlying",
                            Source = target,
                        });
                };
            }
            // 전투 결과에 영향을 주지 않는 보상·표시 효과.
            case "TActionGameAddToExclusionSet":
            case "TActionGameRemoveFromExclusionSet":
            case "TActionPlayerPortraitNext":
            case "TActionPlayerPortraitReset":
                return _ => { };
            default:
                return _ => throw new UnsupportedEffectException($"효과 {type}");
        }
    }

    private Action<Context> PlayerEffect(Card card, string id, JsonElement action, string type)
    {
        var (amountName, eventKind, critName) = PlayerActions[type];
        var amountAttribute = Attr.Id(amountName);
        var critBonus = critName == "" ? -1 : Attr.Id(critName);
        var reference = Compiler.Missing(action, "ReferenceValue", out var json) ? null : compiler.Value(json);
        var targets = compiler.Players(action.GetProperty("Target"));
        var canCrit = CritActions.Contains(type);
        return c =>
        {
            foreach (var target in targets(c))
            {
                var amount = (int)(reference?.Invoke(c) ?? card.V[amountAttribute]);
                if (amount <= 0)
                    continue;
                var fired = c.Event is { Kind: "CardFired" } ? c.Event : null;
                var crit = false;
                var first = false;
                if (canCrit && card.V[Attr.CritChance] > 0)
                {
                    var critAmount = (int)(amount * (2 + (card.V[critBonus] / 100.0)));
                    first = fired?.Crit == null;
                    crit = fired?.Crit
                        ?? engine.Oracle?.Crit(engine.Frame, target.Side, type, amount, critAmount, Current(target, type), card.Id)
                        ?? engine.Random.Next(100) < card.V[Attr.CritChance];
                    if (fired != null)
                        fired.Crit = crit;
                    if (crit)
                        amount = critAmount;
                }
                Apply(type, target, amount, card);
                Traced(card, id, type, [target.Side]);
                engine.Raise(new GameEvent { Kind = eventKind, Source = card, Player = target, Delta = amount });
                if (crit && first)
                    engine.Raise(new GameEvent { Kind = "CardCritted", Source = card, Player = target });
            }
        };
    }

    private static double Current(Player target, string type) =>
        type switch
        {
            "TActionPlayerBurnApply" => target.V[Attr.Burn],
            "TActionPlayerPoisonApply" => target.V[Attr.Poison],
            "TActionPlayerRegenApply" => target.V[Attr.HealthRegen],
            _ => 0,
        };

    private void Apply(string type, Player target, int amount, Card card)
    {
        switch (type)
        {
            case "TActionPlayerDamage":
                engine.DealDamage(target, amount, card);
                if (card.V[Attr.Lifesteal] > 0)
                    engine.Heal(card.Owner, (int)Math.Round(amount * card.V[Attr.Lifesteal] / 100.0), card, cleanse: false);
                break;
            case "TActionPlayerHeal":
                engine.Heal(target, amount, card);
                break;
            case "TActionPlayerRageApply":
                engine.GainRage(target, amount, card);
                break;
            default:
                engine.AddStatus(target, type switch
                {
                    "TActionPlayerShieldApply" => Attr.Shield,
                    "TActionPlayerBurnApply" => Attr.Burn,
                    "TActionPlayerPoisonApply" => Attr.Poison,
                    "TActionPlayerRegenApply" => Attr.HealthRegen,
                    _ => Attr.Tempo,
                }, amount, card);
                break;
        }
    }

    private static double Apply(double value, string operation, double amount) =>
        operation switch
        {
            "Add" => value + amount,
            "Subtract" => value - amount,
            "Multiply" => value * amount,
            _ => throw new UnsupportedEffectException($"연산 {operation}"),
        };

    private static int Reduce(double amount, Card target, string reduction) =>
        (int)(amount * (1 - (Math.Min(100, target.V[Attr.Id(reduction)]) / 100.0)));

    private static int? Count(Card card, string name) =>
        Attr.Id(name) is var id && card.V[id] > 0 ? card.V[id] : null;

    /// <summary>수치와 대상 수가 비어 있으면 카드의 「○○Amount」「○○Targets」 속성을 쓴다.</summary>
    private (CardTarget Targets, ValueFunc Amount) Aimed(
        Card card, string id, JsonElement action, string name, CardFilter[] priorities)
    {
        var amountAttribute = Attr.Id(name + "Amount");
        var amount = Compiler.Missing(action, "Value", out var value) ? _ => card.V[amountAttribute] : compiler.Value(value);
        var count = Compiler.Missing(action, "TargetCount", out var json) ? null : compiler.Value(json);
        var targets = compiler.Cards(
            action.GetProperty("Target"),
            c => count == null ? Count(card, name + "Targets") : (int)count(c),
            priorities,
            id);
        return (targets, amount);
    }

    private Action<Context> Timed(
        Card card, string id, JsonElement action, string name, int attribute, CardFilter[] priorities,
        string performed, string received)
    {
        var (targets, amount) = Aimed(card, id, action, name, priorities);
        var reduction = $"Percent{name}Reduction";
        return c =>
        {
            var list = targets(c);
            foreach (var target in list)
                engine.ChangeCard(target, attribute, target.V[attribute] + Reduce(amount(c), target, reduction));
            Performed(card, id, "TActionCard" + name, list, performed, received);
        };
    }

    private void Performed(Card card, string id, string type, List<Card> targets, string performed, string received)
    {
        Traced(card, id, type, targets.Select(x => x.Id).ToList());
        // 대상마다 이벤트가 따로 난다. 그래서 「감속시킬 때」 효과는 대상 수만큼 5프레임 간격으로 반복된다.
        foreach (var target in targets)
        {
            engine.Raise(new GameEvent { Kind = performed, Source = card, TargetCards = [target] });
            engine.Raise(new GameEvent { Kind = received, Source = target, TargetCards = [target] });
        }
    }

    private void Traced(Card card, string id, string type, IReadOnlyList<string> targets) =>
        engine.Trace?.Invoke(engine.Frame, card, id, type, targets);
}
