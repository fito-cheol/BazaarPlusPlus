using System.Collections.Concurrent;

namespace CombatSim.Core;

/// <summary>속성 이름을 배열 번호로 바꾼다. 카드·플레이어 속성이 같은 번호 공간을 쓴다.</summary>
public static class Attr
{
    public const int Max = 220;
    private static readonly ConcurrentDictionary<string, int> Ids = new();
    private static readonly string[] Names = new string[Max];
    private static readonly Lock Gate = new();

    public static readonly int Cooldown = Id("Cooldown");
    public static readonly int CooldownMax = Id("CooldownMax");
    public static readonly int Haste = Id("Haste");
    public static readonly int Slow = Id("Slow");
    public static readonly int Freeze = Id("Freeze");
    public static readonly int Multicast = Id("Multicast");
    public static readonly int Ammo = Id("Ammo");
    public static readonly int AmmoMax = Id("AmmoMax");
    public static readonly int CritChance = Id("CritChance");
    public static readonly int Lifesteal = Id("Lifesteal");
    public static readonly int CooldownDisabled = Id("CooldownDisabled");
    public static readonly int FlatCooldownReduction = Id("FlatCooldownReduction");
    public static readonly int PercentCooldownReduction = Id("PercentCooldownReduction");
    public static readonly int PercentSlowReduction = Id("PercentSlowReduction");
    public static readonly int PercentFreezeReduction = Id("PercentFreezeReduction");
    public static readonly int Flying = Id("Flying");
    public static readonly int Health = Id("Health");
    public static readonly int HealthMax = Id("HealthMax");
    public static readonly int HealthRegen = Id("HealthRegen");
    public static readonly int Shield = Id("Shield");
    public static readonly int Burn = Id("Burn");
    public static readonly int Poison = Id("Poison");
    public static readonly int Rage = Id("Rage");
    public static readonly int RageMax = Id("RageMax");
    public static readonly int Enraged = Id("Enraged");
    public static readonly int EnragedDuration = Id("EnragedDuration");
    public static readonly int EnragedDurationMax = Id("EnragedDurationMax");
    public static readonly int Tempo = Id("Tempo");
    public static readonly int TempoGainCooldownMax = Id("TempoGainCooldownMax");
    public static readonly int FlatDamageReduction = Id("FlatDamageReduction");
    public static readonly int PercentDamageReduction = Id("PercentDamageReduction");

    public static int Id(string name)
    {
        if (Ids.TryGetValue(name, out var id))
            return id;
        lock (Gate)
        {
            if (Ids.TryGetValue(name, out id))
                return id;
            id = Ids.Count;
            if (id >= Max)
                throw new InvalidOperationException("속성 종류가 배열 크기를 넘었습니다.");
            Names[id] = name;
            Ids[name] = id;
            return id;
        }
    }

    public static string Name(int id) => Names[id];
}
