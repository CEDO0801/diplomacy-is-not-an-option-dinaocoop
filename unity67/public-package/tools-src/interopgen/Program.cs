// Usage: InteropGen <managedDir> <unityLibsDir> <gameAssembly.dll> <outDir>
using System;
using System.IO;
using System.Linq;
using AsmResolver.DotNet;
using Il2CppInterop.Common;
using Il2CppInterop.Generator;
using Il2CppInterop.Generator.Runners;
using Microsoft.Extensions.Logging;

class ConsoleLog : ILogger
{
    public IDisposable BeginScope<TState>(TState state) => null;
    public bool IsEnabled(LogLevel l) => l >= LogLevel.Information;
    public void Log<TState>(LogLevel l, EventId id, TState s, Exception e, Func<TState, Exception, string> f)
    {
        if (l < LogLevel.Information) return;
        Console.WriteLine($"[{l}] {f(s, e)}" + (e != null ? " " + e : ""));
    }
}

static class Program
{
    static int Main(string[] a)
    {
        if (a[0] == "refcheck") { RefCheck.Run(a[1]); return 0; }
        string managed = a[0], unityLibs = a[1], gameAsm = a[2], outDir = a[3];
        // Unity's own engine modules come from unityLibs (the generator links them as passthrough), so skip them as source.
        var files = Directory.GetFiles(managed, "*.dll")
            .Where(f => !Path.GetFileName(f).StartsWith("UnityEngine", StringComparison.OrdinalIgnoreCase) || true)
            .ToList();
        Console.WriteLine($"source assemblies: {files.Count}");
        var src = files.Select(f => AssemblyDefinition.FromFile(f)).ToList();
        // The generator's AssemblyMetadataAccess swaps in a strict resolver (name+version+key), so align every
        // assembly reference with the definition actually present in the folder.
        var defs = src.ToDictionary(x => x.Name.ToString(), StringComparer.OrdinalIgnoreCase);
        int aligned = 0;
        foreach (var asm in src) foreach (var mod in asm.Modules) foreach (var ar in mod.AssemblyReferences)
        {
            if (!defs.TryGetValue(ar.Name, out var d)) continue;
            var tok = d.GetPublicKeyToken();
            bool same = ar.Version == d.Version && (ar.Culture ?? "") == (d.Culture ?? "")
                && (ar.GetPublicKeyToken() ?? Array.Empty<byte>()).SequenceEqual(tok ?? Array.Empty<byte>());
            if (same) continue;
            ar.Version = d.Version; ar.Culture = d.Culture; ar.HasPublicKey = false; ar.PublicKeyOrToken = tok;
            aligned++;
        }
        Console.WriteLine($"aligned assembly refs: {aligned}");
        var strict = new StrictResolver();
        foreach (var asm in src) strict.Add(asm);
        var smdr = new DefaultMetadataResolver(strict);
        foreach (var asm in src) foreach (var mod in asm.Modules) mod.MetadataResolver = smdr;
        int sbad = 0;
        foreach (var asm in src) foreach (var mod in asm.Modules)
        {
            foreach (var tr in mod.GetImportedTypeReferences())
                if (tr.Resolve() == null && sbad++ < 40) Console.WriteLine($"strict unresolved: {tr.FullName} (scope {tr.Scope?.Name}) in {asm.Name}");
            foreach (var t in mod.GetAllTypes())
                if (t.BaseType != null && t.BaseType.ToTypeSignature().Resolve() == null && sbad++ < 80)
                    Console.WriteLine($"strict unresolved base: {t.FullName} : {t.BaseType.FullName} in {asm.Name}");
        }
        Console.WriteLine($"strict unresolved: {sbad}");
        SigClean.Clean(src);
        Console.WriteLine($"signature cleanup: {SigClean.Mods} custom modifiers, {SigClean.FnPtrs} function pointers");
        Console.WriteLine($"signature unresolved: {SigClean.Check(src, 60)}");
        var res = new NameResolver();
        foreach (var asm in src) res.Add(asm);
        var mdr = new DefaultMetadataResolver(res);
        foreach (var asm in src) foreach (var mod in asm.Modules) mod.MetadataResolver = mdr;
        // self-check: resolve every type reference before running the generator
        int bad = 0;
        foreach (var asm in src) foreach (var mod in asm.Modules)
            foreach (var tr in mod.GetImportedTypeReferences())
                if (tr.Resolve() == null && bad++ < 30) Console.WriteLine($"unresolved: {tr.FullName} (scope {tr.Scope?.Name}) in {asm.Name}");
        foreach (var asm in src) foreach (var mod in asm.Modules) foreach (var t in mod.GetAllTypes())
            if (t.BaseType != null && t.BaseType.ToTypeSignature().Resolve() == null && bad++ < 60)
                Console.WriteLine($"unresolved base: {t.FullName} : {t.BaseType.FullName} (scope {t.BaseType.Scope?.Name}) in {asm.Name}");
        int fixedMods = 0;
        foreach (var asm in src) foreach (var mod in asm.Modules) foreach (var t in mod.GetAllTypes())
        {
            var gps = t.GenericParameters.Concat(t.Methods.SelectMany(m => m.GenericParameters));
            foreach (var gp in gps) foreach (var c in gp.Constraints)
            {
                if (c.Constraint == null) continue;
                var sig = c.Constraint.ToTypeSignature();
                // Cpp2IL dummies carry no custom modifiers (e.g. 'unmanaged' = ValueType modreq(UnmanagedType)); strip them.
                if (sig is AsmResolver.DotNet.Signatures.CustomModifierTypeSignature cm)
                {
                    var inner = cm.BaseType;
                    while (inner is AsmResolver.DotNet.Signatures.CustomModifierTypeSignature cm2) inner = cm2.BaseType;
                    c.Constraint = inner.ToTypeDefOrRef();
                    fixedMods++;
                    sig = inner;
                }
                if (sig.Resolve() == null && bad++ < 60)
                    Console.WriteLine($"unresolved constraint: {t.FullName} {gp.Name} : {sig.FullName} in {asm.Name}");
            }
        }
        Console.WriteLine($"stripped constraint modifiers: {fixedMods}");
        Console.WriteLine($"unresolved type refs: {bad};resolver misses: {string.Join(", ", res.Misses)}");
        if (a.Length > 4 && a[4] == "checkonly") return 0;
        Directory.CreateDirectory(outDir);
        var opts = new GeneratorOptions
        {
            Source = src,
            OutputDir = outDir,
            UnityBaseLibsDir = unityLibs,
            GameAssemblyPath = gameAsm,
            Parallel = true,
        };
        var t0 = DateTime.Now;
        Il2CppInteropGenerator.Create(opts).AddLogger(new ConsoleLog()).AddInteropAssemblyGenerator().Run();
        Console.WriteLine($"done in {(DateTime.Now - t0).TotalSeconds:F0} s, {Directory.GetFiles(outDir, "*.dll").Length} dlls");
        return 0;
    }
}
