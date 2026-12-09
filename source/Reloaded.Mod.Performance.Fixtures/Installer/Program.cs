// Harmless installer stand-in: writes only to the explicitly marked test directory.
if (args.Length != 3 || !int.TryParse(args[0], out var exitCode)) return 99;
var root = Path.GetFullPath(args[1]);
if (!File.Exists(Path.Combine(root, ".reloaded-installer-owned"))) return 98;
File.WriteAllText(Path.Combine(root, "worker-started"), Environment.ProcessId.ToString());
if (args[2] == "wait")
{
    var until = DateTime.UtcNow.AddSeconds(10);
    while (!File.Exists(Path.Combine(root, "worker-release")))
    {
        if (DateTime.UtcNow > until) return 97;
        Thread.Sleep(10);
    }
}
File.WriteAllText(Path.Combine(root, "worker-finished"), "finished");
return exitCode;
