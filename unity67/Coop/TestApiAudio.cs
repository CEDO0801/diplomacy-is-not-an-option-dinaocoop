using System;
using System.Collections.Generic;
using System.Linq;
using Components.RawComponents;
using DinaoCoop.Json;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

namespace DinaoCoop
{
    /// <summary>
    /// 0.4.6 test commands for sound, notes at the top, music and the arrow trail (test copies only, DINAO_COOP_TESTMODE=1).
    ///   aud counts [prefix]         AudioSync counters: seen/ sent/ moved/ recv/ drop/ unmapped/ late/ music/ and, with
    ///                               "aud rec on", played/&lt;FMOD event path&gt; (what this copy really started)
    ///   aud reset                   counters to zero
    ///   aud state                   music state here and the host's, wave tag, fights, waiting records, sound emitters, tasks left over
    ///   aud rec on                  recorder patches (FMOD event start, warning line, alert on the minimap); needs DINAO_COOP_TESTREC=1
    ///   aud units [n] [enemy]       units that can make a sound: wire id, object id, position
    ///   aud make &lt;key&gt; &lt;sub&gt; [id|x z]   one task as the game makes it: act/notif/warn/dlg/under (own entity), shot (x z),
    ///                               v2/v3/ua/clr (on unit id). sub = enum number or name; under: flags B,C,T,W or "unit" and x z
    ///   aud tag on|off              the big-wave music tag (host: what a major wave sets)
    ///   aud music [state]           music state; with a number sets it as the game does (2 idle, 3 battle)
    ///   aud trail on|off|get        arrow samples: fly data, position, clock, shader time, prefab found, draw system state
    /// </summary>
    internal static unsafe class TestApiAudio
    {
        private static string Err(string e) => TestApiExt.Err(e);
        private static string Ok(JObject o) { o["ok"] = true; return o.ToString(Formatting.None); }

        internal static string Handle(World w, EntityManager em, string[] a)
        {
            if (a.Length == 0 || a[0] != "aud") return null;
            string op = a.Length > 1 ? a[1] : "counts";
            switch (op)
            {
                case "state": return State(w, em);
                case "units": return Units(em, a);
                case "make": return Make(em, a);
                case "tag": return Tag(em, a);
                case "trail": return Trail(w, em, a);
                case "zoom":
                {
                    // the game's own "set zoom" command (the tutorial uses it): close-up captures of arrows
                    if (a.Length < 3) return Err("aud zoom <distance>");
                    var ez = Ecs.Create(em, Ecs.RW(Ecs.TiOf(typeof(Components.Commands.CameraSetZoomCommandData))));
                    Ecs.Set(em, ez, new Components.Commands.CameraSetZoomCommandData { zoom = TestApiExt.F(a[2]) });
                    float was = -1f;
                    try
                    {
                        var root = new Ecs.Query(Ecs.RO<Components.MainCameraRoot>()).Single(em);
                        if (root != Entity.Null) was = -Ecs.Get<LocalTransform>(em, Ecs.Get<Components.MainCameraRoot>(em, root).camera).Position.z;
                    }
                    catch (Exception) { }
                    return Ok(new JObject { ["zoom"] = a[2], ["was"] = Math.Round(was, 2) });
                }
            }
            return Menu(a);
        }

        internal static string Menu(string[] a)
        {
            if (a.Length == 0 || a[0] != "aud") return null;
            string op = a.Length > 1 ? a[1] : "counts";
            switch (op)
            {
                case "counts":
                {
                    string pre = a.Length > 2 ? a[2] : "";
                    var o = new JObject();
                    foreach (var kv in AudioSync.Counts) if (kv.Key.StartsWith(pre, StringComparison.Ordinal)) o[kv.Key] = kv.Value;
                    return Ok(new JObject { ["counts"] = o, ["role"] = Plugin.Role.ToString(), ["rec"] = _recOn });
                }
                case "reset":
                    AudioSync.Counts.Clear(); AudioSync.Recent.Clear();
                    return Ok(new JObject());
                case "recent":
                    return Ok(new JObject { ["recent"] = new JArray(AudioSync.Recent.Skip(Math.Max(0, AudioSync.Recent.Count - 60)).Cast<object>().ToArray()) });
                case "rec": return Rec(a);
                case "warns":
                {
                    if (a.Length > 2 && a[2] == "clear") Warns.Clear();
                    return Ok(new JObject { ["warns"] = new JArray(Warns.Cast<object>().ToArray()), ["failed"] = _recErr });
                }
                case "music":
                {
                    if (a.Length > 2) Audio.AudioManager.SetMusicStateStatic((Audio.MusicState)byte.Parse(a[2]));
                    int m = AudioSync.MusicNow();
                    return Ok(new JObject { ["music"] = m, ["name"] = ((Audio.MusicState)(byte)m).ToString(), ["host"] = AudioSync.HostMusic });
                }
                case "state": case "units": case "make": case "tag": case "trail": case "zoom": return Err("no game world");
            }
            return Err("aud counts|reset|recent|warns [clear]|state|rec on|units|make|tag|music|trail");
        }

        // ------------------------------------------------------------------ state
        private static Ecs.Query _playing, _moving, _construct, _entSrc, _potential;

        private static int CountOf(ref Ecs.Query q, EntityManager em, string type)
        {
            try
            {
                if (q == null)
                {
                    var t = typeof(PotentialAudioSource).Assembly.GetType(type);
                    if (t == null) return -1;
                    q = new Ecs.Query(Ecs.RO(Ecs.TiOf(t)));
                }
                return q.Count(em);
            }
            catch (Exception) { return -2; }
        }

        private static string State(World w, EntityManager em)
        {
            int m = AudioSync.MusicNow();
            var left = new JObject();
            foreach (var s in AudioSync.Specs) if (s.Ready) { int n = s.All.Count(em); if (n > 0) left[s.Key] = n; }
            return Ok(new JObject
            {
                ["role"] = Plugin.Role.ToString(),
                ["music"] = m, ["musicName"] = ((Audio.MusicState)(byte)m).ToString(),
                ["hostMusic"] = AudioSync.HostMusic, ["hostTag"] = AudioSync.HostTag, ["hostFight"] = AudioSync.HostFight,
                ["tag"] = AudioSync.TagCount(em), ["fights"] = AudioSync.FightCount(em),
                ["pending"] = AudioSync.PendingCount,
                ["playing"] = CountOf(ref _playing, em, "Components.RawComponents.PlayingAudioSource"),
                ["moving"] = CountOf(ref _moving, em, "Components.RawComponents.MovingAudioSource"),
                ["construct"] = CountOf(ref _construct, em, "Components.RawComponents.BuildingInConstructionSource"),
                ["entSrc"] = CountOf(ref _entSrc, em, "Components.RawComponents.EntityAudioSource"),
                ["potential"] = CountOf(ref _potential, em, "Components.RawComponents.PotentialAudioSource"),
                ["left"] = left,
                ["clock"] = Math.Round(Snapshot.Now(em), 2),
                ["features"] = (Features.On("audiosync") ? "audiosync " : "") + (Features.On("notesync") ? "notesync " : "") + (Features.On("musicsync") ? "musicsync" : ""),
            });
        }

        // ------------------------------------------------------------------ units
        private static Ecs.Query _unitQ, _enemyQ;

        private static string Units(EntityManager em, string[] a)
        {
            int n = a.Length > 2 && int.TryParse(a[2], out int v) ? v : 6;
            bool enemy = a.Contains("enemy");
            var pot = Ecs.RO(Ecs.TiOf(typeof(PotentialAudioSource)));
            var ub = Ecs.RO(Ecs.TiOf(typeof(Components.UnitBase)));
            var lt = Ecs.RO(Ecs.Ti<LocalTransform>());
            var en = Ecs.TiOf(typeof(Components.Enemy));
            var dead = Ecs.TiOf(typeof(Components.RawComponents.Dead));
            _unitQ ??= new Ecs.Query(pot, ub, lt, Ecs.Excl(en), Ecs.Excl(dead));
            _enemyQ ??= new Ecs.Query(pot, ub, lt, Ecs.RO(en), Ecs.Excl(dead));
            var q = enemy ? _enemyQ : _unitQ;
            var arr = new JArray();
            var ents = q.Entities(em);
            var obj = Ecs.Ti<Door407.DOTS.Core.Runtime.Components.ObjectId>();
            foreach (var e in ents)
            {
                if (arr.Count >= n) break;
                var p = Ecs.Get<LocalTransform>(em, e).Position;
                int oid = Ecs.Has(em, e, obj) ? Ecs.Get<Door407.DOTS.Core.Runtime.Components.ObjectId>(em, e).value : -1;
                arr.Add(new JObject { ["id"] = Commands.ToWire(e), ["obj"] = oid, ["x"] = Math.Round(p.x, 1), ["z"] = Math.Round(p.z, 1) });
            }
            return Ok(new JObject { ["total"] = ents.Length, ["units"] = arr });
        }

        // ------------------------------------------------------------------ make
        private static bool TryEntity(EntityManager em, string wire, out Entity e)
        {
            e = Entity.Null;
            var p = wire.Split(':');
            if (p.Length != 2 || !int.TryParse(p[0], out int idx) || !int.TryParse(p[1], out int ver)) return false;
            e = new Entity { Index = idx, Version = ver };
            return Safe.Alive(em, e);
        }

        private static int SubOf(AudioSync.Spec s, string txt)
        {
            if (int.TryParse(txt, out int n)) return n;
            if (s.SubEnum != null) return Convert.ToInt32(Enum.Parse(s.SubEnum, txt, true));
            throw new Exception("sub type " + txt + " unknown for " + s.Key);
        }

        private static string Make(EntityManager em, string[] a)
        {
            if (a.Length < 3) return Err("aud make <key> <sub> [id | x z]");
            var s = AudioSync.ByKey(a[2]);
            if (s == null) return Err("unknown key " + a[2]);
            var ti = Ecs.TiOf(s.T);
            int size = Ecs.Size(ti);
            var b = new byte[size];
            string subTxt = a.Length > 3 ? a[3] : "0";
            float x = 0f, z = 0f;
            if (s.Key == "under")
            {
                if (a.Length < 6) return Err("aud make under <unit|B|BC|T|W> <x> <z>");
                x = TestApiExt.F(a[4]); z = TestApiExt.F(a[5]);
                var m = new UnderAttackEventMessage { WorldPos = new float2(x, z), IsBuilding = subTxt.Contains('B'), IsCivilian = subTxt.Contains('C'), IsTownhall = subTxt.Contains('T'), IsWall = subTxt.Contains('W') };
                var eu = Ecs.Create(em, Ecs.RW(ti));
                Ecs.SetRaw(em, eu, ti, &m, sizeof(UnderAttackEventMessage));
                return Ok(new JObject { ["made"] = AudioSync.KeyOf(s, AudioSync.Bytes(em, eu, Prepared(s, ti, size))) });
            }
            if (s.Key == "dlg")
            {
                string dn = subTxt.TrimEnd('+', '-');
                b[0] = int.TryParse(dn, out int dv) ? (byte)dv : (byte)Convert.ToInt32(Enum.Parse(typeof(Utility.EnumsStorage.PredefinedCustomDialogueMessageType), dn, true));
                if (size > 4) b[4] = (byte)(subTxt.EndsWith("-") ? 0 : 1);
            }
            else if (s.SubOff >= 0 && size > s.SubOff)
            {
                int sub = SubOf(s, subTxt);
                b[s.SubOff] = (byte)sub;
                // enums wider than a byte (the warning type is an int)
                if (s.SubEnum != null && Enum.GetUnderlyingType(s.SubEnum) == typeof(int) && size >= s.SubOff + 4)
                { b[s.SubOff + 1] = (byte)(sub >> 8); b[s.SubOff + 2] = (byte)(sub >> 16); b[s.SubOff + 3] = (byte)(sub >> 24); }
            }
            Entity target;
            if (s.K == AudioSync.Kind.Shot)
            {
                if (a.Length < 6) return Err("aud make shot <type> <x> <z> [parameter]");
                x = TestApiExt.F(a[4]); z = TestApiExt.F(a[5]);
                var t = new OneShotEventTask { type = (Audio.MapOneShotEventType)(byte)SubOf(s, subTxt), parameter = a.Length > 6 ? TestApiExt.F(a[6]) : 0f, translation = new float3(x, 0f, z) };
                target = Ecs.Create(em, Ecs.RW(ti));
                Ecs.Set(em, target, t);
                return Ok(new JObject { ["made"] = s.Key + "/" + t.type });
            }
            if (s.K == AudioSync.Kind.Own) target = Ecs.Create(em, Ecs.RW(ti));
            else
            {
                if (a.Length < 5 || !TryEntity(em, a[4], out target)) return Err("aud make " + s.Key + " <sub> <unit id>: unit not found");
                if (!Ecs.Has(em, target, ti)) Ecs.Add(em, target, ti);
            }
            if (size > 0) fixed (byte* p = b) Ecs.SetRaw(em, target, ti, p, size);
            return Ok(new JObject { ["made"] = AudioSync.KeyOf(s, b), ["on"] = Commands.ToWire(target) });
        }

        private static AudioSync.Spec Prepared(AudioSync.Spec s, TypeIndex ti, int size) { if (!s.Ready) { s.Ti = ti; s.Size = size; } return s; }

        // ------------------------------------------------------------------ wave music tag
        private static Entity _tag;

        private static string Tag(EntityManager em, string[] a)
        {
            string v = a.Length > 2 ? a[2] : "";
            var ti = Ecs.TiOf(typeof(Components.ActiveWaveSwitchMusic));
            if (v == "on") { if (_tag == Entity.Null || !Ecs.Exists(em, _tag)) _tag = Ecs.Create(em, Ecs.RW(ti)); }
            else if (v == "off") { if (_tag != Entity.Null && Ecs.Exists(em, _tag)) Ecs.Destroy(em, _tag); _tag = Entity.Null; }
            return Ok(new JObject { ["tag"] = AudioSync.TagCount(em), ["music"] = AudioSync.MusicNow() });
        }

        // ------------------------------------------------------------------ recorder (what this copy really started)
        private static bool _recOn; private static string _recErr = "";
        private static HarmonyLib.Harmony _h;

        private static string Rec(string[] a)
        {
            if (a.Length > 2 && a[2] == "on" && !_recOn)
            {
                if (!Plugin.TestRec) return Err("recorder needs DINAO_COOP_TESTREC=1");
                _h ??= new HarmonyLib.Harmony(Plugin.Guid + ".audiotest");
                int ok = 0;
                ok += Patch(typeof(FMODUnity.RuntimeManager), "CreateInstance", new[] { typeof(string) }, nameof(OnEvent));
                ok += Patch(typeof(Audio.AudioManager), "PlayActionSound", null, nameof(OnAction));
                ok += Patch(typeof(Audio.AudioManager), "TryPlayNotification", null, nameof(OnNotif));
                ok += Patch(typeof(Audio.AudioManager), "SetMusicState", null, nameof(OnMusic));
                ok += Patch(typeof(Audio.AudioManager), "SetBattleMusicState", null, nameof(OnBattle));
                ok += Patch(typeof(UI.New.UIViewManager), "AddAlertIndicator", null, nameof(OnAlert));
                ok += Patch(typeof(UI.New.UIViewManager), "ShowDisasterWarning", null, nameof(OnDisaster));
                _recOn = true;
                Plugin.Write($"test api: audio recorder on, {ok} patches{(_recErr.Length > 0 ? ", failed:" + _recErr : "")}");
            }
            return Ok(new JObject { ["rec"] = _recOn, ["failed"] = _recErr });
        }

        private static int Patch(Type t, string name, Type[] args, string post)
        {
            try
            {
                var m = args != null ? HarmonyLib.AccessTools.Method(t, name, args) : HarmonyLib.AccessTools.Method(t, name);
                if (m == null) { _recErr += " " + name + "(not found)"; return 0; }
                _h.Patch(m, postfix: new HarmonyLib.HarmonyMethod(HarmonyLib.AccessTools.Method(typeof(TestApiAudio), post)));
                return 1;
            }
            catch (Exception ex) { _recErr += " " + name + "(" + ex.GetBaseException().Message + ")"; return 0; }
        }

        private static void OnEvent(string __0) { try { AudioSync.Count("played/" + (__0 ?? "?")); } catch (Exception) { } }
        private static void OnAction(Audio.ActionAudioEventType __0) { try { AudioSync.Count("call/act/" + __0); } catch (Exception) { } }
        private static void OnNotif(Audio.NotificationAudioEventType __0) { try { AudioSync.Count("call/notif/" + __0); } catch (Exception) { } }
        private static void OnMusic(Audio.MusicState __0) { try { AudioSync.Count("call/music/" + __0); } catch (Exception) { } }
        private static void OnBattle(bool __0) { try { if (__0) AudioSync.Count("call/battle/fight"); } catch (Exception) { } }
        // ShowWarningMessage(string, bool, float?) must not be patched: the interop trampoline dies on the nullable
        // float (access violation, run before1). The warning list's own state is read instead, once a frame.
        private static int _warnAt = -1; private static IntPtr _warnMgr;
        internal static void WarnTick()
        {
            if (!_recOn) return;
            try
            {
                var ui = UI.New.UIViewManager._instance; if (ui == null) return;
                var mgr = ui._warningsManager; if (mgr == null) return;
                var list = mgr._messagesList; if (list == null) return;
                int n = list.Count, cur = mgr._currentMessage;
                if (_warnMgr != mgr.Pointer) { _warnMgr = mgr.Pointer; _warnAt = cur; return; }
                if (cur == _warnAt || n == 0) return;
                int made = cur > _warnAt ? cur - _warnAt : (n - Math.Min(_warnAt, n)) + cur;
                for (int i = made; i >= 1; i--)
                {
                    int idx = ((cur - i) % n + n) % n;
                    var c = list[idx]; string text = c != null && c._text != null ? c._text.text ?? "" : "";
                    AudioSync.Count("shown/warn"); LastWarn = text; Warns.Add(text); if (Warns.Count > 40) Warns.RemoveAt(0);
                }
                _warnAt = cur;
            }
            catch (Exception ex) { if (_recErr.IndexOf("warntick", StringComparison.Ordinal) < 0) _recErr += " warntick(" + ex.GetBaseException().Message + ")"; }
        }
        private static void OnAlert() { try { AudioSync.Count("shown/alert"); } catch (Exception) { } }
        private static void OnDisaster() { try { AudioSync.Count("shown/disaster"); } catch (Exception) { } }
        internal static string LastWarn = "";
        internal static readonly List<string> Warns = new List<string>();

        // ------------------------------------------------------------------ arrow trail
        internal static bool TrailOn;
        private sealed class Arrow { public ulong Raw; public int First, Frames; public ProjectileFlyData Fly0, Fly; public float3 Pos0, Pos; public float Clock0, Shader0; public bool Prefab; public int Blob; }
        private static readonly Dictionary<ulong, Arrow> Arrows = new Dictionary<ulong, Arrow>();
        private static readonly List<Arrow> ArrowList = new List<Arrow>();
        private static Ecs.Query _flyQ;
        private static int _shaderTime = -1;

        /// <summary>Each frame while "aud trail on" (called from AudioSync before the audio bridge).</summary>
        internal static void TrailTick(EntityManager em)
        {
            if (!TrailOn) return;
            _flyQ ??= new Ecs.Query(Ecs.RO(Ecs.Ti<ProjectileFlyData>()), Ecs.RO(Ecs.Ti<LocalTransform>()));
            if (_flyQ.Count(em) == 0) return;
            if (_shaderTime < 0) _shaderTime = UnityEngine.Shader.PropertyToID("_TimeSinceSessionStarted");
            float clock = Snapshot.Now(em), sh = UnityEngine.Shader.GetGlobalFloat(_shaderTime);
            foreach (var e in _flyQ.Entities(em))
            {
                var fly = Ecs.Get<ProjectileFlyData>(em, e);
                var pos = Ecs.Get<LocalTransform>(em, e).Position;
                if (!Arrows.TryGetValue(e.m_RawData, out var ar))
                {
                    if (ArrowList.Count >= 60) continue;
                    ar = new Arrow { Raw = e.m_RawData, First = UnityEngine.Time.frameCount, Fly0 = fly, Pos0 = pos, Clock0 = clock, Shader0 = sh };
                    try
                    {
                        ar.Prefab = Il2CppSystems.GameStateSystems.GameState.PrefabsMap.TryGetValue(fly.sourceObjectId, out var prefab);
                        if (ar.Prefab) ar.Blob = Ecs.Has(em, prefab, Ecs.TiOf(typeof(Components.ProjectileDataBase))) ? 1 : 0;
                    }
                    catch (Exception) { ar.Blob = -1; }
                    Arrows[e.m_RawData] = ar; ArrowList.Add(ar);
                }
                ar.Frames++; ar.Fly = fly; ar.Pos = pos;
            }
        }

        private static JArray V(float3 v) => new JArray(Math.Round(v.x, 2), Math.Round(v.y, 2), Math.Round(v.z, 2));

        private static string Trail(World w, EntityManager em, string[] a)
        {
            string v = a.Length > 2 ? a[2] : "get";
            if (v == "on") { TrailOn = true; Arrows.Clear(); ArrowList.Clear(); }
            else if (v == "off") TrailOn = false;
            var arr = new JArray();
            foreach (var ar in ArrowList)
                arr.Add(new JObject
                {
                    ["frames"] = ar.Frames, ["obj"] = ar.Fly0.sourceObjectId.value, ["weapon"] = (int)ar.Fly0.weaponType,
                    ["spawnT"] = Math.Round(ar.Fly0.spawnTime, 3), ["clock0"] = Math.Round(ar.Clock0, 3), ["shader0"] = Math.Round(ar.Shader0, 3),
                    ["g"] = Math.Round(ar.Fly0.gravity, 2), ["v0"] = V(ar.Fly0.velocity), ["v1"] = V(ar.Fly.velocity),
                    ["sp"] = V(ar.Fly0.spawnPosition), ["p0"] = V(ar.Pos0), ["p1"] = V(ar.Pos), ["prefab"] = ar.Prefab, ["blob"] = ar.Blob,
                });
            string sysState = "?";
            try
            {
                var sys = w.GetExistingSystemManaged(Il2CppInterop.Runtime.Il2CppType.Of<Il2CppSystems.DrawSystems.TrailsDrawSystem>());
                sysState = sys == null ? "none" : sys.Enabled ? "enabled" : "disabled";
            }
            catch (Exception ex) { sysState = "error " + ex.GetBaseException().Message; }
            if (_shaderTime < 0) _shaderTime = UnityEngine.Shader.PropertyToID("_TimeSinceSessionStarted");
            return Ok(new JObject
            {
                ["on"] = TrailOn, ["system"] = sysState, ["fixed"] = ArrowTrail.Fixed, ["fixFrames"] = ArrowTrail.Frames, ["now"] = _flyQ != null ? _flyQ.Count(em) : -1,
                ["clock"] = Math.Round(Snapshot.Now(em), 3), ["shader"] = Math.Round(UnityEngine.Shader.GetGlobalFloat(_shaderTime), 3),
                ["arrows"] = arr,
            });
        }
    }
}
