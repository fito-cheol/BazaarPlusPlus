namespace RunAi;

public sealed class Card
{
    public string Id { get; set; } = "";
    public string Template { get; set; } = "";
    public string Name { get; set; } = "";
    public string Type { get; set; } = "Item";
    public int Tier { get; set; }
    public int Size { get; set; } = 1;
    public string Section { get; set; } = "Hand";
    public int Socket { get; set; } = -1;
    public List<string> Tags { get; set; } = [];
    public List<string> HiddenTags { get; set; } = [];
    public List<string> Heroes { get; set; } = [];

    /// <summary>카드 효과로 오른(내린) 판매가. 표준 판매가표 값에 더한다.</summary>
    public int ValueBonus { get; set; }

    /// <summary>카드 효과로 영구히 바뀐 능력치(등급 기본값에 더함, 2026-12-23). 판매가는 ValueBonus가 맡는다.</summary>
    public Dictionary<string, int> AttrBonus { get; set; } = [];

    /// <summary>그날 끝까지만 가는 능력치 증가(Duration UntilEndOfDay, 예: Liquid Courage 판매). 날이 바뀌면 비운다.</summary>
    public Dictionary<string, int> DayBonus { get; set; } = [];

    /// <summary>붙은 인챈트 이름(없으면 null).</summary>
    public string? Enchant { get; set; }

    public Card Clone()
    {
        var c = (Card)MemberwiseClone();
        c.AttrBonus = new(AttrBonus);
        c.DayBonus = new(DayBonus);
        return c;
    }
}

public enum Phase { Choice, Shop, Pick, Done }

/// <summary>고를 수 있는 것 하나. Kind: Encounter, Item, Skill, Step.</summary>
/// <summary>Enchant: 인챈트 받침대 고르기에서 붙일 인챈트(Kind가 Enchant일 때만).</summary>
public sealed record Offer(string Kind, string Template, string Name, int Tier, int Price, string? Enchant = null);

/// <summary>Plan은 Arrange(배치 바꾸기)에만 쓴다: 「id:구역:칸;…」.</summary>
public sealed record GameAction(string Kind, int Index = -1, string? Plan = null)
{
    public override string ToString() => Index >= 0 ? $"{Kind}({Index})" : Kind;
}

/// <summary>가상 판 한 판의 상태. 값 복사로 앞보기 탐색에 쓴다.</summary>
public sealed class RunState
{
    public string Hero { get; set; } = "Jules";
    public int Day { get; set; } = 1;
    public int Hour { get; set; }
    public int Gold { get; set; }
    public int Income { get; set; }
    public int Xp { get; set; }

    /// <summary>
    /// 이벤트·상인 만남의 경험치 중 아직 안 준 것. 게임은 만남을 고를 때가 아니라 만남(고르기 화면)이 끝날 때 준다:
    /// 기록에서 PlayerExperienceGained는 Encounter → Choice/LevelUp으로 넘어가는 응답(나가기 65, 아이템 고르기 31, 스킬 고르기 13)에 오고,
    /// 만남을 고르는 응답(SelectEncounter → Encounter 122)에는 0번 온다(2026-12-23 개발용 6판).
    /// </summary>
    public int PendingXp { get; set; }

    /// <summary>지금 열린 고르기 화면의 출처(보류 보상 이름: 전리품·레벨 N·단계·받침대 등). 만남 고르기 화면이면 null(2026-12-23 스킬 출처 집계용).</summary>
    public string? PickSource { get; set; }

    /// <summary>스킬을 얻은 기록 「D{날} {출처} {이름}」(결정에는 쓰지 않음, 출처별 집계용).</summary>
    public List<string> SkillGains { get; set; } = [];
    public int Level { get; set; } = 1;
    public int Prestige { get; set; }
    public bool Fated { get; set; }
    public int Victories { get; set; }
    public int Defeats { get; set; }
    /// <summary>판 시드(상대 넓히기에서 날마다 같은 상대를 고르는 데 씀).</summary>
    public int RunSeed { get; set; }
    public int HealthMax { get; set; }

    /// <summary>그날 끝까지만 늘어난 최대 체력(예: Relax 「그날 동안 최대 체력 10%」). 날이 바뀌면 HealthMax에서 뺀다.</summary>
    public int DayHealthMax { get; set; }

    /// <summary>지금 만남 카드의 상태(능력치). 판매 발동이 자기 Custom_0을 바꾸는 만남(Salvage Yard)에 쓴다. 만남이 바뀌면 새로 만든다.</summary>
    public Card? EncounterCard { get; set; }
    public List<Card> Items { get; set; } = [];
    public List<Card> Skills { get; set; } = [];

    /// <summary>손의 칸에 붙은 칸 효과(Jules의 화덕·냉장고, TheDragons의 음표). 아이템과 같은 칸에 겹쳐 놓이고 옮기지 않는다.</summary>
    public List<Card> SocketEffects { get; set; } = [];
    public HashSet<string> Excluded { get; set; } = [];

    public Phase Phase { get; set; }

    /// <summary>판단 불가로 끝난 판이면 막은 이유. 이런 판은 승패 성적에서 뺀다.</summary>
    public string? Undecided { get; set; }

    /// <summary>판 밖 카드 효과 실행 수, 그중 못 푼 부분이 있던 수(추정 비율), 빈칸이 없어 못 받은 카드 수.</summary>
    public int EffectsRun { get; set; }
    public int EffectsEstimated { get; set; }

    /// <summary>판 밖 효과의 발동 시도 수와, 그중 못 푼 부분이 하나라도 있던 시도 수(조건 3의 분자·분모).</summary>
    public int EffectsTried { get; set; }
    public int EffectsUnsolvedTries { get; set; }

    /// <summary>이 판에서 못 푼 카드 효과의 이유별 횟수(앞보기 복사본은 따로 센다, 2026-12-23).</summary>
    public Dictionary<string, int> EstimatedWhy { get; set; } = [];
    public int LostToFullStash { get; set; }

    /// <summary>고른 이벤트 만남 수와, 그중 보상·효과에 못 푼 부분이 있던 수.</summary>
    public int EventsChosen { get; set; }
    public int EventsEstimated { get; set; }

    public void EndUndecided(string? reason)
    {
        Undecided = reason ?? "?";
        Phase = Phase.Done;
    }
    public List<Offer> Offers { get; set; } = [];
    public string? Encounter { get; set; }
    public bool CanExit { get; set; }
    public bool Multiple { get; set; }
    public bool Free { get; set; }
    public int RerollCost { get; set; }
    public int RerollsLeft { get; set; }
    /// <summary>새로고침할 때마다 비용에 더하는 값(자료 RerollRules.CostIncrease).</summary>
    public int RerollIncrease { get; set; }
    public JsonQuery? RerollQuery { get; set; }

    /// <summary>지금 단계가 끝난 뒤 이어서 열 보상 고르기(레벨업 등).</summary>
    public List<PendingPick> Pending { get; set; } = [];
    public int NextId { get; set; }

    public RunState Clone()
    {
        var c = (RunState)MemberwiseClone();
        c.Items = Items.Select(x => x.Clone()).ToList();
        c.EncounterCard = EncounterCard?.Clone();
        c.Skills = Skills.Select(x => x.Clone()).ToList();
        c.SkillGains = [.. SkillGains];
        c.SocketEffects = SocketEffects.Select(x => x.Clone()).ToList();
        c.EstimatedWhy = new(EstimatedWhy);
        c.Excluded = [.. Excluded];
        c.Offers = [.. Offers];
        c.Pending = [.. Pending];
        return c;
    }

    public IEnumerable<Card> Hand => Items.Where(i => i.Section == "Hand");
}

public sealed record PendingPick(string Label, List<Offer> Offers, bool Free, bool CanExit);

/// <summary>새로고침 때 다시 돌릴 구성 질의(카드 정의의 JSON 위치)를 들고 다닌다.</summary>
public sealed record JsonQuery(string CardId, string Path);
