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
/// Loads the card JSON and the day_hours table from the game's own data file (read-only, off the
/// main thread, once per file) for the merchant pools of the next shops.
/// </summary>
internal static class ShopNextOdds
{
    private static readonly FieldInfo? PathField = typeof(JsonGameDataManager).GetField(
        "_dbPath",
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
    );

    private static string? _path;
    private static Task<(MerchantPool Pool, IReadOnlyList<DayHourRow> Rows)?>? _load;

    /// <summary>The loaded data, or null while loading or when it failed (logged once).</summary>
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
            var cards = new Dictionary<Guid, JObject>();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT Id, Data FROM cards";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                    if (Guid.TryParse(reader.GetString(0), out var id))
                        cards[id] = JObject.Parse(System.Text.Encoding.UTF8.GetString((byte[])reader.GetValue(1)));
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
                                JArray.Parse(reader.GetString(2)).Values<string>().Select(s => Guid.TryParse(s, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).ToArray()
                            )
                        );
            }
            JObject? prices = null;
            using (var command = connection.CreateCommand())
            {
                // One game mode row today; its StandardPrices give item buy prices by size and tier.
                command.CommandText = "SELECT Data FROM game_modes";
                using var reader = command.ExecuteReader();
                while (reader.Read() && prices == null)
                {
                    var raw = reader.GetValue(0);
                    var text = raw is byte[] bytes ? System.Text.Encoding.UTF8.GetString(bytes) : raw.ToString();
                    prices = JObject.Parse(text)["StandardPrices"] as JObject;
                }
            }
            return (new MerchantPool(cards, prices), rows);
        }
        catch (Exception error)
        {
            BppLog.WarnEvent(
                new BppLogEvent(BppLogFeatureScope.LiveBuildPanel, "live_build_panel.next_shops.load_failed"),
                ("error", error.GetType().Name + ": " + error.Message)
            );
            return null;
        }
    }
}
