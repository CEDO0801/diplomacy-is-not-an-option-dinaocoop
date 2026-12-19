using System;
using System.Collections.Generic;
using System.Linq;
using AsmResolver.DotNet;
using AsmResolver.DotNet.Signatures;

// Makes real managed DLLs look like Cpp2IL dummies for Il2CppInterop.Generator:
// no custom modifiers, no function pointers (-> IntPtr). Then checks every member signature the
// same way AssemblyRewriteContext.RewriteTypeRef walks it.
static class SigClean
{
    public static int Mods, FnPtrs;

    static TypeSignature San(TypeSignature s, ModuleDefinition m)
    {
        switch (s)
        {
            case null: return null;
            case CustomModifierTypeSignature cm: Mods++; return San(cm.BaseType, m);
            case FunctionPointerTypeSignature: FnPtrs++; return m.CorLibTypeFactory.IntPtr;
            case GenericInstanceTypeSignature gi:
                for (int i = 0; i < gi.TypeArguments.Count; i++) gi.TypeArguments[i] = San(gi.TypeArguments[i], m);
                return gi;
            case TypeSpecificationSignature ts: ts.BaseType = San(ts.BaseType, m); return ts;
            default: return s;
        }
    }

    public static void Clean(IEnumerable<AssemblyDefinition> src)
    {
        foreach (var asm in src) foreach (var mod in asm.Modules) foreach (var t in mod.GetAllTypes())
        {
            foreach (var md in t.Methods)
            {
                var sig = md.Signature; if (sig == null) continue;
                sig.ReturnType = San(sig.ReturnType, mod);
                for (int i = 0; i < sig.ParameterTypes.Count; i++) sig.ParameterTypes[i] = San(sig.ParameterTypes[i], mod);
                md.Parameters.PullUpdatesFromMethodSignature();
            }
            foreach (var f in t.Fields) if (f.Signature != null) f.Signature.FieldType = San(f.Signature.FieldType, mod);
            foreach (var p in t.Properties) if (p.Signature != null)
            {
                p.Signature.ReturnType = San(p.Signature.ReturnType, mod);
                for (int i = 0; i < p.Signature.ParameterTypes.Count; i++) p.Signature.ParameterTypes[i] = San(p.Signature.ParameterTypes[i], mod);
            }
        }
    }

    static readonly HashSet<string> Special = new() { "System.Void", "System.String", "System.Object", "System.Attribute", "System.TypedReference" };

    static string Bad(TypeSignature s)
    {
        switch (s)
        {
            case null: return null;
            case ArrayBaseTypeSignature a: return a.Rank != 1 ? null : Bad(a.BaseType);
            case GenericParameterSignature: return null;
            case ByReferenceTypeSignature br: return Bad(br.BaseType);
            case PointerTypeSignature pt: return Bad(pt.BaseType);
            case GenericInstanceTypeSignature gi:
                return Bad(gi.GenericType.ToTypeSignature()) ?? gi.TypeArguments.Select(Bad).FirstOrDefault(x => x != null);
        }
        if (s is CorLibTypeSignature || Special.Contains(s.FullName)) return null;
        return s.Resolve() == null ? $"{s.GetType().Name} {s.FullName}" : null;
    }

    public static int Check(IEnumerable<AssemblyDefinition> src, int max)
    {
        int n = 0;
        void Rep(string where, TypeSignature s) { var b = Bad(s); if (b != null && n++ < max) Console.WriteLine($"sig unresolved: {b} in {where}"); }
        foreach (var asm in src) foreach (var mod in asm.Modules) foreach (var t in mod.GetAllTypes())
        {
            foreach (var md in t.Methods)
            {
                Rep($"{t.FullName}::{md.Name} ret", md.Signature?.ReturnType);
                foreach (var p in md.Parameters) Rep($"{t.FullName}::{md.Name} param {p.Name}", p.ParameterType);
            }
            foreach (var f in t.Fields) Rep($"{t.FullName}::{f.Name} field", f.Signature?.FieldType);
            foreach (var p in t.Properties) Rep($"{t.FullName}::{p.Name} prop", p.Signature?.ReturnType);
            foreach (var i in t.Interfaces) if (i.Interface != null) Rep($"{t.FullName} iface", i.Interface.ToTypeSignature());
        }
        return n;
    }
}
