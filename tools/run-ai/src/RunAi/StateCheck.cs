using System.Text.Json;
using CombatSim.Core;

namespace RunAi;

/// <summary>
/// 상태 대조(statecheck, 2026-12-23): 개발용 6판의 기록된 명령을 가상 규칙에 그대로 넣고,
/// 응답 뒤 상태의 칸마다 「직전 → 직후」 변화를 기록과 비교한다. 어긋난 칸을 원인 열쇠별로 센다.
/// - 가상 상태에 칸이 없는 것(인챈트·카드 능력치·태그·변신)은 기록 쪽 변화만 세어 「가상 상태에 칸 없음」으로 둔다.
/// - 가상 상태에 있는 것(골드·수입·경험치·레벨·명성·최대 체력·아이템·스킬)은 가상 규칙의 변화와 비교한다.
/// - 전투(몬스터·PvP)는 승패가 무작위라 비교하지 않고 센다. 그 밖의 무작위 결과는 넣지 못해 「무작위 가능」 표시만 붙인다.
/// 봉인 판과 시험 갈래 판은 읽지 않는다.
/// </summary>
public static class StateCheck
{
    public static readonly string[] DevRuns = ["81c7a046", "96d3d64a", "2020bf00", "3f9b870a", "b59051c3", "e26c46a0"];
    private static readonly string[] PlayerKeys = ["Gold", "Income", "Experience", "Level", "Prestige", "HealthMax"];
    private static readonly HashSet<string> PriceKeys = ["BuyPrice", "SellPrice"];

    public static int Run(Rules rules, GameData data, string decisionsDir, string outPath)
    {
        var fields = new Dictionary<string, int[]>(); // 칸 → [잰 수, 어긋남]
        var causes = new Dictionary<string, int>();
        var examples = new Dictionary<string, List<string>>();
        var skipped = new Dictionary<string, int>();
        var visits = new HashSet<string>();
        int held = 0, heldKnown = 0; // 가상 상태에 있는 칸의 어긋남 수, 그중 원인을 아는 것
        var drift = new Dictionary<string, int>(); // 칸별 (기록 변화 − 가상 변화)의 합: 시점만 다르면 0에 가깝다
        // 아이템 능력치가 바뀐 순간(같은 id·같은 등급, 엔진이 구한 기본값으로 오라를 뺌)을 원인별로 모은다(2026-12-23 BPP 요청).
        var pvpDays = new SortedDictionary<int, (int Boards, int Hand, int Grown, int Unsplit, Dictionary<string, int> Sum)>();
        var grow = new Dictionary<string, (HashSet<string> Moments, int Changes, Dictionary<string, int> Sum, Dictionary<string, int> Sources)>();
        void Grow(string cause, string moment, string source, string key, int delta)
        {
            if (!grow.TryGetValue(cause, out var g))
                grow[cause] = g = ([], 0, [], []);
            g.Moments.Add(moment);
            g.Sum[key] = g.Sum.GetValueOrDefault(key) + delta;
            g.Sources[source] = g.Sources.GetValueOrDefault(source) + 1;
            grow[cause] = g with { Changes = g.Changes + 1 };
        }
        void Field(string f, bool miss)
        {
            if (!fields.TryGetValue(f, out var v))
                fields[f] = v = new int[2];
            v[0]++;
            if (miss)
                v[1]++;
        }
        void Cause(string key, string ex)
        {
            causes[key] = causes.GetValueOrDefault(key) + 1;
            if (!examples.TryGetValue(key, out var l))
                examples[key] = l = [];
            if (l.Count < 3)
                l.Add(ex);
        }
        string Name(string? id) => id != null && data.HasCard(id.ToLowerInvariant()) ? GameData.Str(data.Card(id.ToLowerInvariant()), "InternalName") : id ?? "?";

        foreach (var run in DevRuns)
        {
            var file = Path.Combine(decisionsDir, run + ".jsonl");
            if (!File.Exists(file))
                continue;
            var lines = File.ReadAllLines(file).Select(l => JsonDocument.Parse(l).RootElement).ToList();
            var hero = lines.Select(l => l.GetProperty("args")).Where(a => a.ValueKind == JsonValueKind.Object && a.TryGetProperty("selectedHero", out _))
                .Select(a => a.GetProperty("selectedHero").GetString()).FirstOrDefault() ?? "";
            foreach (var d in lines)
            {
                var b = d.GetProperty("before");
                if (b.ValueKind != JsonValueKind.Object || !d.TryGetProperty("after", out var a) || a.ValueKind != JsonValueKind.Object)
                    continue;
                var cmd = d.GetProperty("command").GetString()!;
                var args = d.GetProperty("args");
                var tag = $"{run}#{d.GetProperty("seq").GetInt32()} D{Num(b, "day")}";
                var chosen = Str(args, "instanceId") ?? Str(args, "id") ?? Str(args, "cardId");
                var chosenView = chosen == null ? (JsonElement?)null : Find(b, "selection", chosen) ?? Find(b, "items", chosen);
                var where = $"{cmd} {(chosenView is { } cv ? Name(Str(cv, "template")) : "")} @{Name(Str(b, "encounter"))}".Trim();

                // 1) 가상 상태에 칸이 없는 변화: 기록의 직전·직후 카드를 id로 맞춰 본다.
                var bi = Owned(b);
                var ai = Owned(a);
                (Dictionary<string, double[]>? Before, Dictionary<string, double[]>? After)? bases = null;
                var events = d.GetProperty("events").EnumerateArray().Select(x => x.GetString()).ToHashSet();
                var growCause = GrowCause(data, cmd, b, chosenView, events);
                if (growCause.StartsWith("전투") && Str(chosenView ?? default, "template") == "00000000-0000-0000-0000-000000000000")
                {
                    // PvP 직전 내 손 카드: 엔진이 오라를 빼 구한 기본값이 등급표 + 인챈트 값과 다른 카드(영구 증가로 봄).
                    var board = BaseBoard(data, b);
                    var day = Num(b, "day");
                    var e = pvpDays.TryGetValue(day, out var e0) ? e0 : (Boards: 0, Hand: 0, Grown: 0, Unsplit: 0, Sum: new Dictionary<string, int>());
                    e.Boards++;
                    foreach (var it in b.GetProperty("items").EnumerateArray().Where(x => Str(x, "section") == "Hand" && (Str(x, "owner") ?? "Player") == "Player"))
                    {
                        e.Hand++;
                        var template = (Str(it, "template") ?? "").ToLowerInvariant();
                        if (board == null || !board.TryGetValue(Str(it, "id")!, out var baseValues) || !data.HasCard(template))
                        {
                            e.Unsplit++;
                            continue;
                        }
                        var expect = data.TierAttributes(template, Math.Max(0, Array.IndexOf(GameData.Tiers, Str(it, "tier"))));
                        if (Str(it, "enchant") is { } en)
                            foreach (var (k, ev) in EnchantAttrs(data, template, en))
                                expect[k] = expect.GetValueOrDefault(k) + ev;
                        var grown = false;
                        foreach (var (k, tv) in expect)
                        {
                            if (PriceKeys.Contains(k) || k is "Cooldown" or "Ammo" or "Charge" or "Freeze" or "Slow" or "Haste" or "Multicast" or "CooldownMax")
                                continue;
                            var diff = (int)Math.Round(baseValues[Attr.Id(k)] - tv);
                            if (diff != 0)
                            {
                                grown = true;
                                e.Sum[k] = e.Sum.GetValueOrDefault(k) + diff;
                            }
                        }
                        e.Grown += grown ? 1 : 0;
                    }
                    pvpDays[day] = e;
                }
                foreach (var (id, after) in ai)
                {
                    var template = Str(after, "template") ?? "";
                    var tier = Math.Max(0, Array.IndexOf(GameData.Tiers, Str(after, "tier")));
                    var known = data.HasCard(template.ToLowerInvariant());
                    if (bi.TryGetValue(id, out var before))
                    {
                        Field("카드 종류(변신)", false);
                        if (Str(before, "template") != template)
                        {
                            fields["카드 종류(변신)"][1]++;
                            Cause($"칸 없음: 변신 / {where}", $"{tag} {Name(Str(before, "template"))}→{Name(template)}");
                        }
                        Field("인챈트", false);
                        if (Str(before, "enchant") != Str(after, "enchant"))
                        {
                            fields["인챈트"][1]++;
                            Cause($"칸 없음: 인챈트 붙음 / {where}", $"{tag} {Name(template)} {Str(after, "enchant")}");
                        }
                        Field("태그", false);
                        if (Tags(before) != Tags(after))
                        {
                            fields["태그"][1]++;
                            Cause($"칸 없음: 태그 바뀜 / {where}", $"{tag} {Name(template)} {Tags(before)}→{Tags(after)}");
                        }
                        // 등급이 같을 때만 능력치 변화를 센다(등급 올림은 가상 규칙이 다룬다).
                        if (Str(before, "tier") == Str(after, "tier"))
                            foreach (var key in Attrs(before).Keys.Union(Attrs(after).Keys))
                            {
                                if (PriceKeys.Contains(key) || key is "Cooldown" or "Ammo" or "Charge" or "Freeze" or "Slow" or "Haste")
                                    continue;
                                var rd0 = Attrs(after).GetValueOrDefault(key) - Attrs(before).GetValueOrDefault(key);
                                if (rd0 != 0)
                                {
                                    bases ??= (BaseBoard(data, b), BaseBoard(data, a));
                                    var g0 = bases.Value.Before?.GetValueOrDefault(id)?[Attr.Id(key)];
                                    var g1 = bases.Value.After?.GetValueOrDefault(id)?[Attr.Id(key)];
                                    var src = chosenView is { } cv2 ? Name(Str(cv2, "template")) : Name(Str(b, "encounter"));
                                    if (g0 == null || g1 == null)
                                        Grow("가르지 못함(엔진이 보드를 못 세움)", tag, src, key, rd0);
                                    else if (Math.Abs(g0.Value - g1.Value) >= 0.5)
                                        Grow(growCause, tag, src, key, (int)Math.Round(g1.Value - g0.Value));
                                }
                                Field("카드 능력치", false);
                                if (Attrs(before).GetValueOrDefault(key) != Attrs(after).GetValueOrDefault(key))
                                {
                                    fields["카드 능력치"][1]++;
                                    Cause($"칸 없음: 능력치 {key} / {where}", $"{tag} {Name(template)} {Attrs(before).GetValueOrDefault(key)}→{Attrs(after).GetValueOrDefault(key)}");
                                }
                            }
                    }
                    else
                    {
                        Field("새 카드 인챈트", Str(after, "enchant") != null);
                        if (Str(after, "enchant") is { } en)
                            Cause($"칸 없음: 처음부터 인챈트 / {where}", $"{tag} {Name(template)} {en}");
                        if (known)
                        {
                            var baseAttrs = data.TierAttributes(template.ToLowerInvariant(), tier);
                            var diff = Attrs(after).Where(kv => !PriceKeys.Contains(kv.Key) && baseAttrs.TryGetValue(kv.Key, out var bv) && bv != kv.Value).Select(kv => kv.Key).ToList();
                            Field("새 카드 능력치(기본값과)", diff.Count > 0);
                            if (diff.Count > 0)
                                Cause($"칸 없음: 처음부터 능력치 다름 {string.Join(",", diff.Order())} / {where}", $"{tag} {Name(template)}");
                        }
                    }
                }

                // 등급이 바뀐 아이템(합치기·등급 올림)은 능력치 변화를 따로 센다.
                foreach (var (id, after) in ai)
                    if (bi.TryGetValue(id, out var before) && Str(before, "tier") != Str(after, "tier") && Str(before, "template") == Str(after, "template"))
                        Grow("합치기·등급 올림(등급 바뀜, 능력치는 등급표)", tag, Name(Str(after, "template")), "등급", 1);

                // 2) 가상 상태에 있는 칸: 기록 명령을 가상 규칙에 넣어 변화를 비교한다.
                var restored = rules.FromSnapshot(b, hero);
                if (restored == null)
                {
                    skipped["되살리기 실패"] = skipped.GetValueOrDefault("되살리기 실패") + 1;
                    continue;
                }
                var s = restored.State;
                // 선택지 개수: 만남에 처음 들어간 화면마다 가상 규칙으로 한 번 뽑아 개수를 견준다(어떤 카드인지는 무작위라 보지 않음).
                if (Str(b, "state") == "Encounter" && s.Encounter != null && data.HasCard(s.Encounter) && visits.Add($"{run}/{Num(b, "day")}/{Num(b, "hour")}/{s.Encounter}"))
                {
                    var real = b.GetProperty("selection").GetArrayLength();
                    var sample = rules.SampleShop(s, new Random(Num(b, "day") * 100 + Num(b, "hour")));
                    var missCount = sample.Count != real;
                    Field("선택지 개수(만남 첫 화면)", missCount);
                    if (missCount)
                        Cause($"선택지 개수 / {Name(s.Encounter)}", $"{tag} 기록 {real} 가상 {sample.Count} (스킬 기록 {b.GetProperty("selection").EnumerateArray().Count(x => Str(x, "type") == "Skill")} 가상 {sample.Count(o => o.Kind == "Skill")})");
                }
                GameAction? act = cmd switch
                {
                    "SelectItem" or "SelectSkill" or "SelectEncounter" => restored.OfferIds.IndexOf(chosen ?? "") is var i and >= 0
                        ? new GameAction(s.Phase switch { Phase.Choice => "Encounter", Phase.Shop => "Buy", _ => "Pick" }, i) : null,
                    "SellCard" => s.Items.FindIndex(x => x.Id == chosen) is var k and >= 0 ? new GameAction("Sell", k) : null,
                    "ReRollSelection" => new GameAction("Reroll"),
                    "ExitCurrentState" => new GameAction("Exit"),
                    // 옮기기(2026-12-23): 가상 판에서 그 카드를 기록의 구역·칸으로 옮긴다. 자료에 옮길 때 발동하는 트리거는 없다.
                    "MoveItem" => s.Items.FindIndex(x => x.Id == chosen) is var mi and >= 0 ? new GameAction("Move", mi) : null,
                    // 받침대(2026-12-23): 가상 판의 받침대 고르기 화면을 열고, 기록이 고른 카드(후보 이름 칸에 카드 id)를 고른다.
                    "CommitToPedestal" => rules.OpenPedestal(s, new Random(1)) && s.Offers.FindIndex(o => o.Name == chosen) is var pi and >= 0 ? new GameAction("Pick", pi) : null,
                    _ => null,
                };
                if (act == null)
                {
                    skipped[$"명령을 가상 행동으로 못 바꿈: {cmd}"] = skipped.GetValueOrDefault($"명령을 가상 행동으로 못 바꿈: {cmd}") + 1;
                    continue;
                }
                // 고르기 화면 안의 전투 단계(예: Epic Battle의 Anaconda)도 만남 첫 화면의 전투와 같이 비교하지 않는다(2026-12-23).
                if (act.Kind is "Encounter" or "Pick" && act.Index < s.Offers.Count
                    && (s.Offers[act.Index].Template == "pvp" || data.HasCard(s.Offers[act.Index].Template) && GameData.Str(data.Card(s.Offers[act.Index].Template), "Type") == "CombatEncounter"))
                {
                    skipped["전투(승패 무작위, 비교 안 함)"] = skipped.GetValueOrDefault("전투(승패 무작위, 비교 안 함)") + 1;
                    continue;
                }
                var v = s.Clone();
                var unsolvedBefore = Spawner.ThreadUnsolved;
                var estBefore = v.EffectsEstimated;
                try
                {
                    if (act.Kind == "Move")
                    {
                        var moved = v.Items[act.Index];
                        moved.Section = Str(args, "targetSection") ?? moved.Section;
                        moved.Socket = args.GetProperty("desiredSockets").EnumerateArray().Select(x => int.Parse(x.GetString()![7..])).Min();
                    }
                    else
                        rules.Apply(v, act, LookaheadAgent.NoFight.Instance, new Random(1));
                }
                catch (Exception e)
                {
                    Cause($"적용 실패: {e.GetType().Name} / {cmd}", $"{tag} {e.Message[..Math.Min(60, e.Message.Length)]}");
                    continue;
                }
                var flag = Spawner.ThreadUnsolved > unsolvedBefore ? " [못 푼 효과]" : v.EffectsEstimated > estBefore ? " [추정 효과]" : "";
                var vp = new Dictionary<string, (int B, int A)>
                {
                    ["Gold"] = (s.Gold, v.Gold), ["Income"] = (s.Income, v.Income), ["Experience"] = (s.Xp + s.Level * Rules.XpPerLevel, v.Xp + v.Level * Rules.XpPerLevel),
                    ["Level"] = (s.Level, v.Level), ["Prestige"] = (s.Prestige, v.Prestige), ["HealthMax"] = (s.HealthMax, v.HealthMax),
                };
                var xpTiming = false; // 이 결정에서 경험치가 1만큼 어긋났나(만남 고를 때 주나, 나갈 때 주나의 시점 차이)
                foreach (var key in PlayerKeys)
                {
                    var rb = P(b, key) + (key == "Experience" ? P(b, "Level") * Rules.XpPerLevel : 0);
                    var ra = P(a, key) + (key == "Experience" ? P(a, "Level") * Rules.XpPerLevel : 0);
                    var miss = ra - rb != vp[key].A - vp[key].B;
                    drift[key] = drift.GetValueOrDefault(key) + (ra - rb) - (vp[key].A - vp[key].B);
                    Field("플레이어 " + key, miss);
                    if (miss && key == "Experience" && Math.Abs((ra - rb) - (vp[key].A - vp[key].B)) == 1)
                        xpTiming = true;
                    var timing = miss && (key == "Experience" ? xpTiming : key is "Level" or "HealthMax" && xpTiming);
                    // 날 바뀜 수입(2026-12-23): 가상 판은 만남을 고를 때 시간을 넘기고 기록은 만남이 끝날 때 넘긴다. 만남 중간 화면에서 되살린 가상 상태는
                    // 이미 넘긴 것으로 치지 못해 날이 바뀌지 않는다. 기록에 날 바뀜·수입 이벤트가 있고 골드 차이가 정확히 수입일 때만 이 원인으로 센다.
                    var dayIncome = miss && key == "Gold" && events.Contains("RunDayChanged") && events.Contains("PlayerIncomeGained")
                        && v.Day == s.Day && (ra - rb) - (vp[key].A - vp[key].B) == P(b, "Income");
                    if (miss)
                    {
                        Cause(dayIncome ? "[원인 앎] 날을 넘기는 시점 차이(만남 고를 때/끝날 때)에 따른 수입"
                            : timing ? $"[원인 앎] 경험치 1을 주는 시점 차이(만남 고를 때/나갈 때){(key == "Experience" ? "" : "에 따른 " + key)}" : $"{key}{flag} / {where}",
                            $"{tag} 기록 {rb}→{ra} 가상 {vp[key].B}→{vp[key].A} {where}");
                        heldKnown += timing || dayIncome ? 1 : 0;
                        held++;
                    }
                }
                // 3) 2026-12-23부터 가상 카드에 생긴 칸(인챈트, 영구 능력치)을 같은 id·같은 등급 아이템끼리 비교한다.
                //    기록 능력치 변화에는 위치 효과(오라)도 섞여 있어, 가상 0·기록 변화는 「오라 또는 못 푼 효과」로 따로 센다.
                foreach (var vc in v.Items)
                {
                    var sc = s.Items.FirstOrDefault(x => x.Id == vc.Id);
                    if (sc == null || sc.Tier != vc.Tier || !bi.TryGetValue(vc.Id, out var rb2) || !ai.TryGetValue(vc.Id, out var ra2) || Str(rb2, "tier") != Str(ra2, "tier"))
                        continue;
                    var rEn = Str(ra2, "enchant") != Str(rb2, "enchant");
                    var vEn = vc.Enchant != sc.Enchant;
                    Field("가상 비교: 인챈트 붙음", rEn != vEn || rEn && Str(ra2, "enchant") != vc.Enchant);
                    if (rEn != vEn || rEn && Str(ra2, "enchant") != vc.Enchant)
                        Cause($"가상 비교: 인챈트{flag} / {where}", $"{tag} {vc.Name} 기록 {Str(rb2, "enchant")}→{Str(ra2, "enchant")} 가상 {sc.Enchant}→{vc.Enchant}");
                    var enchAttrs = vEn && vc.Enchant != null ? EnchantAttrs(data, vc.Template, vc.Enchant) : [];
                    foreach (var key in Attrs(rb2).Keys.Union(Attrs(ra2).Keys).Union(vc.AttrBonus.Keys).Union(vc.DayBonus.Keys).Union(enchAttrs.Keys).Distinct())
                    {
                        if (PriceKeys.Contains(key) || key is "Cooldown" or "Ammo" or "Charge" or "Freeze" or "Slow" or "Haste")
                            continue;
                        var rd = Attrs(ra2).GetValueOrDefault(key) - Attrs(rb2).GetValueOrDefault(key);
                        var vd = vc.AttrBonus.GetValueOrDefault(key) - sc.AttrBonus.GetValueOrDefault(key) + vc.DayBonus.GetValueOrDefault(key) - sc.DayBonus.GetValueOrDefault(key) + enchAttrs.GetValueOrDefault(key);
                        if (rd == 0 && vd == 0)
                            continue;
                        var bucket = vd == 0 ? "기록만 바뀜(오라 또는 못 푼 효과)" : rd == 0 ? "가상만 바뀜" : rd == vd ? "같음" : "값 다름";
                        if (bucket == "기록만 바뀜(오라 또는 못 푼 효과)")
                        {
                            // 전투 엔진이 기록 값에서 오라를 빼 구하는 기본값을 직전·직후 보드에 모두 써 본다(엔진은 읽고 부르기만 함).
                            // 기본값이 같으면 오라 변화, 다르면 카드 자체가 바뀐 것(못 푼 효과), 엔진이 보드를 못 세우면 가르지 못함.
                            bases ??= (BaseBoard(data, b), BaseBoard(data, a));
                            var b0 = bases.Value.Before?.GetValueOrDefault(vc.Id)?[Attr.Id(key)];
                            var b1 = bases.Value.After?.GetValueOrDefault(vc.Id)?[Attr.Id(key)];
                            bucket = b0 == null || b1 == null ? "기록만 바뀜: 가르지 못함(엔진이 보드를 못 세움)"
                                : Math.Abs(b0.Value - b1.Value) < 0.5 ? "기록만 바뀜: 오라(기본값 같음)" : "기록만 바뀜: 기본값 바뀜(못 푼 효과)";
                            if (bucket.EndsWith("(못 푼 효과)"))
                                Cause($"가상 비교: 기본값 바뀜(못 푼 효과){flag} / {where}", $"{tag} {vc.Name} {key} 기록 {rd:+0;-0} 기본값 {b0}→{b1}");
                        }
                        Field("가상 비교: 능력치 변화 " + bucket, bucket != "같음");
                        if (bucket is "가상만 바뀜" or "값 다름")
                            Cause($"가상 비교: 능력치 {bucket}{flag} / {where}", $"{tag} {vc.Name} {key} 기록 {rd:+0;-0} 가상 {vd:+0;-0}");
                    }
                }

                // 4) 새로 생긴 아이템의 인챈트(2026-12-23): 기록과 가상에서 같은 종류로 새로 생긴 아이템끼리 짝지어 인챈트를 비교한다.
                //    가상에 그 종류가 새로 생기지 않았으면 아이템 칸에서 이미 세므로 여기서는 빼고, 둘 다 인챈트가 있는데 이름만 다르면 무작위로 본다.
                {
                    var vNew = v.Items.Where(x => !s.Items.Any(y => y.Id == x.Id)).ToList();
                    foreach (var (id, after) in ai)
                    {
                        if (bi.ContainsKey(id) || Str(after, "section") is not ("Hand" or "Stash"))
                            continue;
                        var tpl = (Str(after, "template") ?? "").ToLowerInvariant();
                        var vm = vNew.FirstOrDefault(x => x.Template == tpl);
                        if (vm == null)
                            continue;
                        vNew.Remove(vm);
                        var ren = Str(after, "enchant");
                        var miss = ren != vm.Enchant;
                        var random = miss && ren != null && vm.Enchant != null;
                        Field("가상 비교: 새 카드 인챈트", miss && !random);
                        if (miss)
                            Cause(random ? "[원인 앎] 무작위로 붙은 인챈트가 다름" : $"가상 비교: 새 카드 인챈트{flag} / {where}", $"{tag} {vm.Name} 기록 {ren ?? "없음"} 가상 {vm.Enchant ?? "없음"}");
                    }
                }

                foreach (var (label, isSkill) in new[] { ("아이템(종류·등급)", false), ("스킬", true) })
                {
                    var rDelta = Delta(Multiset(b, isSkill), Multiset(a, isSkill));
                    var vDelta = Delta(VMultiset(s, isSkill), VMultiset(v, isSkill));
                    var miss = rDelta != vDelta;
                    Field(label, miss);
                    if (miss)
                    {
                        // 뺀 카드가 같고 새로 생긴 카드 수가 같으면 무작위로 뽑힌 카드만 다른 것으로 본다(결정마다 같은 난수를 써서 기록과 같은 카드를 뽑을 수 없음).
                        var rp = Pretty(rDelta, Name).Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        var vParts = Pretty(vDelta, Name).Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        var sameShape = rp.Where(x => x.StartsWith('-')).OrderBy(x => x).SequenceEqual(vParts.Where(x => x.StartsWith('-')).OrderBy(x => x))
                            && rp.Count(x => x.StartsWith('+')) == vParts.Count(x => x.StartsWith('+')) && rp.Any(x => x.StartsWith('+'));
                        Cause(sameShape ? $"[원인 앎] 무작위로 생긴 카드가 다름(개수 같음) {label}" : $"{label}{flag} / {where}",
                            $"{tag} 기록 {Pretty(rDelta, Name)} 가상 {Pretty(vDelta, Name)}");
                    }
                }
            }
        }

        using var w = new StreamWriter(outPath);
        void Out(string line)
        {
            Console.WriteLine(line);
            w.WriteLine(line);
        }
        Out("## 칸별 어긋남");
        Out("| 칸 | 잰 수 | 어긋남 | 비율 |");
        Out("|---|---|---|---|");
        foreach (var (f, v) in fields.OrderByDescending(x => x.Value[1]))
            Out($"| {f} | {v[0]} | {v[1]} | {(v[0] == 0 ? 0 : (double)v[1] / v[0]):P1} |");
        Out("");
        Out($"가상 상태에 있는 칸(플레이어 6칸) 어긋남 {held}, 그중 원인 앎(경험치 시점) {heldKnown}, 모름 {held - heldKnown}");
        Out("");
        Out("## 아이템 능력치가 바뀐 순간(오라를 뺀 기본값 변화) 원인별");
        Out("같은 id·같은 등급 아이템. 기본값 = 전투 엔진이 기록 값에서 오라를 빼 구한 값(직전·직후 보드). 순간 = 결정 수, 변화 = 아이템×능력치 수.");
        Out("| 원인 | 순간 | 변화 | 능력치 합(큰 것 6개) | 대표 출처(고른 카드·만남) |");
        Out("|---|---|---|---|---|");
        foreach (var (cause, g) in grow.OrderByDescending(x => x.Value.Moments.Count))
            Out($"| {cause} | {g.Moments.Count} | {g.Changes} | {string.Join(", ", g.Sum.OrderByDescending(x => Math.Abs(x.Value)).Take(6).Select(x => $"{x.Key} {x.Value:+0;-0}"))} | {string.Join(", ", g.Sources.OrderByDescending(x => x.Value).Take(5).Select(x => $"{x.Key} {x.Value}"))} |");
        Out("");
        Out("## 실제 PvP 직전 손 카드 중 기본값이 등급표 + 인챈트와 다른 카드(날별)");
        Out("기본값 = 전투 엔진이 기록 값에서 오라를 뺀 값. 가격·쿨다운·탄약·Multicast는 뺌. 「가르지 못함」 = 엔진이 보드를 못 세움.");
        Out("| 날 | 보드 | 손 카드 | 다른 카드 | 비율 | 가르지 못함 | 차이 합(큰 것 5개) |");
        Out("|---|---|---|---|---|---|---|");
        foreach (var (day, e) in pvpDays)
            Out($"| {day} | {e.Boards} | {e.Hand} | {e.Grown} | {(e.Hand - e.Unsplit > 0 ? 100.0 * e.Grown / (e.Hand - e.Unsplit) : 0):F0}% | {e.Unsplit} | {string.Join(", ", e.Sum.OrderByDescending(x => Math.Abs(x.Value)).Take(5).Select(x => $"{x.Key} {x.Value:+0;-0}"))} |");
        Out("");
        Out("## 칸별 누적 차이(기록 변화 − 가상 변화의 합, 비교한 결정만)");
        foreach (var (k, v) in drift)
            Out($"- {k}: {v:+#;-#;0}");
        Out("");
        Out("## 비교하지 않은 결정");
        foreach (var (k, v) in skipped.OrderByDescending(x => x.Value))
            Out($"- {k}: {v}");
        Out("");
        Out("## 원인 열쇠별 어긋남(칸 / 명령 고른 것 @만남)");
        Out("| 원인 열쇠 | 수 | 예 |");
        Out("|---|---|---|");
        foreach (var (k, v) in causes.OrderByDescending(x => x.Value))
            Out($"| {k.Replace("|", "/")} | {v} | {string.Join(" ; ", examples[k]).Replace("|", "/")} |");
        return 0;
    }

    private static Dictionary<string, JsonElement> Owned(JsonElement s)
    {
        var r = new Dictionary<string, JsonElement>();
        foreach (var list in new[] { "items", "skills" })
            if (s.TryGetProperty(list, out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var it in arr.EnumerateArray())
                    if (Str(it, "id") is { } id && (list == "skills" || Str(it, "section") is "Hand" or "Stash"))
                        r[id] = it;
        return r;
    }

    private static string Tags(JsonElement c) =>
        string.Join(",", new[] { "tags", "hidden_tags" }.SelectMany(k => c.TryGetProperty(k, out var t) && t.ValueKind == JsonValueKind.Array
            ? t.EnumerateArray().Select(x => x.ToString()) : []).Order());

    /// <summary>
    /// 기록 보드(내 손·보관함·스킬, 기록 값 = 오라 포함)를 전투 엔진에 넣어 엔진이 거꾸로 구한 기본값을 카드 id별로 돌려준다.
    /// 상대는 빈 보드. 엔진이 못 세우면(지원 안 하는 효과 등) null.
    /// </summary>
    private static Dictionary<string, double[]>? BaseBoard(GameData data, JsonElement snap)
    {
        try
        {
            var battle = new BattleData
            {
                Id = "statecheck", Day = Num(snap, "day"),
                Player = new() { ["Health"] = P(snap, "HealthMax"), ["HealthMax"] = P(snap, "HealthMax"), ["RageMax"] = 100, ["EnragedDurationMax"] = 5000 },
                Opponent = new() { ["Health"] = 1, ["HealthMax"] = 1 },
            };
            foreach (var list in new[] { "items", "skills" })
                foreach (var it in snap.GetProperty(list).EnumerateArray())
                {
                    if (Str(it, "owner") is { } owner && owner != "Player")
                        continue;
                    var template = (Str(it, "template") ?? "").ToLowerInvariant();
                    if (!data.HasCard(template))
                        return null;
                    var def = data.Card(template);
                    var section = list == "skills" ? "Skills" : Str(it, "section") ?? "Hand";
                    if (section is not ("Hand" or "Stash" or "Skills"))
                        continue;
                    battle.Cards.Add(new CardData
                    {
                        Id = Str(it, "id")!, Template = template, Name = GameData.Str(def, "InternalName"), Type = GameData.Str(def, "Type"),
                        IsPlayer = true, Section = section, Socket = Str(it, "socket") is { Length: > 7 } sk && sk.StartsWith("Socket_") ? int.Parse(sk[7..]) : -1,
                        Size = GameData.Str(def, "Size"), Tier = Str(it, "tier") ?? "Bronze", Enchant = Str(it, "enchant"),
                        Tags = it.TryGetProperty("tags", out var t) && t.ValueKind == JsonValueKind.Array ? [.. t.EnumerateArray().Select(x => x.GetString()!)] : GameData.Strs(def, "Tags"),
                        HiddenTags = it.TryGetProperty("hidden_tags", out var h) && h.ValueKind == JsonValueKind.Array ? [.. h.EnumerateArray().Select(x => x.GetString()!)] : GameData.Strs(def, "HiddenTags"),
                        Heroes = GameData.Strs(def, "Heroes"), Attrs = Attrs(it), AttrsAreBase = false,
                    });
                }
            var engine = new Engine(battle, data.Cards, 1);
            return engine.AllCards.Where(c => c.Data.IsPlayer).ToDictionary(c => c.Data.Id, c => (double[])c.Base.Clone());
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>능력치가 바뀐 결정의 원인 갈래: 명령, 고른 카드 종류, 응답 이벤트(날·시간 바뀜)로 나눈다.</summary>
    private static string GrowCause(GameData data, string cmd, JsonElement b, JsonElement? chosen, HashSet<string?> events)
    {
        var chosenType = chosen is { } c ? Str(c, "type") : null;
        var chosenTemplate = (chosen is { } c2 ? Str(c2, "template") : null) ?? "";
        var enc = (Str(b, "encounter") ?? "").ToLowerInvariant();
        var encType = data.HasCard(enc) ? GameData.Str(data.Card(enc), "Type") : "";
        var paid = chosen is { } p && p.TryGetProperty("buy", out var buy) && buy.ValueKind == JsonValueKind.Number && buy.GetInt32() > 0;
        var cause = cmd switch
        {
            "SellCard" => "카드를 팔 때",
            "MoveItem" => "옮기기",
            "ReRollSelection" => "새로고침",
            "CommitToPedestal" => "받침대",
            "InitializeRun" => "판 시작",
            "ExitCurrentState" => "만남에서 나가기",
            "SelectSkill" => "스킬 고르기",
            "SelectEncounter" when chosenTemplate == "00000000-0000-0000-0000-000000000000"
                || data.HasCard(chosenTemplate.ToLowerInvariant()) && GameData.Str(data.Card(chosenTemplate.ToLowerInvariant()), "Type") == "CombatEncounter" => "전투(뒤 결과 포함)",
            "SelectEncounter" => "만남 고르기",
            "SelectItem" when chosenType == "Item" && paid && encType != "EventEncounter" => "카드를 살 때(상점)",
            "SelectItem" when chosenType == "Item" => "이벤트에서 아이템 받기",
            "SelectItem" => "이벤트 단계 고르기(" + (chosenType ?? "?") + ")",
            _ => cmd,
        };
        if (events.Contains("RunDayChanged"))
            cause += " + 날 바뀜";
        else if (events.Contains("RunHourChanged"))
            cause += " + 시간 바뀜";
        return cause;
    }

    private static Dictionary<string, int> EnchantAttrs(GameData data, string template, string enchant)
    {
        var result = new Dictionary<string, int>();
        if (data.HasCard(template) && data.Card(template).TryGetProperty("Enchantments", out var all) && all.ValueKind == JsonValueKind.Object
            && all.TryGetProperty(enchant, out var e) && e.TryGetProperty("Attributes", out var attrs) && attrs.ValueKind == JsonValueKind.Object)
            foreach (var x in attrs.EnumerateObject())
                if (x.Value.ValueKind == JsonValueKind.Number)
                    result[x.Name] = (int)x.Value.GetDouble();
        return result;
    }

    private static Dictionary<string, int> Attrs(JsonElement c)
    {
        var r = new Dictionary<string, int>();
        if (c.TryGetProperty("attrs", out var a) && a.ValueKind == JsonValueKind.Object)
            foreach (var p in a.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.Number)
                    r[p.Name] = (int)p.Value.GetDouble();
        return r;
    }

    private static List<string> Multiset(JsonElement s, bool skills) =>
        s.TryGetProperty(skills ? "skills" : "items", out var arr) && arr.ValueKind == JsonValueKind.Array
            ? arr.EnumerateArray().Where(it => skills || Str(it, "section") is "Hand" or "Stash")
                .Select(it => $"{(Str(it, "template") ?? "").ToLowerInvariant()}:{Math.Max(0, Array.IndexOf(GameData.Tiers, Str(it, "tier")))}").ToList()
            : [];

    private static List<string> VMultiset(RunState s, bool skills) =>
        (skills ? s.Skills : s.Items.Where(i => i.Section is "Hand" or "Stash")).Select(c => $"{c.Template}:{c.Tier}").ToList();

    /// <summary>직전 → 직후 다중집합 차이(「+이름:등급」「-이름:등급」 정렬 문자열).</summary>
    private static string Delta(List<string> before, List<string> after)
    {
        var count = new Dictionary<string, int>();
        foreach (var x in after)
            count[x] = count.GetValueOrDefault(x) + 1;
        foreach (var x in before)
            count[x] = count.GetValueOrDefault(x) - 1;
        return string.Join(" ", count.Where(kv => kv.Value != 0).OrderBy(kv => kv.Key)
            .SelectMany(kv => Enumerable.Repeat((kv.Value > 0 ? "+" : "-") + kv.Key, Math.Abs(kv.Value))));
    }

    private static string Pretty(string delta, Func<string?, string> name) =>
        delta == "" ? "(없음)" : string.Join(" ", delta.Split(' ').Select(x => x[0] + name(x[1..x.LastIndexOf(':')]) + x[x.LastIndexOf(':')..]));

    private static JsonElement? Find(JsonElement s, string list, string id)
    {
        if (s.TryGetProperty(list, out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var x in arr.EnumerateArray())
                if (Str(x, "id") == id)
                    return x;
        return null;
    }

    private static int P(JsonElement s, string key) =>
        s.TryGetProperty("player", out var p) && p.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;

    private static int Num(JsonElement s, string key) => s.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;

    private static string? Str(JsonElement e, string k) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
