using AsmResolver.DotNet;
using AsmResolver.IO;

// Same behaviour as Il2CppInterop's internal Il2CppAssemblyResolver: cache only, full-descriptor match.
class StrictResolver : AssemblyResolverBase
{
    public StrictResolver() : base(new ByteArrayFileService()) { }
    protected override string ProbeRuntimeDirectories(AssemblyDescriptor assembly) => null;
    public void Add(AssemblyDefinition a) => AddToCache(a, a);
}
