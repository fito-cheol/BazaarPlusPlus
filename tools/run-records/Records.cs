using System.Collections;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using BazaarGameShared.Infra.Messages;
using MessagePack;
using Microsoft.Data.Sqlite;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>
/// Finished runs of bazaarplusplus.db, one gzip JSON file each, for a public repository. Names become fake names
/// (the player "Me", others "Foe-xxxxxx"); account ids, server ids, run ids and battle ids become fake values of the
/// same format from a salted one-way hash (same value in, same fake out; no mapping table is kept or uploaded).
/// Heroes, cards, gold, days, results and times are left as they are. Restore turns the files back into SQLite.
/// The game database is opened read-only; nothing here talks to a server.
/// </summary>
public static class Records
{
    public const int Schema = 1;
    static readonly string[] Sealed = { "795557ca", "8d016806", "c678065a", "81be19e1" };
    static readonly string[] Tables = { "runs", "run_events", "battles", "battle_snapshots" };
    // player_name is this PC's player: "Me". opponent_name: "Foe-" + 6 hex.
    static readonly string[] MeColumns = { "player_name" };
    static readonly string[] FoeColumns = { "opponent_name" };
    // Account ids and ids a server can look up: fake values of the same format.
    static readonly string[] FakeColumns = { "player_account_id", "opponent_account_id", "uploader_account_id", "local_player_account_id", "remote_battle_id", "bundle_id" };
    static readonly string[] FakeKeys = { "tournamentsessionid", "remote_battle_id", "server_request_id", "bundle_id", "request_id" };
    // Signed download links can carry tokens; not needed offline.
    static readonly string[] NullColumns = { "download_url", "download_url_expires_at_ms" };

    public sealed class Anon
    {
        readonly byte[] _salt;
        public readonly HashSet<string> Originals = new(StringComparer.Ordinal);
        // run_id and battle_id of this run -> fake: replaced wherever the exact value appears.
        public readonly Dictionary<string, string> Ids = new(StringComparer.Ordinal);
        public Anon(byte[] salt) => _salt = salt;

        byte[] Hash(string kind, string value) => HMACSHA256.HashData(_salt, Encoding.UTF8.GetBytes(kind + "\n" + value));

        /// <summary>Same length and character classes (hex stays hex, case kept, separators kept).</summary>
        public string Fake(string kind, string value)
        {
            if (value.Length == 0) return value;
            if (Ids.TryGetValue(value, out var known)) return known;
            Originals.Add(value);
            var h = Hash(kind, value);
            var sb = new StringBuilder(value.Length);
            for (var i = 0; i < value.Length; i++)
            {
                var b = h[i % h.Length] ^ (i / h.Length * 31);
                var c = value[i];
                sb.Append(c switch
                {
                    >= '0' and <= '9' => (char)('0' + b % 10),
                    >= 'a' and <= 'f' => "0123456789abcdef"[b % 16],
                    >= 'A' and <= 'F' => "0123456789ABCDEF"[b % 16],
                    >= 'g' and <= 'z' => (char)('a' + b % 26),
                    >= 'G' and <= 'Z' => (char)('A' + b % 26),
                    _ => c,
                });
            }
            var fake = sb.ToString();
            return fake == value ? fake + "0" : fake;
        }

        public string Id(string value) => Ids.TryGetValue(value, out var f) ? f : Ids[value] = Fake("id", value);

        public string Me(string name)
        {
            if (name.Length == 0) return name;
            Originals.Add(name);
            return "Me";
        }

        public string Foe(string name)
        {
            if (name.Length == 0) return name;
            Originals.Add(name);
            return "Foe-" + Convert.ToHexString(Hash("name", name), 0, 3).ToLowerInvariant();
        }

        public string Account(string id) => Fake("account", id);
    }

    public static int Export(string dbPath, string adviceDir, string outDir, string saltFile, string? only, ISet<string> skip, TextWriter log)
    {
        var salt = File.ReadAllBytes(saltFile);
        if (salt.Length < 16) throw new InvalidOperationException("salt file too short");
        Directory.CreateDirectory(outDir);
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadOnly }.ToString());
        db.Open();
        // One read transaction: a consistent view while the game keeps writing.
        using var tx = db.BeginTransaction();
        var runs = new List<string>();
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = "select run_id from runs where status in ('completed','abandoned') and ended_at_ms is not null order by started_at_ms";
            using var r = cmd.ExecuteReader();
            while (r.Read()) runs.Add(r.GetString(0));
        }
        var ddl = Tables.ToDictionary(t => t, t => Scalar(db, "select sql from sqlite_master where type='table' and name=$n", ("$n", t)) as string ?? "");
        int written = 0, leaks = 0, unread = 0;
        foreach (var run in runs)
        {
            var id8 = run[..8];
            if (Sealed.Contains(id8) || (only != null && !run.StartsWith(only, StringComparison.Ordinal)) || skip.Contains(run))
                continue;
            var anon = new Anon(salt);
            var fakeRun = anon.Id(run);
            foreach (var b in Column(db, "select battle_id from battles where run_id = $r", run))
                anon.Id(b);
            var target = Path.Combine(outDir, fakeRun + ".json.gz");
            if (File.Exists(target)) continue;
            var tables = new JObject();
            try
            {
                foreach (var t in Tables)
                {
                    var sql = t == "battle_snapshots"
                        ? "select s.* from battle_snapshots s join battles b on b.battle_id = s.battle_id where b.run_id = $r order by s.battle_id"
                        : $"select * from {t} where run_id = $r order by rowid";
                    tables[t] = ReadTable(db, sql, run, anon);
                }
            }
            catch (Exception e) when (e is MessagePackSerializationException or FormatException or InvalidOperationException or JsonException)
            {
                // A game message this build cannot read (game updated?): this run waits, nothing about it goes out.
                log.WriteLine($"UNREAD {id8}: {e.GetType().Name}");
                unread++;
                continue;
            }
            var advicePath = Path.Combine(adviceDir, run + ".jsonl");
            var advice = File.Exists(advicePath) ? ReadShared(advicePath) : null;
            if (advice != null)
                foreach (var (orig, fake) in anon.Ids)
                    advice = advice.Replace(orig, fake, StringComparison.Ordinal);
            var user = Environment.UserName;
            if (user.Length >= 3) anon.Originals.Add(user);
            var doc = new JObject { ["schema"] = Schema, ["run_id"] = fakeRun, ["ddl"] = JObject.FromObject(ddl), ["tables"] = tables, ["advice_log"] = advice };
            var text = doc.ToString(Formatting.None);
            var found = Leaks(text, tables, anon.Originals);
            if (found > 0)
            {
                // Counts only: the values themselves never go to the log.
                log.WriteLine($"LEAK {id8}: {found} original name/account value(s) still present, not exported");
                leaks++;
                continue;
            }
            var tmp = target + ".tmp";
            using (var fs = File.Create(tmp))
            using (var gz = new GZipStream(fs, CompressionLevel.SmallestSize))
                gz.Write(Encoding.UTF8.GetBytes(text));
            File.Move(tmp, target);
            // This PC only: which original run the file is (never uploaded).
            File.WriteAllText(Path.ChangeExtension(Path.ChangeExtension(target, null), ".src"), run);
            log.WriteLine($"EXPORTED {id8} as {fakeRun[..8]} {new FileInfo(target).Length} bytes");
            written++;
        }
        log.WriteLine($"exported {written}, stopped by leak check {leaks}, unreadable {unread}");
        return leaks > 0 ? 3 : unread > 0 ? 4 : 0;
    }

    static string ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs, Encoding.UTF8);
        return sr.ReadToEnd();
    }

    static List<string> Column(SqliteConnection db, string sql, string run)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$r", run);
        using var r = cmd.ExecuteReader();
        var list = new List<string>();
        while (r.Read()) if (!r.IsDBNull(0)) list.Add(r.GetString(0));
        return list;
    }

    static object? Scalar(SqliteConnection db, string sql, params (string, object)[] ps)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (k, v) in ps) cmd.Parameters.AddWithValue(k, v);
        return cmd.ExecuteScalar();
    }

    static JObject ReadTable(SqliteConnection db, string sql, string run, Anon anon)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$r", run);
        using var r = cmd.ExecuteReader();
        var cols = Enumerable.Range(0, r.FieldCount).Select(r.GetName).ToArray();
        var rows = new JArray();
        while (r.Read())
        {
            var row = new JArray();
            for (var i = 0; i < cols.Length; i++)
            {
                var v = r.IsDBNull(i) ? null : r.GetValue(i);
                if (v is byte[]) throw new InvalidOperationException($"blob column {cols[i]} not supported");
                if (v is string s)
                {
                    if (anon.Ids.TryGetValue(s, out var fakeId)) v = fakeId;
                    else if (MeColumns.Contains(cols[i])) v = anon.Me(s);
                    else if (FoeColumns.Contains(cols[i])) v = anon.Foe(s);
                    else if (FakeColumns.Contains(cols[i])) v = anon.Fake(cols[i], s);
                    else if (cols[i] == "payload_json") v = Payload(s, anon);
                }
                if (NullColumns.Contains(cols[i])) v = null;
                row.Add(v == null ? JValue.CreateNull() : new JValue(v));
            }
            rows.Add(row);
        }
        return new JObject { ["columns"] = new JArray(cols), ["rows"] = rows };
    }

    // run_events payloads: JSON keys like opponent_name, and the game messages (base64 MessagePack).
    static string Payload(string json, Anon anon)
    {
        var p = JObject.Parse(json);
        var changed = false;
        foreach (var prop in p.Descendants().OfType<JProperty>().ToList())
        {
            if (prop.Value.Type != JTokenType.String) continue;
            var key = prop.Name.ToLowerInvariant();
            var v = (string)prop.Value!;
            if (anon.Ids.TryGetValue(v, out var fakeId)) { prop.Value = fakeId; changed = true; }
            else if (key is "player_name" or "playername" or "username" or "displayname") { prop.Value = anon.Me(v); changed = true; }
            else if (key.EndsWith("_name") && key != "hero_name" && key != "state_name") { prop.Value = anon.Foe(v); changed = true; }
            else if (key.Contains("account") || FakeKeys.Contains(key)) { prop.Value = anon.Fake(key, v); changed = true; }
            // A file path can carry the PC's user name: leave it out.
            else if (System.Text.RegularExpressions.Regex.IsMatch(v, @"^[A-Za-z]:[\\/]|[\\/]Users[\\/]|^/home/")) { prop.Remove(); changed = true; }
        }
        if ((string?)p["kind"] == "stream_message" && p["message"]?.Type == JTokenType.String)
        {
            var bytes = Convert.FromBase64String((string)p["message"]!);
            var m = MessagePackSerializer.Deserialize<INetMessage>(bytes, BazaarGameShared.MessagePackConfig.Options);
            if (Scrub(m, anon, new HashSet<object>(ReferenceEqualityComparer.Instance), 0))
            {
                p["message"] = Convert.ToBase64String(MessagePackSerializer.Serialize(m, BazaarGameShared.MessagePackConfig.Options));
                changed = true;
            }
        }
        // Unchanged payloads keep their exact original text.
        return changed ? p.ToString(Formatting.None) : json;
    }

    // Opponent names (SimPvpOpponent.Name) and account ids (accountId) inside a game message.
    static bool Scrub(object? o, Anon anon, HashSet<object> done, int depth)
    {
        if (o == null || depth > 60) return false;
        var t = o.GetType();
        if (t.IsPrimitive || t.IsEnum || o is string || o is decimal || o is Guid || o is DateTime) return false;
        if (!t.IsValueType && !done.Add(o)) return false;
        var changed = false;
        if (o is IDictionary d) { foreach (DictionaryEntry e in d) changed |= Scrub(e.Value, anon, done, depth + 1); return changed; }
        if (o is IEnumerable en) { foreach (var x in en) changed |= Scrub(x, anon, done, depth + 1); return changed; }
        foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            var n = f.Name.Replace("<", "").Replace(">k__BackingField", "").ToLowerInvariant();
            if (f.FieldType == typeof(string))
            {
                if (f.GetValue(o) is not string s || s.Length == 0) continue;
                if (anon.Ids.TryGetValue(s, out var fakeId)) { f.SetValue(o, fakeId); changed = true; }
                else if (n.Contains("account") || n is "userid" or "playerid" or "tournamentsessionid") { f.SetValue(o, anon.Account(s)); changed = true; }
                else if (n is "name" && t.Name.Contains("Opponent", StringComparison.Ordinal)) { f.SetValue(o, anon.Foe(s)); changed = true; }
                else if (n is "playername" or "username" or "displayname") { f.SetValue(o, anon.Me(s)); changed = true; }
            }
            else if ((f.FieldType == typeof(Guid) || f.FieldType == typeof(Guid?)) && (n.Contains("account") || n.Contains("session")))
            {
                if (f.GetValue(o) is Guid g && g != Guid.Empty) { f.SetValue(o, Guid.Parse(anon.Account(g.ToString()))); changed = true; }
            }
            else if (!f.FieldType.IsValueType || !f.FieldType.IsPrimitive)
            {
                var v = f.GetValue(o);
                var c = Scrub(v, anon, done, depth + 1);
                if (c && f.FieldType.IsValueType) f.SetValue(o, v);
                changed |= c;
            }
        }
        return changed;
    }

    // Any original value left in the text, or in the bytes of a game message, stops the export.
    static int Leaks(string text, JObject tables, IEnumerable<string> originals)
    {
        var messages = new List<byte[]>();
        var events = (JObject)tables["run_events"]!;
        var pi = ((JArray)events["columns"]!).Select(x => (string)x!).ToList().IndexOf("payload_json");
        foreach (JArray row in (JArray)events["rows"]!)
            if (row[pi].Type == JTokenType.String && JObject.Parse((string)row[pi]!)["message"] is JValue { Type: JTokenType.String } m)
                messages.Add(Convert.FromBase64String((string)m!));
        var found = 0;
        foreach (var o in originals)
        {
            // One- or two-letter values ("Me") cannot be told apart from ordinary text; they are replaced, not searched.
            if (o.Length < 3) continue;
            var b = Encoding.UTF8.GetBytes(o);
            var u = Encoding.Unicode.GetBytes(o);
            if (text.Contains(o, StringComparison.Ordinal) || text.Contains(JsonConvert.ToString(o)[1..^1], StringComparison.Ordinal)
                || messages.Any(x => x.AsSpan().IndexOf(b) >= 0 || x.AsSpan().IndexOf(u) >= 0))
                found++;
        }
        return found;
    }

    public static int Restore(string repo, string outDir, TextWriter log)
    {
        var files = Directory.Exists(Path.Combine(repo, "runs")) ? Directory.GetFiles(Path.Combine(repo, "runs"), "*.json.gz", SearchOption.AllDirectories) : Array.Empty<string>();
        Directory.CreateDirectory(Path.Combine(outDir, "db"));
        Directory.CreateDirectory(Path.Combine(outDir, "AdviceLog"));
        var all = Path.Combine(outDir, "all.db");
        if (File.Exists(all)) File.Delete(all);
        var n = 0;
        foreach (var f in files.OrderBy(x => x, StringComparer.Ordinal))
        {
            JObject doc;
            using (var fs = File.OpenRead(f))
            using (var gz = new GZipStream(fs, CompressionMode.Decompress))
            using (var sr = new StreamReader(gz, Encoding.UTF8))
                doc = JObject.Parse(sr.ReadToEnd());
            if ((int?)doc["schema"] != Schema) { log.WriteLine($"skip {Path.GetFileName(f)}: schema {(int?)doc["schema"]}"); continue; }
            var run = (string)doc["run_id"]!;
            if (Sealed.Contains(run[..8])) continue;
            var one = Path.Combine(outDir, "db", run + ".db");
            if (File.Exists(one)) File.Delete(one);
            Write(one, doc);
            Write(all, doc);
            if (doc["advice_log"]?.Type == JTokenType.String)
                File.WriteAllText(Path.Combine(outDir, "AdviceLog", run + ".jsonl"), (string)doc["advice_log"]!, new UTF8Encoding(false));
            n++;
        }
        SqliteConnection.ClearAllPools();
        log.WriteLine($"restored {n} run(s) into {outDir}");
        return 0;
    }

    static void Write(string path, JObject doc)
    {
        using var db = new SqliteConnection($"Data Source={path};Pooling=False");
        db.Open();
        using var tx = db.BeginTransaction();
        foreach (var t in Tables)
        {
            using (var c = db.CreateCommand())
            {
                c.CommandText = "select count(*) from sqlite_master where type='table' and name=$n";
                c.Parameters.AddWithValue("$n", t);
                if ((long)c.ExecuteScalar()! == 0)
                {
                    // Same table definitions as the game database, without foreign keys to tables left out.
                    c.CommandText = (string)doc["ddl"]![t]!;
                    c.Parameters.Clear();
                    c.ExecuteNonQuery();
                }
            }
            var tab = (JObject)doc["tables"]![t]!;
            var cols = ((JArray)tab["columns"]!).Select(x => (string)x!).ToArray();
            using var ins = db.CreateCommand();
            ins.CommandText = $"insert or replace into {t} ({string.Join(",", cols)}) values ({string.Join(",", cols.Select((_, i) => "$p" + i))})";
            var ps = cols.Select((_, i) => ins.Parameters.Add(new SqliteParameter("$p" + i, null))).ToArray();
            foreach (JArray row in (JArray)tab["rows"]!)
            {
                for (var i = 0; i < cols.Length; i++)
                    ps[i].Value = row[i].Type switch
                    {
                        JTokenType.Null => DBNull.Value,
                        JTokenType.Integer => (long)row[i],
                        JTokenType.Float => (double)row[i],
                        _ => (string)row[i]!,
                    };
                ins.ExecuteNonQuery();
            }
        }
        tx.Commit();
    }
}
