using System;
using System.Collections.Generic;
using AsmResolver.DotNet;

// Resolves assembly references only against the game's own Managed set (by simple name), never the host .NET runtime.
class NameResolver : IAssemblyResolver
{
    readonly Dictionary<string, AssemblyDefinition> byName = new(StringComparer.OrdinalIgnoreCase);
    public readonly HashSet<string> Misses = new();
    public void Add(AssemblyDefinition a) => byName[a.Name] = a;
    public AssemblyDefinition Resolve(AssemblyDescriptor d)
    {
        if (byName.TryGetValue(d.Name, out var a)) return a;
        Misses.Add(d.Name);
        return null;
    }
    public void AddToCache(AssemblyDescriptor d, AssemblyDefinition def) => byName[d.Name] = def;
    public bool RemoveFromCache(AssemblyDescriptor d) => byName.Remove(d.Name);
    public bool HasCached(AssemblyDescriptor d) => byName.ContainsKey(d.Name);
    public void ClearCache() { }
}
