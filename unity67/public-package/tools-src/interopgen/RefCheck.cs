using System;
using System.IO;
using System.Linq;
using AsmResolver.DotNet;

static class RefCheck
{
    // InteropGen refcheck <managedDir>: list assembly references that are not in the folder
    public static void Run(string dir)
    {
        var names = Directory.GetFiles(dir, "*.dll").Select(Path.GetFileNameWithoutExtension)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.GetFiles(dir, "*.dll"))
        {
            var m = ModuleDefinition.FromFile(f);
            var missing = m.AssemblyReferences.Where(r => !names.Contains(r.Name)).Select(r => r.Name.ToString()).ToList();
            if (missing.Count > 0) Console.WriteLine($"{Path.GetFileName(f)} -> {string.Join(", ", missing)}");
        }
        Console.WriteLine("refcheck done, " + names.Count + " assemblies");
    }
}
