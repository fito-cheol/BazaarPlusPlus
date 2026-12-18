using System.IO.Compression;
using BazaarGameShared;
using BazaarGameShared.Infra.Messages;
using BazaarGameShared.Infra.Messages.CombatSimEvents;
using BazaarGameShared.Infra.Messages.GameSimEvents;
using MessagePack;
using MessagePack.Resolvers;

namespace CombatSim.Cli;

/// <summary>모드가 저장한 재생 파일의 바깥 봉투. 필드 이름은 PvpReplayPayload와 같다.</summary>
public sealed class ReplayEnvelope
{
    public string BattleId { get; set; } = "";
    public byte[] SpawnMessageBytes { get; set; } = [];
    public byte[] CombatMessageBytes { get; set; } = [];
    public Dictionary<string, int>? PlayerAttributes { get; set; }
}

public sealed record DecodedReplay(
    GameSim Spawn,
    BazaarGameShared.Infra.Messages.CombatSimEvents.CombatSim Combat,
    IReadOnlyDictionary<string, int> PlayerAttributes
);

public static class ReplayDecoder
{
    public static DecodedReplay Decode(string path)
    {
        using var gzip = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
        using var buffer = new MemoryStream();
        gzip.CopyTo(buffer);
        var envelope = MessagePackSerializer.Deserialize<ReplayEnvelope>(
            buffer.ToArray(),
            MessagePackSerializerOptions.Standard.WithResolver(
                ContractlessStandardResolverAllowPrivate.Instance
            )
        );
        var spawn = MessagePackSerializer.Deserialize<NetMessageGameSim>(
            envelope.SpawnMessageBytes,
            MessagePackConfig.Options
        );
        var combat = MessagePackSerializer.Deserialize<NetMessageCombatSim>(
            envelope.CombatMessageBytes,
            MessagePackConfig.Options
        );
        return new DecodedReplay(
            spawn.Data,
            combat.Data,
            envelope.PlayerAttributes ?? new Dictionary<string, int>()
        );
    }
}
