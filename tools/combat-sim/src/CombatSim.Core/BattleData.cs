namespace CombatSim.Core;

/// <summary>엔진 입력. 게임 형식과 무관한 전투 시작 상태이며 이름·계정 정보는 담지 않는다.</summary>
public sealed class BattleData
{
    public string Id { get; set; } = "";
    public int Day { get; set; }

    /// <summary>전투가 저장된 시각(유닉스 ms). 그때 쓰이던 카드 자료를 고르는 데 쓴다.</summary>
    public long RecordedAtMs { get; set; }
    public string PlayerHero { get; set; } = "";
    public string OpponentHero { get; set; } = "";
    public Dictionary<string, int> Player { get; set; } = [];

    /// <summary>Player·Opponent 속성이 오라가 더해지지 않은 기본값인지. 기본(false)은 기록처럼 오라가 더해진 값이라 엔진이 기본값을 거꾸로 구한다.</summary>
    public bool PlayerAttrsAreBase { get; set; }
    public bool OpponentAttrsAreBase { get; set; }
    public Dictionary<string, int> Opponent { get; set; } = [];
    public List<CardData> Cards { get; set; } = [];
}

public sealed class CardData
{
    public string Id { get; set; } = "";
    public string Template { get; set; } = "";
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public bool IsPlayer { get; set; }
    public string Section { get; set; } = "Hand";
    public int Socket { get; set; } = -1;
    public string Size { get; set; } = "Small";
    public string Tier { get; set; } = "Bronze";
    public string? Enchant { get; set; }
    public List<string> Tags { get; set; } = [];
    public List<string> HiddenTags { get; set; } = [];
    public List<string> Heroes { get; set; } = [];
    public Dictionary<string, int> Attrs { get; set; } = [];

    /// <summary>Attrs가 오라가 더해지지 않은 기본값(등급 기본값 등)인지. 기본(false)은 기록처럼 오라가 더해진 값이라 엔진이 기본값을 거꾸로 구한다.
    /// true면 거꾸로 구하지 않고 그대로 기본값으로 쓰고, 오라는 시작 때 더한다(가상 판 AI 보드).</summary>
    public bool AttrsAreBase { get; set; }
}

/// <summary>재생 기록에서 뽑은 실제 결과. 채점에만 쓰고 엔진에는 넘기지 않는다.</summary>
public sealed class ActualBattle
{
    public bool PlayerWon { get; set; }
    public int FrameCount { get; set; }
    public List<ActualFrame> Frames { get; set; } = [];
}

public sealed class ActualFrame
{
    public int F { get; set; }
    public List<ActualEvent> E { get; set; } = [];

    /// <summary>"P.Health", "O.Burn" 또는 "카드id.속성" → [이전, 이후].</summary>
    public Dictionary<string, int[]> D { get; set; } = [];

    /// <summary>체력 변화 기록. "P Burn Shield -3 crit" 형식.</summary>
    public List<string> H { get; set; } = [];
}

public sealed record ActualEvent(string Kind, string Effect, string? Source, string? Trigger, List<string> Targets);
