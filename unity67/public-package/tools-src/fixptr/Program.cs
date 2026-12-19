using AsmResolver.DotNet; using AsmResolver.DotNet.Code.Cil; using AsmResolver.DotNet.Signatures; using AsmResolver.PE.DotNet.Cil;
// usage: fixptr <interopDir> [checkonly]
// Replaces "ldc.i4.x; call IL2CPP::RenderTypeName<P>(bool)" where P contains a pointer with
// "ldtoken P; call Type::GetTypeFromHandle; ldc.i4.x; call IL2CPP::RenderTypeName(Type,bool)". Same string, no pointer generic arg.
bool check = args.Length > 1 && args[1] == "checkonly";
static bool HasPtr(TypeSignature t) => t switch {
    PointerTypeSignature => true,
    TypeDefOrRefSignature d when d.Namespace == "System" && (d.Name == "TypedReference" || d.Name == "ArgIterator" || d.Name == "RuntimeArgumentHandle") => true,
    CorLibTypeSignature c when c.ElementType == AsmResolver.PE.DotNet.Metadata.Tables.ElementType.TypedByRef => true,
    GenericInstanceTypeSignature g => g.TypeArguments.Any(HasPtr),
    TypeSpecificationSignature s => HasPtr(s.BaseType),
    _ => false };
int totalFixed = 0, totalOther = 0;
foreach (var path in Directory.GetFiles(args[0], "*.dll"))
{
    ModuleDefinition m;
    try { m = ModuleDefinition.FromFile(path); } catch { continue; }
    int fixedHere = 0, other = 0;
    IMethodDescriptor nonGeneric = null; IMethodDescriptor getTypeFromHandle = null;
    foreach (var t in m.GetAllTypes()) foreach (var md in t.Methods)
    {
        var body = md.CilMethodBody; if (body == null) continue;
        var ins = body.Instructions;
        for (int i = 0; i < ins.Count; i++)
        {
            if (ins[i].Operand is not MethodSpecification ms) continue;
            if (!ms.Signature.TypeArguments.Any(HasPtr)) continue;
            if (ms.Method.Name == "RenderTypeName" && ms.Method.DeclaringType?.FullName == "Il2CppInterop.Runtime.IL2CPP" && i > 0 && ins[i - 1].IsLdcI4())
            {
                if (!check)
                {
                    if (nonGeneric == null)
                    {
                        var il2cpp = ms.Method.DeclaringType;
                        var typeRef = m.CorLibTypeFactory.CorLibScope.CreateTypeReference("System", "Type");
                        var rthRef = m.CorLibTypeFactory.CorLibScope.CreateTypeReference("System", "RuntimeTypeHandle");
                        var typeSig = new TypeDefOrRefSignature(typeRef, false);
                        nonGeneric = new MemberReference(il2cpp, "RenderTypeName",
                            MethodSignature.CreateStatic(m.CorLibTypeFactory.String, typeSig, m.CorLibTypeFactory.Boolean));
                        getTypeFromHandle = new MemberReference(typeRef, "GetTypeFromHandle",
                            MethodSignature.CreateStatic(typeSig, new TypeDefOrRefSignature(rthRef, true)));
                    }
                    var ptrType = ms.Signature.TypeArguments[0];
                    ins.Insert(i - 1, new CilInstruction(CilOpCodes.Ldtoken, ptrType.ToTypeDefOrRef()));
                    ins.Insert(i, new CilInstruction(CilOpCodes.Call, getTypeFromHandle));
                    i += 2; // i now points at the original call again
                    ins[i].Operand = nonGeneric;
                }
                fixedHere++;
            }
            else { other++; Console.WriteLine($"  OTHER {Path.GetFileName(path)} {md.FullName}: {ms.FullName}"); }
        }
        if (!check && fixedHere > 0) body.Instructions.CalculateOffsets();
    }
    if (fixedHere > 0 || other > 0) Console.WriteLine($"{Path.GetFileName(path)}: renderTypeName-ptr {fixedHere}, other ptr generic {other}");
    if (!check && fixedHere > 0) { var tmp = path + ".tmp"; m.Write(tmp); File.Move(tmp, path, true); }
    totalFixed += fixedHere; totalOther += other;
}
Console.WriteLine($"TOTAL fixed {totalFixed} other {totalOther} {(check ? "(checkonly)" : "")}");
