using AsmResolver.DotNet; using AsmResolver.DotNet.Signatures; using AsmResolver.PE.DotNet.Metadata.Tables;
// usage: fixlayout <interopDir> <sourceManagedDir> [checkonly] [Type.Full.Name ...]
// Our offline InteropGen builds from the game's real managed DLLs, which carry no Cpp2IL [FieldOffset] attributes,
// so every blittable interop struct came out with all fields at offset 0. This tool computes the real il2cpp layout
// from the SOURCE struct (declaration order, natural alignment, honouring Pack/Size and explicit offsets) and writes
// those offsets plus the total size into the interop struct (matched by name, fields by order).
var interopDir = args[0]; var srcDir = args[1];
bool check = args.Length > 2 && args[2] == "checkonly";
var show = new HashSet<string>(args.Skip(check ? 3 : 2));
var src = new Dictionary<string, TypeDefinition>();
foreach (var p in Directory.GetFiles(srcDir, "*.dll"))
{
    try { foreach (var t in ModuleDefinition.FromFile(p).GetAllTypes()) src.TryAdd(t.FullName, t); } catch { }
}
Console.WriteLine($"source types {src.Count}");
var memo = new Dictionary<TypeDefinition, (int size, int align, int[] offs)?>();
TypeDefinition Src(ITypeDescriptor d) => d == null ? null : src.TryGetValue(d.FullName, out var t) ? t : null;

(int size, int align)? SizeOf(TypeSignature s)
{
    switch (s)
    {
        case CorLibTypeSignature c:
            return c.ElementType switch
            {
                ElementType.Boolean or ElementType.I1 or ElementType.U1 => (1, 1),
                ElementType.Char or ElementType.I2 or ElementType.U2 => (2, 2),
                ElementType.I4 or ElementType.U4 or ElementType.R4 => (4, 4),
                ElementType.I8 or ElementType.U8 or ElementType.R8 or ElementType.I or ElementType.U => (8, 8),
                ElementType.String or ElementType.Object => (8, 8), // reference: not blittable, but pointer-sized
                _ => null
            };
        case PointerTypeSignature or FunctionPointerTypeSignature or SzArrayTypeSignature or ArrayTypeSignature: return (8, 8);
        case GenericInstanceTypeSignature: return null; // generic struct fields: depend on T, skip whole type
        case TypeDefOrRefSignature d:
            {
                var t = Src(d.Type);
                if (t == null) return null;
                if (t.IsEnum) return SizeOf(t.Fields.First(f => !f.IsStatic).Signature.FieldType);
                if (!t.IsValueType) return (8, 8);
                var l = Layout(t);
                return l == null ? null : (l.Value.size, l.Value.align);
            }
        default: return null;
    }
}

(int size, int align, int[] offs)? Layout(TypeDefinition t)
{
    if (memo.TryGetValue(t, out var m)) return m;
    memo[t] = null; // cycle guard
    if (t.GenericParameters.Count > 0) return null;
    var fields = t.Fields.Where(f => !f.IsStatic).ToList();
    int pack = t.ClassLayout?.PackingSize ?? 0, cls = (int)(t.ClassLayout?.ClassSize ?? 0);
    var offs = new int[fields.Count]; int cur = 0, maxAlign = 1;
    for (int i = 0; i < fields.Count; i++)
    {
        var fs = SizeOf(fields[i].Signature.FieldType);
        if (fs == null) return null;
        int a = pack > 0 ? Math.Min(fs.Value.align, pack) : fs.Value.align;
        maxAlign = Math.Max(maxAlign, a);
        if (t.IsExplicitLayout) { offs[i] = fields[i].FieldOffset ?? 0; cur = Math.Max(cur, offs[i] + fs.Value.size); }
        else { cur = (cur + a - 1) / a * a; offs[i] = cur; cur += fs.Value.size; }
    }
    int size = (cur + maxAlign - 1) / maxAlign * maxAlign;
    size = Math.Max(Math.Max(size, cls), 1);
    var r = ((int, int, int[])?)(size, maxAlign, offs);
    memo[t] = r;
    return r;
}

int fixedTypes = 0, skipped = 0, noSource = 0, mismatch = 0, alreadyOk = 0;
foreach (var path in Directory.GetFiles(interopDir, "*.dll"))
{
    ModuleDefinition mod;
    try { mod = ModuleDefinition.FromFile(path); } catch { continue; }
    int here = 0;
    foreach (var t in mod.GetAllTypes())
    {
        if (!t.IsValueType || t.IsEnum) continue;
        var fields = t.Fields.Where(f => !f.IsStatic).ToList();
        if (fields.Count == 0) continue;
        var s = Src(t);
        if (s == null && t.FullName.StartsWith("Il2Cpp"))
            src.TryGetValue(t.FullName.Substring(6), out s);
        if (s == null) { noSource++; if (show.Contains(t.FullName)) Console.WriteLine($"NOSOURCE {t.FullName}"); continue; }
        var sf = s.Fields.Where(f => !f.IsStatic).ToList();
        if (sf.Count != fields.Count) { mismatch++; Console.WriteLine($"FIELDCOUNT {t.FullName} interop {fields.Count} source {sf.Count}"); continue; }
        var l = Layout(s);
        if (l == null) { skipped++; continue; }
        bool ok = t.IsExplicitLayout && t.ClassLayout?.ClassSize == (uint)l.Value.size && fields.Select((f, i) => f.FieldOffset == l.Value.offs[i]).All(x => x);
        if (show.Contains(t.FullName) || show.Contains("*"))
            Console.WriteLine($"{(ok ? "OK " : "FIX")} {t.FullName} size {l.Value.size} align {l.Value.align}: " + string.Join(", ", fields.Select((f, i) => $"{f.Name}@{l.Value.offs[i]} (was {f.FieldOffset})")));
        if (ok) { alreadyOk++; continue; }
        if (!check)
        {
            t.Attributes = (t.Attributes & ~TypeAttributes.LayoutMask) | TypeAttributes.ExplicitLayout;
            for (int i = 0; i < fields.Count; i++) fields[i].FieldOffset = l.Value.offs[i];
            t.ClassLayout = new ClassLayout(0, (uint)l.Value.size);
        }
        here++;
    }
    if (here > 0)
    {
        Console.WriteLine($"{Path.GetFileName(path)}: {(check ? "would fix" : "fixed")} {here}");
        if (!check) { var tmp = path + ".tmp"; mod.Write(tmp); File.Move(tmp, path, true); }
    }
    fixedTypes += here;
}
Console.WriteLine($"TOTAL {(check ? "would fix" : "fixed")} {fixedTypes}, already ok {alreadyOk}, skipped (generic/unknown field) {skipped}, no source {noSource}, field count mismatch {mismatch}");
