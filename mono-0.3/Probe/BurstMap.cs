using System; using System.Linq; using System.Reflection; using System.Runtime.InteropServices; using System.Text; using System.Collections.Generic;
namespace DinaoCoop.Probe
{
    /// <summary>Crash hunt: which job is an exported Burst function (hash from a crash stack)? Looks for the export's
    /// address inside the reflection data of every job type.</summary>
    internal static class BurstMap
    {
        [DllImport("kernel32", CharSet = CharSet.Ansi)] static extern IntPtr GetModuleHandleA(string n);
        [DllImport("kernel32", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr h, string n);
        [DllImport("kernel32")] static extern bool ReadProcessMemory(IntPtr p, IntPtr a, byte[] b, IntPtr n, out IntPtr read);
        static readonly IntPtr Self = new IntPtr(-1);
        static readonly Dictionary<string, string> Producers = new Dictionary<string, string>
        {
            { "IJobEntityBatch", "Unity.Entities.JobEntityBatchExtensions+JobEntityBatchProducer`1, Unity.Entities" },
            { "IJobEntityBatchWithIndex", "Unity.Entities.JobEntityBatchIndexExtensions+JobEntityBatchIndexProducer`1, Unity.Entities" },
            { "IJobChunk", "Unity.Entities.JobChunkExtensions+JobChunkProducer`1, Unity.Entities" },
            { "IJob", "Unity.Jobs.IJobExtensions+JobStruct`1, UnityEngine.CoreModule" },
            { "IJobFor", "Unity.Jobs.IJobForExtensions+ForJobStruct`1, UnityEngine.CoreModule" },
            { "IJobParallelFor", "Unity.Jobs.IJobParallelForExtensions+ParallelForJobStruct`1, UnityEngine.CoreModule" },
            { "IJobParallelForBatch", "Unity.Jobs.IJobParallelForBatchExtensions+JobParallelForBatchProducer`1, Unity.Jobs" },
            { "IJobParallelForDefer", "Unity.Jobs.IJobParallelForDeferExtensions+JobParallelForDeferProducer`1, Unity.Jobs" },
        };
        public static string Find(string hash)
        {
            var target = GetProcAddress(GetModuleHandleA("lib_burst_generated"), hash);
            if (target == IntPtr.Zero) return "no export " + hash;
            var sb = new StringBuilder($"target {target.ToInt64():X}; "); int n = 0, nul = 0;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] ts; try { ts = asm.GetTypes(); } catch { continue; }
                if (!asm.GetName().Name.StartsWith("DNO") && !asm.GetName().Name.StartsWith("Unity.") && asm.GetName().Name != "Assembly-CSharp") continue;
                foreach (var t in ts)
                {
                    if (!t.IsValueType || t.IsGenericTypeDefinition) continue;
                    foreach (var i in t.GetInterfaces())
                    {
                        if (!Producers.TryGetValue(i.Name, out var pn)) continue;
                        try
                        {
                            var p = Type.GetType(pn)?.MakeGenericType(t); if (p == null) continue;
                            var f = p.GetFields(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).FirstOrDefault(x => x.Name.IndexOf("eflectionData", StringComparison.OrdinalIgnoreCase) >= 0);
                            if (f == null) continue;
                            object v = f.GetValue(null); IntPtr ptr;
                            if (v is IntPtr ip) ptr = ip;
                            else
                            {
                                var buf = v.GetType().GetField("_buffer", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(v);
                                ptr = buf == null ? IntPtr.Zero : Marshal.ReadIntPtr((IntPtr)Pointer2(buf));
                            }
                            n++;
                            if (ptr == IntPtr.Zero) { nul++; continue; }
                            var b = new byte[0x300];
                            if (!ReadProcessMemory(Self, ptr, b, new IntPtr(b.Length), out _)) continue;
                            for (int o = 0; o + 8 <= b.Length; o += 8) if (BitConverter.ToInt64(b, o) == target.ToInt64()) sb.Append($"FOUND {t.FullName} ({i.Name}) +{o:X}; ");
                        }
                        catch (Exception ex) { if (nul < 3) sb.Append(t.Name + "!" + ex.GetType().Name + " "); nul++; }
                    }
                }
            }
            return sb + $"jobs {n}, without data {nul}";
        }
        static unsafe long Pointer2(object o) => o is Pointer ? (long)Pointer.Unbox(o) : ((IntPtr)o).ToInt64();
    }
}
