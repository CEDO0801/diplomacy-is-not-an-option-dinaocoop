using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Components.RawComponents;
using Components.RawComponents.UIComponents;
using DinaoCoop.Json;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

namespace DinaoCoop
{
    /// <summary>
    /// 0.4.6: what the host hears and reads at the top of the screen also reaches the guest (owner playtest 2026-12-21:
    /// the guest heard no fights, no workers, no spells, no building sounds, got no "under attack" notes, no wave or
    /// famine message and no battle music).
    ///
    /// The game does not play sounds where they happen. Its simulation systems put small task components into the world
    /// (PlayActionAudioTask, OneShotEventTask, UnitActionAudioTask, Unit2dVoiceAudioTask ...) and one system, AudioBridge,
    /// plays and removes them once per frame. Notes work the same way with UIBridge (UnderAttackEventMessage,
    /// UIBridgeCommandPredefinedWarning ...). On the guest the simulation systems that make those tasks are off, and the
    /// mirror never copies audio components, so its two bridges had nothing to do.
    ///
    /// Host: just before each bridge runs, every new task is counted and sent ("aud"). Guest: the same tasks are put into
    /// its own world just before its own bridge runs, so the game itself plays them (3D position, volume settings, the
    /// player's language). Tasks of a forwarded kind that the guest made itself are removed, so nothing plays twice.
    /// Unit voices that answer a command go to the player who gave it: the guest's go to the guest only, the host's
    /// stay on the host. Music: the host sends its music state; the guest keeps the wave tag the game's music logic
    /// reads equal to the host's.
    ///
    /// Features (DINAO_COOP_OFF): audiosync (sounds), notesync (notes at the top), musicsync (music).
    /// </summary>
    internal static unsafe class AudioSync
    {
        internal enum Kind { Own, Unit, Shot }
        internal enum Stage { Audio, Ui }

        internal sealed class Spec
        {
            public string Key; public Type T; public Kind K; public Stage S; public string Feature;
            public int SubOff = -1; public Type SubEnum;
            public Func<byte[], string> Name;        // own sub name from the bytes
            public Func<int, bool> Send;             // host: forward this sub type (null = all)
            public Func<int, bool> DropLocal;        // guest: remove tasks of this sub type it made itself (null = all)
            public Type[] With = Type.EmptyTypes;    // the bridge's own query: a task seen there is always consumed in that frame
            public Type[] None = Type.EmptyTypes;    // ... and what that query leaves out: such a task waits on its unit, unplayed
            public bool Fresh;                       // every sighting is a new task (needs With/None = the bridge's query)
            public TypeIndex Ti; public int Size; public bool Ready, Bad;
            public Ecs.Query Q, All;
            public HashSet<ulong> Prev = new HashSet<ulong>(), Cur = new HashSet<ulong>(), Ours = new HashSet<ulong>();
            public HashSet<ulong> Now = new HashSet<ulong>(); // guest: units that got a host task in this frame
            public int Index;
        }

        public static readonly ConcurrentQueue<JObject> Incoming = new ConcurrentQueue<JObject>();
        internal static readonly SortedDictionary<string, int> Counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        internal static readonly List<string> Recent = new List<string>();
        internal static void Count(string k, int n = 1) { Counts.TryGetValue(k, out int v); Counts[k] = v + n; }

        private static Spec[] _specs;
        internal static Spec[] Specs => _specs ??= Build();
        private static IntPtr _world;
        private static int _logged, _errLogged;

        // host: units the guest has just commanded (their answer voice belongs to the guest)
        private static readonly Dictionary<ulong, int> GuestCmd = new Dictionary<ulong, int>();
        private const int GuestCmdFrames = 90;

        // guest: records waiting for the display clock (the guest shows the world a little later than the host)
        private struct Pending { public float Ts, Arrived; public JArray Rec; public int Tries; }
        private static readonly List<Pending> PendA = new List<Pending>(), PendU = new List<Pending>();
        private const float MaxWait = 1.0f;
        private const int MaxTries = 20;

        // music
        internal static int HostMusic = -1; internal static bool HostTag, HostFight; internal static int HostMusicSeq;
        private static string _musicSent; private static float _musicNext;
        private static Entity _ourTag; private static int _forcedSeq = -1; private static float _differSince = -1f;
        private static Ecs.Query _tagQ, _fightQ;

        private static bool No(int _) => false;

        private static Spec[] Build()
        {
            var warn = new HashSet<int>
            {
                (int)Utility.EnumsStorage.PredefinedWarningMessageType.WaveComing, (int)Utility.EnumsStorage.PredefinedWarningMessageType.WaveComingStrong,
                (int)Utility.EnumsStorage.PredefinedWarningMessageType.FinalWave, (int)Utility.EnumsStorage.PredefinedWarningMessageType.AllSidesWave,
                (int)Utility.EnumsStorage.PredefinedWarningMessageType.AllSidesWaveStrong, (int)Utility.EnumsStorage.PredefinedWarningMessageType.HungerInTheCity,
                (int)Utility.EnumsStorage.PredefinedWarningMessageType.PeopleDieFromHunger, (int)Utility.EnumsStorage.PredefinedWarningMessageType.SoldiersDieFromHunger,
                (int)Utility.EnumsStorage.PredefinedWarningMessageType.AirshipReturned, (int)Utility.EnumsStorage.PredefinedWarningMessageType.WormReturned,
                (int)Utility.EnumsStorage.PredefinedWarningMessageType.GameSaved, (int)Utility.EnumsStorage.PredefinedWarningMessageType.TownHallUpgraded,
                (int)Utility.EnumsStorage.PredefinedWarningMessageType.TownHallUndeadUpgraded, (int)Utility.EnumsStorage.PredefinedWarningMessageType.RitualStarted,
                (int)Utility.EnumsStorage.PredefinedWarningMessageType.DroughtStarted, (int)Utility.EnumsStorage.PredefinedWarningMessageType.DroughtEnded,
                (int)Utility.EnumsStorage.PredefinedWarningMessageType.UndeadResurrectionLimit,
            };
            var list = new List<Spec>
            {
                new Spec { Key = "act", T = typeof(PlayActionAudioTask), K = Kind.Own, S = Stage.Audio, Feature = "audiosync", SubOff = 0, SubEnum = typeof(Audio.ActionAudioEventType) },
                new Spec { Key = "notif", T = typeof(PlayNotificationAudioTask), K = Kind.Own, S = Stage.Audio, Feature = "audiosync", SubOff = 0, SubEnum = typeof(Audio.NotificationAudioEventType) },
                new Spec { Key = "amb", T = typeof(AmbientParameterChangeAudioTask), K = Kind.Own, S = Stage.Audio, Feature = "audiosync", SubOff = 0, Send = No, DropLocal = No },
                new Spec { Key = "shot", T = typeof(OneShotEventTask), K = Kind.Shot, S = Stage.Audio, Feature = "audiosync", SubOff = 0, SubEnum = typeof(Audio.MapOneShotEventType) },
                new Spec { Key = "v3", T = typeof(Unit3dVoiceAudioTask), K = Kind.Unit, S = Stage.Audio, Feature = "audiosync", SubOff = 0, SubEnum = typeof(Utility.EnumsStorage.Unit3dVoiceEventType) },
                new Spec { Key = "ua", T = typeof(UnitActionAudioTask), K = Kind.Unit, S = Stage.Audio, Feature = "audiosync", Fresh = true, With = new[] { typeof(PotentialAudioSource), typeof(LocalTransform) },
                    None = new[] { typeof(Components.RawComponents.Dead), typeof(PlayingAudioSource) } }, // a dead or still sounding unit keeps its task: not a new one each frame
                new Spec { Key = "v2", T = typeof(Unit2dVoiceAudioTask), K = Kind.Unit, S = Stage.Audio, Feature = "audiosync", SubOff = 16, SubEnum = typeof(Utility.EnumsStorage.Unit2dVoiceEventType), Fresh = true, With = new[] { typeof(PotentialAudioSource), typeof(Components.UnitBase) } },
                new Spec { Key = "clr", T = typeof(ClearPlayingAudioSourceTask), K = Kind.Unit, S = Stage.Audio, Feature = "audiosync", Fresh = true, DropLocal = No },
                new Spec { Key = "air", T = typeof(SetAirShipAudioEventTask), K = Kind.Unit, S = Stage.Audio, Feature = "audiosync", DropLocal = No },
                new Spec { Key = "ray", T = typeof(SetDeathRayAudioEventTask), K = Kind.Unit, S = Stage.Audio, Feature = "audiosync", Send = No, DropLocal = No },
                new Spec { Key = "sel", T = typeof(SelectionAudioTask), K = Kind.Unit, S = Stage.Audio, Feature = "audiosync", Send = No, DropLocal = No },
                new Spec { Key = "ent", T = typeof(Components.Commands.PlayEntityAudioCommand), K = Kind.Unit, S = Stage.Audio, Feature = "audiosync", Send = No, DropLocal = No },
                new Spec { Key = "under", T = typeof(UnderAttackEventMessage), K = Kind.Own, S = Stage.Ui, Feature = "notesync",
                    Name = b => { string s = (b[8] != 0 ? "B" : "") + (b[9] != 0 ? "C" : "") + (b[10] != 0 ? "T" : "") + (b[11] != 0 ? "W" : ""); return s.Length == 0 ? "unit" : s; } },
                new Spec { Key = "warn", T = typeof(UIBridgeCommandPredefinedWarning), K = Kind.Own, S = Stage.Ui, Feature = "notesync", SubOff = 0,
                    SubEnum = typeof(Utility.EnumsStorage.PredefinedWarningMessageType), Send = warn.Contains, DropLocal = warn.Contains },
                new Spec { Key = "dlg", T = typeof(UIBridgeCommandCustomDialogueMessages), K = Kind.Own, S = Stage.Ui, Feature = "notesync", SubOff = 0,
                    Name = b => Enum.ToObject(typeof(Utility.EnumsStorage.PredefinedCustomDialogueMessageType), (int)b[0]) + (b.Length > 4 && b[4] != 0 ? "+" : "-") },
            };
            for (int i = 0; i < list.Count; i++) list[i].Index = i;
            return list.ToArray();
        }

        internal static Spec ByKey(string key) { foreach (var s in Specs) if (s.Key == key) return s; return null; }

        private static bool Prepare(Spec s)
        {
            if (s.Ready) return true;
            if (s.Bad) return false;
            try
            {
                s.Ti = Ecs.TiOf(s.T);
                s.Size = Ecs.Size(s.Ti);
                var types = new ComponentType[1 + s.With.Length + s.None.Length];
                types[0] = Ecs.RO(s.Ti);
                for (int i = 0; i < s.With.Length; i++) types[i + 1] = Ecs.RO(Ecs.TiOf(s.With[i]));
                for (int i = 0; i < s.None.Length; i++) types[i + 1 + s.With.Length] = Ecs.Excl(Ecs.TiOf(s.None[i]));
                s.Q = new Ecs.Query(types);
                s.All = types.Length == 1 ? s.Q : new Ecs.Query(Ecs.RO(s.Ti));
                s.Ready = true;
                return true;
            }
            catch (Exception ex) { s.Bad = true; Plugin.Write($"audio sync: type {s.Key} not usable: {ex.GetBaseException().Message}"); return false; }
        }

        internal static byte[] Bytes(EntityManager em, Entity e, Spec s)
        {
            if (s.Size == 0) return Array.Empty<byte>();
            var r = new byte[s.Size];
            byte* p = (byte*)Ecs.PtrRO(em, e, s.Ti);
            for (int i = 0; i < r.Length; i++) r[i] = p[i];
            return r;
        }

        internal static int Sub(Spec s, byte[] b) => s.SubOff >= 0 && s.SubOff < b.Length ? b[s.SubOff] : -1;

        internal static string KeyOf(Spec s, byte[] b)
        {
            if (s.Name != null) return s.Key + "/" + s.Name(b);
            int sub = Sub(s, b);
            if (sub < 0) return s.Key;
            return s.Key + "/" + (s.SubEnum != null ? Enum.ToObject(s.SubEnum, Convert.ChangeType(sub, Enum.GetUnderlyingType(s.SubEnum))).ToString() : sub.ToString());
        }

        private const string HexChars = "0123456789abcdef";
        internal static string Hex(byte[] b)
        {
            var c = new char[b.Length * 2];
            for (int i = 0; i < b.Length; i++) { c[2 * i] = HexChars[b[i] >> 4]; c[2 * i + 1] = HexChars[b[i] & 15]; }
            return new string(c);
        }
        internal static byte[] UnHex(string s)
        {
            var b = new byte[s.Length / 2];
            for (int i = 0; i < b.Length; i++) b[i] = (byte)((Val(s[2 * i]) << 4) | Val(s[2 * i + 1]));
            return b;
        }
        private static int Val(char c) => c <= '9' ? c - '0' : c - 'a' + 10;

        private static bool IsVoiceSelect(int sub) =>
            sub == (int)Utility.EnumsStorage.Unit2dVoiceEventType.Select || sub == (int)Utility.EnumsStorage.Unit2dVoiceEventType.SelectBonus;

        // guest: the sound of its own build click plays at once (Systems.cs BuildSound). The host makes the same sound
        // when it places that building; that copy is swallowed here instead of playing a second time.
        private static readonly List<float> Echo = new List<float>();
        private const float EchoWait = 3f;
        private static bool IsBuildAct(int sub) =>
            sub == (int)Audio.ActionAudioEventType.SmallBuild || sub == (int)Audio.ActionAudioEventType.MediumBuild
            || sub == (int)Audio.ActionAudioEventType.BigBuild || sub == (int)Audio.ActionAudioEventType.TrapBuild;
        private static bool TakeEcho()
        {
            float real = UnityEngine.Time.realtimeSinceStartup;
            Echo.RemoveAll(t => t < real);
            if (Echo.Count == 0) return false;
            Echo.RemoveAt(0);
            return true;
        }

        private static bool GuidEmpty(byte[] b) { for (int i = 0; i < 16 && i < b.Length; i++) if (b[i] != 0) return false; return true; }

        // ------------------------------------------------------------------ per frame, just before a bridge runs
        public static void Before(Stage stage, SystemBase system)
        {
            bool linked = Plugin.Role != Role.Off && Plugin.Net != null && Plugin.Net.Connected;
            if (!linked && !Plugin.TestMode) return;
            var em = system.EntityManager;
            if (_world != em.m_EntityDataAccess) { _world = em.m_EntityDataAccess; ResetWorld(); }
            bool host = linked && Plugin.Role == Role.Host;
            bool guest = linked && Plugin.Role == Role.Guest && GuestPuppetSystem.Active;
            bool send = host && HostSnapshotSystem.GuestReady;
            int frame = UnityEngine.Time.frameCount;

            if (stage == Stage.Audio && Plugin.TestMode) { TestApiAudio.TrailTick(em); TestApiAudio.WarnTick(); }
            foreach (var s in Specs) if (s.S == stage) s.Now.Clear();
            if (guest) { Pull(em); Inject(stage, em); }
            else if (!Incoming.IsEmpty || PendA.Count > 0 || PendU.Count > 0) { while (Incoming.TryDequeue(out _)) { } PendA.Clear(); PendU.Clear(); }

            if (stage == Stage.Audio && host)
            {
                // the guest's selection is on the host's units while one of its commands is applied
                if (Replay.SavedSelection != null)
                    foreach (var e in Commands.Selected.Entities(em)) GuestCmd[e.m_RawData] = frame + GuestCmdFrames;
                if (GuestCmd.Count > 400)
                {
                    var old = new List<ulong>();
                    foreach (var kv in GuestCmd) if (kv.Value < frame) old.Add(kv.Key);
                    foreach (var k in old) GuestCmd.Remove(k);
                }
            }

            JArray outList = null;
            foreach (var s in Specs)
            {
                if (s.S != stage || !Prepare(s)) continue;
                if (s.Q.Count(em) == 0) { s.Prev.Clear(); if (s.None.Length == 0) s.Ours.Clear(); else Prune(em, s); continue; }
                var ents = s.Q.Entities(em);
                s.Cur.Clear();
                bool on = Features.On(s.Feature);
                foreach (var e in ents)
                {
                    s.Cur.Add(e.m_RawData);
                    bool ours = s.Ours.Contains(e.m_RawData);
                    if (!s.Fresh && s.Prev.Contains(e.m_RawData)) continue; // still waiting for its bridge (pause): counted before
                    var b = Bytes(em, e, s);
                    int sub = Sub(s, b);
                    string key = KeyOf(s, b);

                    if (guest && on && !ours)
                    {
                        bool drop = s.DropLocal == null || s.DropLocal(sub);
                        if (s.Key == "v2") drop = !IsVoiceSelect(sub);
                        if (s.Key == "act" && IsBuildAct(sub))
                        {
                            drop = false; // the guest's own click
                            Echo.Add(UnityEngine.Time.realtimeSinceStartup + EchoWait);
                            Count("own/" + key);
                        }
                        if (drop)
                        {
                            if (s.K == Kind.Own || (s.K == Kind.Shot && !Ecs.Has<LocalTransform>(em, e))) Ecs.Destroy(em, e); else Ecs.Remove(em, e, s.Ti);
                            s.Cur.Remove(e.m_RawData);
                            Count("drop/" + key);
                            continue;
                        }
                    }

                    if (send && on)
                    {
                        bool fwd = s.Send == null || s.Send(sub);
                        if (s.Key == "v2")
                        {
                            if (IsVoiceSelect(sub)) fwd = false; // each player's own selection voice
                            else if (GuestCmd.TryGetValue(e.m_RawData, out int until) && until >= frame)
                            {
                                // the answer to the guest's command: for the guest, not for the host
                                Add(ref outList, s, b, e, em);
                                Ecs.Remove(em, e, s.Ti);
                                s.Cur.Remove(e.m_RawData);
                                Count("moved/" + key);
                                continue;
                            }
                            else fwd = sub == (int)Utility.EnumsStorage.Unit2dVoiceEventType.Done || !GuidEmpty(b); // not the host's own command answers
                        }
                        if (fwd) { Add(ref outList, s, b, e, em); Count("sent/" + key); }
                    }
                    Count("seen/" + key);
                    Note(key);
                }
                // a host task stays "ours" until the bridge takes it: at once, or (None) when its unit is free again
                if (s.Fresh && s.None.Length == 0) s.Ours.Clear();
                else if (s.Fresh) { s.Ours.ExceptWith(s.Cur); Prune(em, s); }
                else if (s.Ours.Count > 0) s.Ours.IntersectWith(s.Cur);
                var t = s.Prev; s.Prev = s.Cur; s.Cur = t;
            }

            JObject msg = null;
            if (outList != null) msg = new JObject { ["t"] = "aud", ["ts"] = Math.Round(Snapshot.Now(em), 3), [stage == Stage.Audio ? "a" : "u"] = outList };
            if (stage == Stage.Audio)
            {
                if (send && Features.On("musicsync")) MusicHost(em, ref msg);
                if (guest && Features.On("musicsync")) MusicGuestBefore(em);
            }
            if (msg != null) Plugin.Net.Send(Replay.Line(msg));
        }

        private static void Prune(EntityManager em, Spec s)
        {
            if (s.Ours.Count < 256) return;
            s.Ours.RemoveWhere(raw => { var e = new Entity { m_RawData = raw }; return !Safe.Alive(em, e) || !Ecs.Has(em, e, s.Ti); });
        }

        private static void Note(string key)
        {
            if (!Plugin.TestMode) return;
            Recent.Add(UnityEngine.Time.frameCount + " " + key);
            if (Recent.Count > 400) Recent.RemoveRange(0, 100);
        }

        private static void Add(ref JArray list, Spec s, byte[] b, Entity e, EntityManager em)
        {
            list ??= new JArray();
            if (s.K == Kind.Shot)
            {
                var t = Ecs.Get<OneShotEventTask>(em, e);
                var p = Ecs.Has<LocalTransform>(em, e) ? Ecs.Get<LocalTransform>(em, e).Position : t.translation;
                list.Add(new JArray(s.Index, (int)t.type, Math.Round(t.parameter, 3), Math.Round(p.x, 2), Math.Round(p.y, 2), Math.Round(p.z, 2)));
            }
            else if (s.K == Kind.Unit) list.Add(new JArray(s.Index, Hex(b), Commands.ToWire(e)));
            else list.Add(new JArray(s.Index, Hex(b)));
        }

        // ------------------------------------------------------------------ guest
        private static void Pull(EntityManager em)
        {
            float real = UnityEngine.Time.realtimeSinceStartup;
            while (Incoming.TryDequeue(out var m))
            {
                float ts = m["ts"] != null ? (float)m["ts"] : 0f;
                if (m["a"] is JArray a) foreach (JArray r in a) PendA.Add(new Pending { Ts = ts, Arrived = real, Rec = r });
                if (m["u"] is JArray u) foreach (JArray r in u) PendU.Add(new Pending { Ts = ts, Arrived = real, Rec = r });
                if (m["m"] is JArray mu)
                {
                    HostMusic = (int)mu[0]; HostTag = (int)mu[1] != 0; HostFight = (int)mu[2] != 0; HostMusicSeq++;
                    if (_logged++ < 12) Plugin.Write($"audio sync: host music {(Audio.MusicState)(byte)HostMusic}, wave tag {HostTag}, fight {HostFight}");
                }
            }
        }

        private static void Inject(Stage stage, EntityManager em)
        {
            var pend = stage == Stage.Audio ? PendA : PendU;
            if (pend.Count == 0) return;
            float now = Snapshot.Now(em), real = UnityEngine.Time.realtimeSinceStartup;
            int keep = 0;
            for (int i = 0; i < pend.Count; i++)
            {
                var p = pend[i];
                bool late = real - p.Arrived > MaxWait;
                if (now < p.Ts && !late) { pend[keep++] = p; continue; }
                var spec = Specs[(int)p.Rec[0]];
                if (!Prepare(spec)) continue;
                if (!Features.On(spec.Feature)) { Count("off/" + spec.Key); continue; } // switched off on this side
                try
                {
                    int done = Apply(em, spec, p.Rec, !late, out string key);
                    if (done == Wait) { pend[keep++] = p; continue; } // its unit still carries the task before it: next frame
                    if (done == Unknown)
                    {
                        if (++p.Tries <= MaxTries && !late) { pend[keep++] = p; continue; }
                        Count("unmapped/" + key);
                        continue;
                    }
                    Count("recv/" + key);
                    if (late && now < p.Ts) Count("late/" + spec.Key);
                    if (_logged++ < 12) Plugin.Write($"audio sync: from the host {key}");
                }
                catch (Exception ex) { Count("error/" + spec.Key); if (_errLogged++ < 5) Plugin.Write($"audio sync: record {spec.Key} skipped: {ex.GetBaseException().Message}"); }
            }
            pend.RemoveRange(keep, pend.Count - keep);
        }

        private const int Unknown = 0, Done = 1, Wait = 2;

        /// <summary>Puts one host task into the guest world. Unknown: its unit is not known here (yet). Wait: the unit
        /// still carries an earlier task of this kind from the host (two host frames arrived in one guest frame; a unit
        /// holds one task of a kind, so the second waits a frame instead of replacing the first).</summary>
        private static int Apply(EntityManager em, Spec s, JArray rec, bool mayWait, out string key)
        {
            if (s.K == Kind.Shot)
            {
                var t = new OneShotEventTask { type = (Audio.MapOneShotEventType)(byte)(int)rec[1], parameter = (float)rec[2], translation = new float3((float)rec[3], (float)rec[4], (float)rec[5]) };
                key = s.Key + "/" + t.type;
                var e = Ecs.Create(em, Ecs.RW(s.Ti));
                Ecs.Set(em, e, t);
                s.Ours.Add(e.m_RawData);
                return Done;
            }
            var b = UnHex((string)rec[1]);
            key = KeyOf(s, b);
            if (b.Length != s.Size) throw new Exception($"size {b.Length}, here {s.Size}");
            Entity target;
            if (s.Key == "act" && IsBuildAct(Sub(s, b)) && TakeEcho()) { Count("echo/" + key); return Done; }
            if (s.K == Kind.Own) target = Ecs.Create(em, Ecs.RW(s.Ti));
            else
            {
                target = Commands.InMapper != null ? Commands.InMapper((string)rec[2]) : Entity.Null;
                if (target == Entity.Null || !Safe.Alive(em, target)) return Unknown;
                // the game's bridge only plays a task on a unit that has these; without them the task would stay on it
                foreach (var w in s.With)
                    if (!Ecs.Has(em, target, Ecs.TiOf(w))) { Count("nosrc/" + key); return Done; }
                if (s.Now.Contains(target.m_RawData)) { if (mayWait) return Wait; Count("merged/" + key); }
                else if (s.None.Length > 0 && s.Ours.Contains(target.m_RawData)) Count("over/" + key); // its unit still sounds here: the newer task replaces the waiting one, as in the game
                if (!Ecs.Has(em, target, s.Ti)) Ecs.Add(em, target, s.Ti);
                s.Now.Add(target.m_RawData);
            }
            if (b.Length > 0) fixed (byte* p = b) Ecs.SetRaw(em, target, s.Ti, p, b.Length);
            s.Ours.Add(target.m_RawData);
            return Done;
        }

        // ------------------------------------------------------------------ music
        internal static int MusicNow() { try { return (int)Audio.AudioManager.CurrentMusicState; } catch (Exception) { return -1; } }
        internal static int TagCount(EntityManager em) => (_tagQ ??= new Ecs.Query(Ecs.RO(Ecs.TiOf(typeof(Components.ActiveWaveSwitchMusic))))).Count(em);
        internal static int FightCount(EntityManager em) =>
            (_fightQ ??= new Ecs.Query(Ecs.RO(Ecs.TiOf(typeof(FightTarget))), Ecs.Excl(Ecs.TiOf(typeof(Components.RawComponents.Dead))))).Count(em);

        private static void MusicHost(EntityManager em, ref JObject msg)
        {
            int state = MusicNow();
            bool tag = TagCount(em) > 0, fight = FightCount(em) > 0;
            string now = state + "," + (tag ? 1 : 0) + "," + (fight ? 1 : 0);
            float real = UnityEngine.Time.realtimeSinceStartup;
            if (now == _musicSent && real < _musicNext) return;
            _musicSent = now; _musicNext = real + 2f;
            msg ??= new JObject { ["t"] = "aud", ["ts"] = Math.Round(Snapshot.Now(em), 3) };
            msg["m"] = new JArray(state, tag ? 1 : 0, fight ? 1 : 0);
        }

        /// <summary>The game's music logic reads the wave tag (battle music while a big wave is on the map). The guest
        /// has no waves of its own, so the tag is kept equal to the host's.</summary>
        private static void MusicGuestBefore(EntityManager em)
        {
            if (HostMusic < 0) return;
            bool ourAlive = _ourTag != Entity.Null && Ecs.Exists(em, _ourTag);
            if (HostTag)
            {
                if (TagCount(em) == 0)
                {
                    _ourTag = Ecs.Create(em, Ecs.RW(Ecs.TiOf(typeof(Components.ActiveWaveSwitchMusic))));
                    Count("music/tag+");
                    Plugin.Write("audio sync: wave music tag set (host has a big wave on the map)");
                }
            }
            else if (TagCount(em) > 0)
            {
                var ti = Ecs.TiOf(typeof(Components.ActiveWaveSwitchMusic));
                foreach (var e in _tagQ.Entities(em))
                {
                    if (ourAlive && e == _ourTag) Ecs.Destroy(em, e); else Ecs.Remove(em, e, ti);
                }
                _ourTag = Entity.Null;
                Count("music/tag-");
                Plugin.Write("audio sync: wave music tag removed (host has none)");
            }
        }

        /// <summary>After the guest's own audio bridge: the "fight has started" part of the battle music (the game reads
        /// FightTarget, which only the host's fight systems set), and maps with their own music triggers.</summary>
        public static void After(Il2CppSystems.AudioBridge bridge)
        {
            if (Plugin.Role != Role.Guest || !GuestPuppetSystem.Active || HostMusic < 0 || !Features.On("musicsync")) return;
            int mine = MusicNow();
            const int Idle = (int)Audio.MusicState.Idle, Battle = (int)Audio.MusicState.Battle;
            if (HostFight && mine == Battle) bridge._manager.SetBattleMusicState(true);
            bool both = (mine == Idle || mine == Battle) && (HostMusic == Idle || HostMusic == Battle);
            if (!both || mine == HostMusic) { _differSince = -1f; return; }
            float real = UnityEngine.Time.realtimeSinceStartup;
            if (_differSince < 0f) { _differSince = real; return; }
            if (real - _differSince < 1f || _forcedSeq == HostMusicSeq) return;
            // still different after a second: a map that switches its music by its own triggers. Once per host change.
            _forcedSeq = HostMusicSeq;
            Audio.AudioManager.SetMusicStateStatic((Audio.MusicState)(byte)HostMusic);
            Count("music/forced");
            Plugin.Write($"audio sync: music set to the host's {(Audio.MusicState)(byte)HostMusic} (was {(Audio.MusicState)(byte)mine})");
        }

        private static void ResetWorld()
        {
            foreach (var s in Specs) { s.Prev.Clear(); s.Cur.Clear(); s.Ours.Clear(); s.Now.Clear(); }
            GuestCmd.Clear(); PendA.Clear(); PendU.Clear(); Echo.Clear();
            while (Incoming.TryDequeue(out _)) { }
            HostMusic = -1; HostTag = HostFight = false; _musicSent = null; _ourTag = Entity.Null; _forcedSeq = -1; _differSince = -1f;
            _logged = 0;
        }

        internal static int PendingCount => PendA.Count + PendU.Count;
    }

    [HarmonyLib.HarmonyPatch(typeof(Il2CppSystems.AudioBridge), "OnUpdateSimulation")]
    internal static class AudioBridgeSyncPatch
    {
        private static void Prefix(Il2CppSystems.AudioBridge __instance)
        {
            try { AudioSync.Before(AudioSync.Stage.Audio, __instance); }
            catch (Exception ex) { Guard.Report("AudioSync", ex); }
        }

        private static void Postfix(Il2CppSystems.AudioBridge __instance)
        {
            try { AudioSync.After(__instance); }
            catch (Exception ex) { Guard.Report("AudioSync music", ex); }
        }
    }

    [HarmonyLib.HarmonyPatch(typeof(Il2CppSystems.GameStateSystems.UIBridge), "OnUpdateSimulation")]
    internal static class UiBridgeNotePatch
    {
        private static void Prefix(Il2CppSystems.GameStateSystems.UIBridge __instance)
        {
            try { AudioSync.Before(AudioSync.Stage.Ui, __instance); }
            catch (Exception ex) { Guard.Report("AudioSync notes", ex); }
        }
    }
}
