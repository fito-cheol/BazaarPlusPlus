// run-records: export finished runs of bazaarplusplus.db (names blanked, account ids one-way) and restore them.
//   export <bazaarplusplus.db> <AdviceLog dir> <out dir> <salt file> [--run <id prefix>] [--skip <file of run ids>]
//   restore <records repo> <out dir>
//   newsalt <file>    (32 random bytes, only if the file does not exist)
if (args.Length >= 5 && args[0] == "export")
{
    string? only = null;
    var skip = new HashSet<string>(StringComparer.Ordinal);
    for (var i = 5; i < args.Length - 1; i++)
    {
        if (args[i] == "--run") only = args[i + 1];
        if (args[i] == "--skip" && File.Exists(args[i + 1])) skip.UnionWith(File.ReadAllLines(args[i + 1]).Select(x => x.Trim()).Where(x => x.Length > 0));
    }
    return Records.Export(args[1], args[2], args[3], args[4], only, skip, Console.Out);
}
if (args.Length == 3 && args[0] == "restore")
    return Records.Restore(args[1], args[2], Console.Out);
if (args.Length == 2 && args[0] == "newsalt")
{
    if (!File.Exists(args[1])) File.WriteAllBytes(args[1], System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
    return 0;
}
Console.Error.WriteLine("usage: export <db> <advice dir> <out dir> <salt file> [--run <prefix>] [--skip <file>] | restore <repo> <out dir> | newsalt <file>");
return 2;
