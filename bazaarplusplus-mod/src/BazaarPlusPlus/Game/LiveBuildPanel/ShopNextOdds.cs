#nullable enable
using System.Reflection;
using BazaarPlusPlus.Game.ChoiceGuide;
using BazaarPlusPlus.GameInterop.StaticCards;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using Microsoft.Data.Sqlite;
using Newtonsoft.Json.Linq;
using TheBazaar.DataManagement.Json;

namespace BazaarPlusPlus.Game.LiveBuildPanel;

/// <summary>
/// The next-shop data and calculation, kept off the main thread. The data file (cards, day_hours,
/// game mode prices) is read once per file, read-only, one card at a time into a compact pool.
/// Each calculation runs as a task for one shop key; a result for an older key is dropped, and a
/// failure only drops "save gold" (logged once per key).
/// </summary>
internal sealed class ShopNextOdds
{
    private static readonly FieldInfo? PathField = typeof(JsonGameDataManager).GetField(
        "_dbPath",
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
    );

    private static string? _path;
    private static Task<(MerchantPool Pool, IReadOnlyList<DayHourRow> Rows)?>? _load;

    private readonly LatestJob<NextShopOdds.Result> _job = new();

    /// <summary>The loaded data, or null while loading or when it failed.</summary>
    internal static (MerchantPool Pool, IReadOnlyList<DayHourRow> Rows)? Data()
    {
        var path = PathField?.GetValue(BppStaticDataAccess.TryGetReadyManagerObject()) as string;
        if (string.IsNullOrWhiteSpace(path))
            return null;
        if (path != _path || _load == null)
        {
            _path = path;
            _load = Task.Run(() => Load(path!));
        }
        return _load.IsCompleted ? _load.Result : null;
    }

    internal bool Done(string key) => _job.Done(key);

    internal NextShopOdds.Result? Result(string key) => _job.Result(key);

    /// <summary>Starts the calculation for this key once; the inputs are read here, on the main thread.</summary>
    internal void Start(string key, Func<NextShopOdds.Input?> capture)
    {
        if (_job.Key == key || Data() is not { } data)
            return; // Already started, or data still loading (the key changes when it arrives).
        NextShopOdds.Input? input = null;
        try
        {
            input = capture();
        }
        catch (Exception error)
        {
            Fail(error);
        }
        _job.Start(
            key,
            () =>
            {
                if (input == null)
                    return null;
                var result = NextShopOdds.Run(data.Pool, data.Rows, input);
                BppLog.InfoEvent(
                    new BppLogEvent(
                        BppLogFeatureScope.LiveBuildPanel,
                        "live_build_panel.shop_action.next_shops"
                    ),
                    ("average", result?.Average),
                    ("low", result?.Low),
                    ("high", result?.High),
                    ("shops", result?.Shops),
                    ("unknown", result?.Unknown),
                    ("money", input.Money)
                );
                return result;
            },
            Fail
        );
    }

    private static void Fail(Exception error) =>
        BppLog.WarnEvent(
            new BppLogEvent(
                BppLogFeatureScope.LiveBuildPanel,
                "live_build_panel.next_shops.failed"
            ),
            ("error", error.GetType().Name + ": " + error.Message)
        );

    private static (MerchantPool, IReadOnlyList<DayHourRow>)? Load(string path)
    {
        try
        {
            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString();
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            JToken? prices = null;
            using (var command = connection.CreateCommand())
            {
                // One game mode row today; its StandardPrices give item buy prices by size and tier.
                command.CommandText = "SELECT Data FROM game_modes";
                using var reader = command.ExecuteReader();
                while (reader.Read() && prices == null)
                    prices = MerchantPool.Child(
                        JObject.Parse(Text(reader.GetValue(0))),
                        "StandardPrices"
                    );
            }
            var pool = new MerchantPool(prices);
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT Id, Data FROM cards";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                    if (Guid.TryParse(reader.GetString(0), out var id))
                        pool.Add(id, JObject.Parse(Text(reader.GetValue(1))));
            }
            // Monster boards (items and skills a win can hand out), for the power estimate.
            // A failure here only loses monster values; the next-shop odds go on.
            try
            {
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT Data FROM monsters";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                    pool.AddMonster(JObject.Parse(Text(reader.GetValue(0))));
            }
            catch (Exception error)
            {
                BppLog.WarnEvent(
                    new BppLogEvent(
                        BppLogFeatureScope.LiveBuildPanel,
                        "live_build_panel.monsters.load_failed"
                    ),
                    ("error", error.GetType().Name + ": " + error.Message)
                );
            }
            var rows = new List<DayHourRow>();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT SetId, Day, CardIds FROM day_hours";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                    if (Guid.TryParse(reader.GetString(0), out var set))
                        rows.Add(
                            new DayHourRow(
                                set,
                                reader.GetInt32(1),
                                JArray
                                    .Parse(Text(reader.GetValue(2)))
                                    .Values<string>()
                                    .Select(s => Guid.TryParse(s, out var g) ? g : Guid.Empty)
                                    .Where(g => g != Guid.Empty)
                                    .ToArray()
                            )
                        );
            }
            return (pool, rows);
        }
        catch (Exception error)
        {
            BppLog.WarnEvent(
                new BppLogEvent(
                    BppLogFeatureScope.LiveBuildPanel,
                    "live_build_panel.next_shops.load_failed"
                ),
                ("error", error.GetType().Name + ": " + error.Message)
            );
            return null;
        }
    }

    private static string Text(object value) =>
        value is byte[] bytes
            ? System.Text.Encoding.UTF8.GetString(bytes)
            : value.ToString() ?? string.Empty;
}
