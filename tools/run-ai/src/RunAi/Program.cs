using BazaarGameShared;
using BazaarGameShared.Infra.Messages;
using MessagePack;
using Microsoft.Data.Sqlite;
using Newtonsoft.Json;

var p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Tempo Launcher - Beta", "game", "BazaarPlusPlusV6", "bazaarplusplus.db");
using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = p, Mode = SqliteOpenMode.ReadOnly }.ToString());
db.Open();
var cmd = db.CreateCommand();
cmd.CommandText = "select run_id, seq, kind, payload_json from run_events where kind in ('stream_message','stream_command') and substr(run_id,1,8) not in ('c678065a','81be19e1') order by run_id, seq";
using var r = cmd.ExecuteReader();
var settings = new JsonSerializerSettings { ReferenceLoopHandling = ReferenceLoopHandling.Ignore, NullValueHandling = NullValueHandling.Ignore, TypeNameHandling = TypeNameHandling.Auto, TypeNameAssemblyFormatHandling = TypeNameAssemblyFormatHandling.Simple, Error = (s, e) => e.ErrorContext.Handled = true };
settings.Converters.Add(new Newtonsoft.Json.Converters.StringEnumConverter());
Directory.CreateDirectory("local/raw");
var ok = new Dictionary<string, int>(); var fail = new Dictionary<string, int>();
StreamWriter? w = null; string? cur = null;
while (r.Read())
{
    var run = r.GetString(0);
    if (run != cur) { w?.Dispose(); w = new StreamWriter($"local/raw/{run[..8]}.jsonl"); cur = run; }
    var payload = Newtonsoft.Json.Linq.JObject.Parse(r.GetString(3));
    if (r.GetString(2) == "stream_command") { w!.WriteLine(payload.ToString(Formatting.None)); continue; }
    var bytes = Convert.FromBase64String((string)payload["message"]!);
    try
    {
        var m = MessagePackSerializer.Deserialize<INetMessage>(bytes, MessagePackConfig.Options);
        var tn = m.GetType().Name;
        ok[tn] = ok.GetValueOrDefault(tn) + 1;
        payload.Remove("message");
        payload["type"] = tn;
        payload["data"] = Newtonsoft.Json.Linq.JToken.FromObject(m, JsonSerializer.Create(settings));
        w!.WriteLine(payload.ToString(Formatting.None));
    }
    catch (Exception e)
    {
        var k = run[..8] + " " + e.GetType().Name + ": " + e.Message[..Math.Min(80, e.Message.Length)];
        fail[k] = fail.GetValueOrDefault(k) + 1;
    }
}
w?.Dispose();
foreach (var kv in ok) Console.WriteLine($"ok {kv.Key} {kv.Value}");
foreach (var kv in fail) Console.WriteLine($"fail {kv.Key} {kv.Value}");
