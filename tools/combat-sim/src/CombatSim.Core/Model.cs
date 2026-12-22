using System.Text.Json;

namespace CombatSim.Core;

/// <summary>지원하지 않는 효과를 만났을 때 추측 대신 던진다. 전투 전체가 「계산 불가」가 된다.</summary>
public sealed class UnsupportedEffectException(string reason) : Exception(reason);

public readonly record struct Modifier(int Attribute, string Operation, double Value);

/// <summary>속성을 가진 것. Base에 오라(Mods)를 더한 결과를 V에 유지한다.</summary>
public abstract class Entity
{
    public readonly double[] Base = new double[Attr.Max];
    public readonly int[] V = new int[Attr.Max];
    public readonly int[] Unscaled = new int[Attr.Max];
    public readonly bool[] Has = new bool[Attr.Max];
    public List<Modifier> Mods = [];
    public List<Modifier> NextMods = [];

    /// <summary>입력 값이 기본값이라 InferBases가 거꾸로 구하지 않는다.</summary>
    public bool BaseGiven;

    public void Set(int attribute, double value)
    {
        Base[attribute] = value;
        Has[attribute] = true;
    }
}

public sealed class Player : Entity
{
    public required bool IsPlayer { get; init; }
    public Player Foe = null!;
    public readonly List<Card> Hand = [];
    public readonly List<Card> Stash = [];
    public readonly List<Card> Skills = [];
    public readonly List<Card> SocketEffects = [];
    public string Hero = "";
    public int TempoTimer;
    public int CleanseAt = -1;
    public string Side => IsPlayer ? "P" : "O";
}

public sealed class Card : Entity
{
    public required CardData Data { get; init; }
    public required Player Owner { get; init; }
    public required int Width { get; init; }
    public HashSet<string> BaseTags = [];
    public HashSet<string> Tags = [];
    public HashSet<string> HiddenTags = [];
    public HashSet<string> Heroes = [];
    public string? Enchant;
    public bool Alive = true;
    public bool CanCrit;
    public readonly List<Ability> Abilities = [];
    public readonly List<Aura> Auras = [];
    public string Id => Data.Id;
    public int Left => Data.Socket;
    public int Right => Data.Socket + Width - 1;
    public bool IsItem => Data.Type == "Item";
    public bool InStash => Data.Section == "Stash";

    public override string ToString() => $"{Owner.Side}:{Data.Name}#{Data.Socket}";
}

public sealed class GameEvent
{
    public required string Kind { get; init; }
    public Card? Source { get; init; }
    public IReadOnlyList<Card> TargetCards { get; init; } = [];
    public Player? Player { get; init; }
    public int Attribute { get; init; } = -1;
    public double Delta { get; init; }

    /// <summary>치명타는 사용 한 번에 한 번만 굴리고 그 사용의 모든 효과에 같이 적용한다.</summary>
    public bool? Crit { get; set; }

    /// <summary>이 사용으로 나갈 마지막 효과. 이것이 끝나면 「사용됨」 이벤트가 난다.</summary>
    public Ability? Last { get; set; }
}

public readonly record struct Context(Card Self, GameEvent? Event);

public delegate double ValueFunc(Context context);
public delegate List<Card> CardTarget(Context context);
public delegate List<Player> PlayerTarget(Context context);
public delegate List<Card> CardFilter(List<Card> cards, Context context);
public delegate bool Condition(Context context);

public sealed class Ability
{
    public const int Immediate = 5;
    public required string Id { get; init; }
    public required Card Card { get; init; }
    public required int Priority { get; init; }
    public required HashSet<string> Kinds { get; init; }
    public required Func<Context, GameEvent, bool> Matches { get; init; }
    public required Condition Prerequisite { get; init; }
    public required Action<Context> Execute { get; init; }
    public int NextAllowed;
    public bool CanCrit { get; init; }
}

public sealed class Aura
{
    public required string Id { get; init; }
    public required Card Card { get; init; }
    public required Condition Prerequisite { get; init; }
    public required string ActionType { get; init; }
    public int Attribute { get; init; } = -1;
    public string Operation { get; init; } = "Add";
    public ValueFunc? Value { get; init; }
    public CardTarget? Cards { get; init; }
    public PlayerTarget? Players { get; init; }
    public CardTarget? TagSource { get; init; }
    public HashSet<string> Tags { get; init; } = [];
}

/// <summary>실행을 기다리는 효과. 우선순위가 같으면 먼저 들어온 것이 먼저 나간다.</summary>
public sealed record PendingEffect(int Ready, Ability Ability, GameEvent Event);

/// <summary>기록을 따라가며 규칙을 점검할 때만 쓴다. 예측에는 넣지 않는다.</summary>
public interface IReplayOracle
{
    string? Enchantment(int frame, Card card, IReadOnlyList<string> names, JsonElement definitions);
    /// <summary>Tempo 자동 증가의 시작 위상(ms). 기록에 없으면 null.</summary>
    int? TempoPhase(string side);
    List<PendingEffect> Order(int frame, List<PendingEffect> due);
    List<string>? Targets(int frame, string cardId, string abilityId);
    bool Crit(int frame, string side, string kind, double amount, double critAmount, double current, string sourceId);
}
