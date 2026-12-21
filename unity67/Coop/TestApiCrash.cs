// 0.4.6 (worker "crash", owner's guest crash 2026-12-20): test commands for the Ecs guard. Test copies only.
//   ecsguard [on|off|reset]     the guard switch (off = the unchecked native calls of 0.4.0-0.4.5, mutation check) and its
//                               counters: refused accesses, skipped calls on dead entities, puppet writes skipped
//   ecsprobe <ent> <Type>       what the game's unchecked lookup returns for this entity and type, WITHOUT touching the
//                               memory: the pointer, its distance to a component the entity really has, readable or not
//   ecsself                     runs every guarded call on an entity without the component and on a destroyed entity
//                               (its own two test entities) and says what each did; needs the guard on
//   ecspups [max] [moving]      guest: mapped puppets (guest entity, host unit, ObjectId, has LocalTransform, moving)
//   ecsprefabs                  prefabs with an ObjectId but no LocalTransform, ObjectIds with several prefabs
//   ecsremap <host unit>        guest: map this host unit to a new entity without LocalTransform
//   ecstype <hex value | name>  the component type(s) behind a TypeIndex value (exact, or the same low 16 bits) or a name
//   ecscleanup [max]            guest: mapped puppets with cleanup components, remnants of a destroy, puppets without Simulate
//   ecsdestroy <host unit> [apply]  guest: destroy this host unit's puppet here with the game's own DestroyEntity, the
//                               map keeps it (a puppet that vanishes without a removal from the host). Its cleanup components
//                               keep it alive as a remnant for a moment: the owner's crash case. "apply" writes one position
//                               and rotation to the remnant in the same frame, the way a host record does
//   ecsstop                     guest: end co-op here like a host stop or a kick does (role Off, no Leave())
//   ecsrejoin                   guest: join the same host again over the test TCP transport (ends an open session first)
using System;
using System.Runtime.InteropServices;
using DinaoCoop.Json;
using Unity.Entities;
using Unity.Transforms;
using Components;
using Components.RawComponents;

namespace DinaoCoop
{
    internal static unsafe class TestApiCrash
    {
        private static string Err(string e) => TestApiExt.Err(e);
        private static string Ok(JObject o) { o["ok"] = true; return o.ToString(Formatting.None); }
        private static Entity Ent(string s) { var p = s.Split(':'); var e = new Entity(); e.Index = int.Parse(p[0]); e.Version = int.Parse(p[1]); return e; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MemInfo { public IntPtr BaseAddress, AllocationBase; public uint AllocationProtect; public ushort PartitionId; public IntPtr RegionSize; public uint State, Protect, Type; }
        [DllImport("kernel32.dll")] private static extern IntPtr VirtualQuery(IntPtr address, out MemInfo info, IntPtr length);

        /// <summary>Would a read of this address fault? (committed and not no-access / guard page)</summary>
        private static bool Readable(void* p)
        {
            if (VirtualQuery((IntPtr)p, out var mi, (IntPtr)sizeof(MemInfo)) == IntPtr.Zero) return false;
            const uint Commit = 0x1000, NoAccess = 0x01, Guard = 0x100;
            return mi.State == Commit && (mi.Protect & (NoAccess | Guard)) == 0 && mi.Protect != 0;
        }

        private static JObject Counters() => new JObject
        {
            ["on"] = Ecs.GuardOn, ["refused"] = Ecs.Refused, ["skippedDead"] = Ecs.SkippedDead, ["last"] = Ecs.LastRefused,
            ["puppetSkips"] = GuestPuppetSystem.NoTransformSkips, ["role"] = Plugin.Role.ToString(), ["version"] = Plugin.Version,
            ["puppetActive"] = GuestPuppetSystem.Active, ["staleDrops"] = GuestPuppetSystem.StaleDrops,
            ["connected"] = Plugin.Net != null && Plugin.Net.Connected,
        };

        /// <summary>What one guarded call does: "ok", "refused (message)" or the unexpected exception.</summary>
        private static string Try(Action a)
        {
            try { a(); return "ok"; }
            catch (EcsMissingException ex) { return "refused (" + ex.Message + ")"; }
            catch (Exception ex) { return "OTHER " + ex.GetType().Name + " " + ex.Message; }
        }

        private static string Names(EntityManager em, Entity e)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var t in Ecs.Types(em, e)) sb.Append(sb.Length > 0 ? " " : "").Append(Ecs.Name(t));
            return sb.ToString();
        }

        private static JObject TypeRow(TypeIndex t, string how) => new JObject
        {
            ["name"] = Ecs.Name(t), ["value"] = "0x" + t.Value.ToString("X8"), ["match"] = how, ["size"] = Ecs.Size(t), ["zero"] = t.IsZeroSized,
            ["enableable"] = t.IsEnableable, ["cleanup"] = t.IsCleanupComponent, ["buffer"] = t.IsBuffer, ["category"] = Ecs.Info[t.Value].Category.ToString(),
        };

        internal static string Handle(World w, EntityManager em, string[] a)
        {
            if (a.Length == 0) return null;
            switch (a[0])
            {
                case "ecsprobe":
                {
                    if (a.Length < 3) return Err("ecsprobe <index:version> <Type>");
                    var e = Ent(a[1]);
                    if (!Safe.Alive(em, e)) return Err("no entity " + a[1]);
                    if (!Ecs.TryTi(a[2], out var ti)) return Err("no ECS type " + a[2] + " (full name)");
                    var o = new JObject { ["has"] = Ecs.Has(em, e, ti), ["type"] = Ecs.Name(ti) };
                    // the unchecked native lookup; the pointer is only looked at, never read
                    byte* raw = (byte*)Ecs.PtrROKnown(em, e, ti);
                    o["raw"] = "0x" + ((long)raw).ToString("X");
                    o["readable"] = Readable(raw);
                    // a component the entity really has, to measure the distance (a chunk is 16 KB)
                    foreach (var t in Ecs.Types(em, e))
                    {
                        if (t.Value == ti.Value || Ecs.Size(t) == 0 || !Ecs.Has(em, e, t)) continue;
                        var info = Ecs.Info[t.Value];
                        if (info.Category != TypeManager.TypeCategory.ComponentData || t.IsSharedComponentType || t.IsChunkComponent || t.IsManagedComponent) continue;
                        byte* known = (byte*)Ecs.PtrROKnown(em, e, t);
                        o["known"] = "0x" + ((long)known).ToString("X");
                        o["knownType"] = Ecs.Name(t);
                        o["distance"] = Math.Abs((long)raw - (long)known);
                        o["insideChunk"] = Math.Abs((long)raw - (long)known) < 16384;
                        break;
                    }
                    return Ok(o);
                }
                case "ecsself":
                {
                    if (!Ecs.GuardOn) return Err("guard is off: these calls would run unchecked");
                    long r0 = Ecs.Refused, s0 = Ecs.SkippedDead;
                    var tiLT = Ecs.Ti<LocalTransform>();
                    var tiH = Ecs.Ti<Health>();
                    var tiBuf = Ecs.Ti<LinkedEntityGroup>();
                    var res = new JObject();
                    // 1. an entity that exists but has neither Health nor a LinkedEntityGroup buffer
                    var live = Ecs.Create(em, Ecs.RW(tiLT));
                    res["live"] = $"{live.Index}:{live.Version}";
                    var l = new JObject();
                    l["has"] = Ecs.Has(em, live, tiH);
                    l["tryGet"] = Ecs.TryGet<Health>(em, live, out _);
                    l["get"] = Try(() => Ecs.Get<Health>(em, live));
                    l["set"] = Try(() => Ecs.Set(em, live, new Health()));
                    l["ptrRO"] = Try(() => Ecs.PtrRO(em, live, tiH));
                    l["ptrRW"] = Try(() => Ecs.PtrRW(em, live, tiH));
                    l["bufLen"] = Try(() => Ecs.BufLen(em, live, tiBuf));
                    l["buf"] = Try(() => Ecs.Buf<LinkedEntityGroup>(em, live));
                    l["getOwn"] = Try(() => Ecs.Get<LocalTransform>(em, live)); // has it: must be "ok"
                    res["missing"] = l;
                    Ecs.Destroy(em, live);
                    // 2. the same entity after its destruction
                    var d = new JObject();
                    d["exists"] = Ecs.Exists(em, live);
                    d["has"] = Ecs.Has(em, live, tiLT);
                    d["tryGet"] = Ecs.TryGet<LocalTransform>(em, live, out _);
                    d["get"] = Try(() => Ecs.Get<LocalTransform>(em, live));
                    d["set"] = Try(() => Ecs.Set(em, live, new LocalTransform()));
                    d["add"] = Try(() => Ecs.Add(em, live, tiH));
                    d["instantiate"] = Try(() => Ecs.Instantiate(em, live));
                    d["remove"] = Try(() => Ecs.Remove(em, live, tiLT));
                    d["setEnabled"] = Try(() => Ecs.SetEnabled(em, live, false));
                    d["destroy"] = Try(() => Ecs.Destroy(em, live));
                    res["dead"] = d;
                    res["refused"] = Ecs.Refused - r0; res["skippedDead"] = Ecs.SkippedDead - s0;
                    return Ok(res);
                }
                case "ecspups":
                {
                    int max = 20; bool moving = false;
                    for (int i = 1; i < a.Length; i++) { if (a[i] == "moving") moving = true; else max = int.Parse(a[i]); }
                    return Ok(GuestPuppetSystem.DebugPuppets(em, max, moving));
                }
                case "ecsprefabs": return Ok(GuestPuppetSystem.DebugPrefabs(em));
                case "ecsremap":
                {
                    var h = Ent(a[1]);
                    if (!GuestPuppetSystem.DebugRemap(em, Mirror.WireKey(h.Index, h.Version), out var old, out var ne)) return Err("no puppet for host unit " + a[1]);
                    Plugin.Write($"test api: host unit {a[1]} now maps to the new entity {ne.Index}:{ne.Version} without LocalTransform (was {old.Index}:{old.Version})");
                    return Ok(new JObject { ["e"] = $"{ne.Index}:{ne.Version}", ["old"] = $"{old.Index}:{old.Version}" });
                }
                case "ecstype":
                {
                    if (a.Length < 2) return Err("ecstype <hex value | full name>");
                    var arr = new JArray();
                    if (Ecs.TryTi(a[1], out var named)) arr.Add(TypeRow(named, "name"));
                    else
                    {
                        int v;
                        try { v = unchecked((int)Convert.ToUInt32(a[1].StartsWith("0x") ? a[1].Substring(2) : a[1], 16)); } catch { return Err("no ECS type and no hex value: " + a[1]); }
                        foreach (var kv in Ecs.Info)
                            if (kv.Key == v) arr.Add(TypeRow(kv.Value.TypeIndex, "exact"));
                        foreach (var kv in Ecs.Info)
                            if (kv.Key != v && (kv.Key & 0xFFFF) == (v & 0xFFFF) && arr.Count < 12) arr.Add(TypeRow(kv.Value.TypeIndex, "low16"));
                    }
                    return Ok(new JObject { ["types"] = arr, ["total"] = Ecs.Info.Count });
                }
                case "ecscleanup": return Ok(GuestPuppetSystem.DebugCleanup(em, a.Length > 1 ? int.Parse(a[1]) : 12));
                case "ecsdestroy":
                {
                    var h = Ent(a[1]);
                    var e = GuestPuppetSystem.Resolve(Mirror.WireKey(h.Index, h.Version));
                    if (e == Entity.Null) return Err("no puppet for host unit " + a[1]);
                    string before = Names(em, e);
                    Ecs.Destroy(em, e);
                    bool still = Ecs.Exists(em, e);
                    var o = new JObject { ["e"] = $"{e.Index}:{e.Version}", ["exists"] = still, ["left"] = still ? Names(em, e) : "", ["before"] = before };
                    if (still)
                    {
                        var tiLT = Ecs.Ti<LocalTransform>();
                        o["has"] = Ecs.Has(em, e, tiLT);
                        // the unchecked native lookup; the pointer is only looked at here
                        byte* raw = (byte*)Ecs.PtrROKnown(em, e, tiLT);
                        o["raw"] = "0x" + ((long)raw).ToString("X");
                        o["readable"] = Readable(raw);
                    }
                    Plugin.Write($"test api: puppet {e.Index}:{e.Version} of host unit {a[1]} destroyed here, still in the map; entity exists {still}, components left: {o["left"]}, unchecked LocalTransform pointer {o["raw"]} readable {o["readable"]}");
                    if (still && a.Length > 2 && a[2] == "apply")
                    {
                        GuestPuppetSystem.DebugWrite(em, e);
                        o["applied"] = true;
                    }
                    return Ok(o);
                }
            }
            return Menu(a);
        }

        internal static string Menu(string[] a)
        {
            if (a.Length == 0) return null;
            switch (a[0])
            {
                case "ecsguard":
                    if (a.Length > 1)
                    {
                        if (a[1] == "on" || a[1] == "off")
                        {
                            Ecs.GuardOn = a[1] == "on";
                            Features.Set("ecsguard", Ecs.GuardOn);
                            Plugin.Write("test api: Ecs guard " + a[1]);
                        }
                        else if (a[1] == "reset") { Ecs.Refused = 0; Ecs.SkippedDead = 0; Ecs.LastRefused = ""; GuestPuppetSystem.NoTransformSkips = 0; }
                        else return Err("ecsguard [on|off|reset]");
                    }
                    return Ok(Counters());
                case "ecsstop":
                    if (Plugin.Role != Role.Guest) return Err("not a guest (role " + Plugin.Role + ")");
                    Plugin.StopCoop("test: the guest's co-op ends");
                    return Ok(Counters());
                case "ecsrejoin":
                    if (Plugin.Role == Role.Host) return Err("this is the host");
                    if (Plugin.Role == Role.Guest) Plugin.StopCoop("test rejoin");
                    CoopMenu.ResetGuestState();
                    Plugin.StartCoop(Role.Guest, 0, false);
                    return Ok(Counters());
            }
            return null;
        }
    }
}
