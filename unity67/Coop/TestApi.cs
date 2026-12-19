using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using DinaoCoop.Json;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using ObjectId = Door407.DOTS.Core.Runtime.Components.ObjectId;

namespace DinaoCoop
{
    /// <summary>
    /// 0.4.0 test driver commands that need ECS access (the IL2CPP probe has none of its own). The probe (DinaoProbe67,
    /// test copies only) forwards unknown commands here; they are answered from a Driver slot in the game world, so
    /// the caller waits up to a frame. Same answers as the old Mono probe (census, censusat, history, economy, cmd,
    /// timecmd), so the 0.3.x bot checks (sync_check.py) work unchanged. Nothing here runs unless a probe asks.
    /// </summary>
    public static unsafe class TestApi
    {
        private static readonly ConcurrentQueue<(string line, Action<string> reply)> Pending = new();
        private static readonly ConcurrentQueue<(string type, float? param, float2? pos, ulong target)> InitCmds = new();
        private static readonly ConcurrentQueue<(int type, int param)> Acts = new();

        /// <summary>Called by the probe on the main thread. The reply comes from a Driver slot (or at once on error).</summary>
        public static void Submit(string line, Action<string> reply)
        {
            // M35 (REVIEW-0.4.1 #3): nothing is accepted without DINAO_COOP_TESTMODE=1 (a player build has no test entry point)
            if (!Plugin.TestMode) { try { reply?.Invoke(Err("test mode off (DINAO_COOP_TESTMODE!=1)")); } catch (Exception) { } return; }
            if (Runner.GameWorld == IntPtr.Zero || UnityEngine.SceneManagement.SceneManager.GetActiveScene().name != "GameWorld")
            {
                // 0.4.1: extension commands that also answer without a game world (main menu: co-op page, notices)
                string m = null;
                ScreenScan.On = true;
                try { var parts = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries); m = parts.Length > 0 && parts[0] == "vin" ? Vin(parts) : TestApiExt.Menu(parts); }
                catch (Exception ex) { m = Err((ex.InnerException ?? ex).Message); }
                reply(m ?? Err("no game world")); return;
            }
            Pending.Enqueue((line, reply));
        }

        /// <summary>True once the test handlers are registered (only with DINAO_COOP_TESTMODE=1).</summary>
        internal static bool Registered;

        internal static void Register()
        {
            if (!Plugin.TestMode || Registered) return; // M35: no test slots, no BeforeInput hook in a player build
            Registered = true;
            Driver.On(Slot.InitFirst, 900, "TestApi.Init", w => { if (Mine(w)) MakeInitCmds(w.EntityManager); });
            Driver.On(Slot.SimLast, 900, "TestApi", w => { if (Mine(w)) Tick(w); });
            Driver.BeforeInput = h =>
            {
                if (Acts.IsEmpty || h.World == null || !Mine(h.World)) return;
                var c = Il2CppSystems.GameStateSystems.UIInputHandler.PlayerActionContainer;
                while (Acts.TryDequeue(out var x))
                {
                    c.Add((Il2CppSystems.InputSystems.PlayerActionGroups.PlayerActionType)x.type, x.param);
                    Plugin.Write($"test: player action {(Il2CppSystems.InputSystems.PlayerActionGroups.PlayerActionType)x.type} {x.param} added before input");
                }
            };
        }

        private static bool Mine(World w) => w != null && w.Pointer == Runner.GameWorld && Runner.GameWorld != IntPtr.Zero;

        private static string Err(string e) => new JObject { ["ok"] = false, ["error"] = e }.ToString(Formatting.None);

        // ------------------------------------------------------------------ types
        private static bool _types;
        private static TypeIndex _lt, _obj, _hp, _dead, _deadIn, _deadDone, _fly, _stuck, _enemy, _enemyCit, _cit, _animal, _mover, _undead, _zombie;
        private static bool _hasUndead, _hasZombie;
        private static Ecs.Query _census, _flyQ, _stuckQ;

        private static void Types()
        {
            if (_types) return;
            _lt = Ecs.Ti<LocalTransform>(); _obj = Ecs.Ti<ObjectId>(); _hp = Ecs.Ti<Components.Health>();
            _dead = Ecs.Ti("Components.RawComponents.Dead"); _deadIn = Ecs.Ti("Components.RawComponents.DeadInProgress");
            _deadDone = Ecs.Ti("Components.RawComponents.DeadProcessed");
            _fly = Ecs.Ti("Components.RawComponents.ProjectileFlyData"); _stuck = Ecs.Ti("Components.RawComponents.ProjectileStuckData");
            _enemy = Ecs.Ti("Components.Enemy"); _enemyCit = Ecs.Ti("Components.EnemyCitizen"); _cit = Ecs.Ti("Components.Citizen");
            _animal = Ecs.Ti("Components.AnimalBase"); _mover = Ecs.Ti("Components.RawComponents.MoveHeading");
            // 0.4.0: the undead faction (free main-game content) as its own categories, so a guest that shows them as citizens fails the check
            _hasUndead = Ecs.TryTi("Components.UndeadCitizen", out _undead); _hasZombie = Ecs.TryTi("Components.RawComponents.Zombie", out _zombie);
            if (!_hasUndead || !_hasZombie) Plugin.Write($"census: undead types missing (UndeadCitizen {_hasUndead}, Zombie {_hasZombie})");
            _census = new Ecs.Query(Ecs.RO(_lt), Ecs.RO(_obj));
            _flyQ = new Ecs.Query(Ecs.RO(_fly));
            _stuckQ = new Ecs.Query(Ecs.RO(_stuck));
            _types = true;
        }

        /// <summary>Same categories as the old probe: projectiles and statics (buildings, trees, resources) are null.</summary>
        private static string Category(EntityManager em, Entity e)
        {
            if (Ecs.Has(em, e, _fly) || Ecs.Has(em, e, _stuck)) return null;
            bool dead = Ecs.Has(em, e, _dead) || Ecs.Has(em, e, _deadIn) || Ecs.Has(em, e, _deadDone);
            return dead ? "dead"
                : _hasZombie && Ecs.Has(em, e, _zombie) ? "zombie"
                : _hasUndead && Ecs.Has(em, e, _undead) ? "undead"
                : Ecs.Has(em, e, _enemy) ? "enemy"
                : Ecs.Has(em, e, _enemyCit) ? "enemyCitizen"
                : Ecs.Has(em, e, _cit) ? "citizen"
                : Ecs.Has(em, e, _animal) ? "animal"
                : Ecs.Has(em, e, _mover) ? "otherMover" : null;
        }

        private struct Rec { public float X, Z, Hp; public int Obj; public string Cat; public bool Mover; }

        private static Dictionary<ulong, Rec> Read(EntityManager em, out Dictionary<ulong, Entity> ents)
        {
            Types();
            var map = new Dictionary<ulong, Rec>();
            ents = new Dictionary<ulong, Entity>();
            foreach (var e in _census.Entities(em))
            {
                string cat = Category(em, e);
                if (cat == null) continue;
                var p = ((LocalTransform*)Ecs.PtrRO(em, e, _lt))->Position;
                float hp = Ecs.Has(em, e, _hp) ? ((Components.Health*)Ecs.PtrRO(em, e, _hp))->currentHealth : -1f;
                map[e.m_RawData] = new Rec { X = p.x, Z = p.z, Hp = hp, Obj = ((ObjectId*)Ecs.PtrRO(em, e, _obj))->value, Cat = cat, Mover = Ecs.Has(em, e, _mover) };
                ents[e.m_RawData] = e;
            }
            return map;
        }

        // ------------------------------------------------------------------ host history (censusat)
        private static bool _historyOn;
        private static readonly List<(float t, Dictionary<ulong, Rec> map)> Frames = new();

        private static void Record(EntityManager em)
        {
            if (!_historyOn) return;
            float t = Snapshot.Now(em);
            if (Frames.Count > 0 && Frames[Frames.Count - 1].t == t) return; // paused: nothing new
            Frames.Add((t, Read(em, out _)));
            while (Frames.Count > 2 && Frames[Frames.Count - 1].t - Frames[0].t > 2.5f) Frames.RemoveAt(0);
        }

        // ------------------------------------------------------------------ per frame
        private static void Tick(World w)
        {
            var em = w.EntityManager;
            try { Record(em); }
            catch (Exception ex) { Guard.Report("TestApi.Record", ex); _historyOn = false; }
            if (!Pending.IsEmpty) ScreenScan.On = true;   // a test bot is talking to this copy: start watching the screen
            while (Pending.TryDequeue(out var item))
            {
                string r;
                try { r = Handle(w, em, item.line); }
                catch (Exception ex) { r = Err((ex.InnerException ?? ex).ToString()); }
                item.reply(r);
            }
        }

        private static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);

        /// <summary>"vin ...": the mod's virtual input (also in the main menu, 0.4.1: co-op page Esc test).</summary>
        internal static string Vin(string[] a)
        {
            // virtual input for the mod's readers: "vin on|off", "vin mouse x y", "vin down|up 0|1|2", "vin key down|up LeftAlt"
            switch (a.Length > 1 ? a[1] : "")
            {
                case "on": Inp.Virtual = true; Inp.VPos = new UnityEngine.Vector3(UnityEngine.Screen.width / 2f, UnityEngine.Screen.height / 2f, 0); break;
                case "off": Inp.Virtual = false; Array.Clear(Inp.VBtn, 0, 3); Inp.VKeys.Clear(); break;
                case "mouse": Inp.VPos = new UnityEngine.Vector3(F(a[2]), F(a[3]), 0); break;
                case "down": Inp.VBtn[int.Parse(a[2])] = true; break;
                case "up": Inp.VBtn[int.Parse(a[2])] = false; break;
                case "key": { var k = (UnityEngine.KeyCode)Enum.Parse(typeof(UnityEngine.KeyCode), a[3]); if (a[2] == "down") Inp.VKeys.Add(k); else Inp.VKeys.Remove(k); break; }
            }
            var cm = UnityEngine.Camera.main; var cp = cm == null ? UnityEngine.Vector3.zero : cm.transform.position;
            return new JObject { ["ok"] = true, ["on"] = Inp.Virtual, ["x"] = Inp.VPos.x, ["y"] = Inp.VPos.y, ["cx"] = cp.x, ["cy"] = cp.y, ["cz"] = cp.z, ["drag"] = CameraDragPatch.Frames }.ToString(Formatting.None);
        }

        private static string Handle(World w, EntityManager em, string line)
        {
            var a = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            switch (a[0])
            {
                case "boss":
                {
                    // the boss health bar (BossHp, UI): shown, name, value/max, HP text
                    var arr = new JArray();
                    foreach (var o in UnityEngine.Object.FindObjectsOfType<BossHp>(true))
                    {
                        if (o == null) continue;
                        var j = new JObject { ["shown"] = o.gameObject.activeInHierarchy };
                        try { if (o._slider != null) { j["value"] = o._slider.value; j["max"] = o._slider.maxValue; } } catch { }
                        try { j["name"] = o._nameText != null ? o._nameText.text : ""; j["hp"] = o._HPtext != null ? o._HPtext.text : ""; } catch { }
                        arr.Add(j);
                    }
                    return new JObject { ["ok"] = true, ["bars"] = arr, ["calls"] = $"show {BossBarSync.ShowCalls} hp {BossBarSync.HpCalls} hide {BossBarSync.HideCalls}", ["last"] = BossBarSync.LastShow }.ToString(Formatting.None);
                }
                case "census": return Census(em);
                case "censusat": return CensusAt(F(a[1]));
                case "history":
                    _historyOn = a.Length > 1 && a[1] == "on";
                    if (!_historyOn) Frames.Clear();
                    return new JObject { ["ok"] = true, ["frames"] = Frames.Count }.ToString(Formatting.None);
                case "economy": return Economy(em);
                case "timecmd":
                    InitCmds.Enqueue(("Components.Commands.TimeControlCommand", F(a[1]), null, 0));
                    return new JObject { ["ok"] = true }.ToString(Formatting.None);
                case "cmd": return Cmd(a);
                case "find": return Find(em, a);
                case "comps": { var e = Ent(a[1]); if (!Ecs.Exists(em, e)) return Err("no entity " + a[1]); return Ok("comps", string.Join(" ", Ecs.Types(em, e).Select(t => Short(Ecs.Name(t))))); }
                case "teleport":
                {
                    // "teleport <ent> x z": host tests, put a unit somewhere else (boss bar test: bring the boss to the player's town)
                    var e = Ent(a[1]);
                    if (!Ecs.Exists(em, e) || !Ecs.Has(em, e, Ecs.Ti<LocalTransform>())) return Err("no position " + a[1]);
                    var lt = Ecs.Get<LocalTransform>(em, e); lt.Position = new float3(F(a[2]), lt.Position.y, F(a[3]));
                    Ecs.SetRaw(em, e, Ecs.Ti<LocalTransform>(), &lt, sizeof(LocalTransform));
                    Plugin.Write($"test api: teleport {a[1]} to {a[2]} {a[3]}");
                    return Ok("pos", lt.Position.ToString());
                }
                case "pos": { var e = Ent(a[1]); if (!Ecs.Exists(em, e) || !Ecs.Has(em, e, Ecs.Ti<LocalTransform>())) return Err("no position " + a[1]); var p = Ecs.Get<LocalTransform>(em, e).Position; return new JObject { ["ok"] = true, ["x"] = p.x, ["y"] = p.y, ["z"] = p.z }.ToString(Formatting.None); }
                case "trainer":
                {
                    // "trainer <ent>": UnitTrainer.Type (blob value) of a building + the enum names (diagnose "Non type of Unit trainer")
                    var e = Ent(a[1]); var ti = Resolve("Components.UnitTrainer");
                    if (!Ecs.Exists(em, e) || !Ecs.Has(em, e, ti)) return Err(a[1] + " has no UnitTrainer");
                    // AutoLayout interop struct: Type (BlobAssetReference = one pointer) at 0, FlagPoint (float2) at 8
                    byte* p = (byte*)Ecs.PtrRO(em, e, ti);
                    var fp = *(Unity.Mathematics.float2*)(p + 8);
                    var fm = Mirror.Field<Components.UnitTrainer, Unity.Mathematics.float2>(em, e, "FlagPoint");
                    long blob = *(long*)p;
                    int v = blob == 0 ? int.MinValue : *(int*)blob;
                    var et = typeof(Utility.EnumsStorage.UnitTrainerType);
                    var names = new JArray(); foreach (var n in Enum.GetNames(et)) names.Add(n + "=" + Convert.ToInt32(Enum.Parse(et, n)));
                    return new JObject { ["ok"] = true, ["blob"] = blob.ToString("X"), ["type"] = v, ["name"] = v == int.MinValue ? "null blob" : (Enum.GetName(et, v) ?? "?"), ["names"] = names, ["flagRaw"] = fp.x + "," + fp.y, ["flagMirror"] = fm.x + "," + fm.y }.ToString(Formatting.None);
                }
                case "get": return GetSet(em, a, false);
                case "set": return GetSet(em, a, true);
                case "tag":
                {
                    var e = Ent(a[1]); var ti = Resolve(a[3]);
                    if (!Ecs.Exists(em, e)) return Err("no entity " + a[1]);
                    if (a[2] == "+" && !Ecs.Has(em, e, ti)) Ecs.Add(em, e, ti);
                    else if (a[2] == "-" && Ecs.Has(em, e, ti)) Ecs.Remove(em, e, ti);
                    return new JObject { ["ok"] = true, ["has"] = Ecs.Has(em, e, ti) }.ToString(Formatting.None);
                }
                case "res": return Res(em, int.Parse(a[1]), a.Length > 2 ? a[2] : null);
                case "buildinfo":
                {
                    var sys = w.GetExistingSystemManaged(Il2CppInterop.Runtime.Il2CppType.Of<Il2CppSystems.ConstructionSystems.ConstructionSystem>())
                        ?.TryCast<Il2CppSystems.ConstructionSystems.ConstructionSystem>();
                    var ps = Il2CppSystems.InputSystems.PlayerInputSystem.PlayerInputState;
                    var o = new JObject { ["ok"] = true, ["ground"] = ps.groundPosition.ToString(), ["mouse"] = ps.mousePosition.ToString(), ["inside"] = ps.isInsidePlayableWorld,
                        ["notInFog"] = ps.notInFog, ["overGui"] = ps.isOverGui, ["cell"] = ps.cursorCellFlags.ToString(), ["override"] = Replay.GroundOverride?.ToString() ?? "off" };
                    var cam = UnityEngine.Camera.main;
                    if (cam != null)
                    {
                        // where the screen centre looks at on the ground plane y = 0
                        var tr = cam.transform; var f = tr.forward; var p0 = tr.position;
                        if (f.y < -0.01f) { float k = -p0.y / f.y; o["camground"] = (p0.x + f.x * k).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " " + (p0.z + f.z * k).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture); }
                    }
                    if (sys != null)
                    {
                        var ce = sys._constructionEntity;
                        o["obj"] = sys._buildingObjectId.value; o["local"] = sys._currentLocalPosition.ToString(); o["mode"] = sys._modeType.ToString();
                        o["allowed"] = sys._constructionIsAllowed.IsCreated ? sys._constructionIsAllowed.Value.ToString() : "?";
                        o["resources"] = sys._resourceEnough.IsCreated ? sys._resourceEnough.Value.ToString() : "?";
                        o["preview"] = ce.m_RawData != 0 && Ecs.Exists(em, ce) && Ecs.Has(em, ce, Ecs.Ti<LocalTransform>()) ? Ecs.Get<LocalTransform>(em, ce).Position.ToString() : "none";
                    }
                    return o.ToString(Formatting.None);
                }
                case "spawn":
                {
                    // host tests: put a prefab (object id) into the world, as the 0.3.x probe's "spawn" did (obelisk for spell tests)
                    var id = new Door407.DOTS.Core.Runtime.Components.ObjectId { value = int.Parse(a[1]) };
                    if (!Il2CppSystems.GameStateSystems.GameState.PrefabsMap.TryGetValue(id, out var prefab)) return Err("no prefab for object " + a[1]);
                    var e = Ecs.Instantiate(em, prefab);
                    if (Ecs.Has(em, e, Ecs.Ti<LocalTransform>()))
                    {
                        var lt = Ecs.Get<LocalTransform>(em, e); lt.Position = new float3(F(a[2]), 0f, F(a[3]));
                        Ecs.SetRaw(em, e, Ecs.Ti<LocalTransform>(), &lt, sizeof(LocalTransform));
                    }
                    // the obelisk level is cached in CommonState; recompute it after a test spawn (ANALYSE-125-heal)
                    if (id.value == 99)
                        Il2CppSystems.GameStateSystems.GameStateUpdateTasksUtility.UpdateGameState(em, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Buildings);
                    Plugin.Write($"test api: spawn object {a[1]} at {a[2]} {a[3]} as {e.Index}:{e.Version}");
                    return Ok("id", $"{e.Index}:{e.Version}");
                }
                case "fortify":
                {
                    // "fortify v": own buildings (BuildingBase, not Enemy) get currentHealth v, so a bot wave test does not
                    // lose the map to the first wave (the 0.3.x probe's fortify; 6.7: max health is in a blob, not touched)
                    float v = F(a[1]); int n = 0;
                    var q = new Ecs.Query(Ecs.RO(Ecs.Ti("Components.BuildingBase")), Ecs.RW<Components.Health>());
                    foreach (var e in q.Entities(em))
                    {
                        if (Ecs.Has(em, e, _enemy)) continue;
                        var h = Ecs.Get<Components.Health>(em, e); h.currentHealth = v;
                        Ecs.SetRaw(em, e, Ecs.Ti<Components.Health>(), &h, sizeof(Components.Health)); n++;
                    }
                    return Ok("n", n.ToString());
                }
                case "wavetable": case "waveset":
                {
                    // waves of the mission: "id:nextSpawnTime/spawnsCount ..."; "waveset i t count" brings wave i forward (host)
                    var cfg = Il2CppSystems.GameStateSystems.GameState.WavesConfig;
                    if (!cfg.IsCreated || !cfg.waves.IsCreated) return new JObject { ["ok"] = true, ["n"] = 0, ["list"] = "" }.ToString(Formatting.None);
                    var arr = cfg.waves;
                    if (a[0] == "waveset") { int i = int.Parse(a[1]); if (!TowerSync.WriteWave(i, F(a[2]), int.Parse(a[3]))) return Err("raw wave write failed (see log)"); } // waves3: arr[i] = v corrupts the entry
                    var sb = new System.Text.StringBuilder();
                    foreach (var x in arr) sb.Append($"{x.waveId}:{x.waveDynamicData.nextSpawnTime.ToString("F1", CultureInfo.InvariantCulture)}/{x.waveDynamicData.spawnsCount} ");
                    int act = Il2CppSystems.GameStateSystems.GameState.ActiveWavesId?.Count ?? -1;
                    return new JObject { ["ok"] = true, ["n"] = arr.Length, ["list"] = sb.ToString(), ["active"] = act, ["t"] = Ecs.WorldTime(w).ElapsedTime }.ToString(Formatting.None);
                }
                case "camjump": CameraDragPatch.JumpTo(w, new float2(F(a[1]), F(a[2]))); return Ok("camjump", a[1] + " " + a[2]);
                case "joincam": JoinCamera.Arm(); return Ok("joincam", "armed");
                case "spellstate":
                {
                    // why a spell does not select: the game's spell state and the obelisk level this side sees
                    var cs = Il2CppSystems.GameStateSystems.GameState.CommonState;
                    int single = -1;
                    try { var q = new Ecs.Query(Ecs.RO<Components.SingletonComponents.SpellCastSingleton>()); var se = q.Single(em); if (se.m_RawData != 0) single = (int)Ecs.Get<Components.SingletonComponents.SpellCastSingleton>(em, se).spellType; } catch (Exception ex) { Plugin.Write("spellstate: " + ex.Message); }
                    var ps = Il2CppSystems.InputSystems.PlayerInputSystem.PlayerInputState;
                    return new JObject { ["ok"] = true, ["active"] = (int)cs.activeSpellType, ["single"] = single, ["obeliskLevel"] = cs.obeliskLevel,
                        ["townHallLevel"] = cs.townHallLevel, ["rayInCast"] = cs.deathRayInCast, ["overGui"] = ps.isOverGui }.ToString(Formatting.None);
                }
                case "uistate":
                {
                    // why a ping/click is refused: the game's UI flags (PartnerView.WindowOpen) and the cursor flags
                    var ui = Il2CppSystems.GameStateSystems.GameState.UIState;
                    var ps = Il2CppSystems.InputSystems.PlayerInputSystem.PlayerInputState;
                    return new JObject { ["ok"] = true, ["research"] = ui.researchWindowOpened, ["market"] = ui.marketWindowOpened, ["stats"] = ui.statisticPanelOpened,
                        ["mainMenu"] = ui.mainMenuOpened, ["winLose"] = ui.winLosePanelOpened, ["mission"] = ui.missionPanelOpened, ["confirm"] = ui.confirmOpened,
                        ["photo"] = ui.photoModActive, ["cutscene"] = ui.cutsceneIsPlaying, ["windowOpen"] = PartnerView.WindowOpen(),
                        ["overGui"] = ps.isOverGui, ["overMinimap"] = ps.isOverMinimap, ["ground"] = ps.groundPosition.ToString(), ["pingOn"] = Features.On("ping"),
                        ["pingBlocks"] = PingView.Blocks }.ToString(Formatting.None);
                }
                case "vin": return Vin(a);
                case "feature":
                {
                    // test only: "feature <name> on|off" (mutation checks), answer = the off list
                    if (a.Length > 2) Features.Set(a[1], a[2] == "on");
                    return new JObject { ["ok"] = true, ["off"] = Features.OffList }.ToString(Formatting.None);
                }
                case "screenclick":
                {
                    // test only: "screenclick [x y]" = a player's left click on the screen point (default: screen
                    // centre) through the UI event system: raycast like the real mouse, then the top hit's click
                    // handler (Button / Selectable in the parents). Proves what a real click on that point does.
                    var es = UnityEngine.EventSystems.EventSystem.current;
                    if (es == null) return "{\"ok\":false,\"error\":\"no EventSystem\"}";
                    float sx = a.Length > 2 ? F(a[1]) : UnityEngine.Screen.width / 2f, sy = a.Length > 2 ? F(a[2]) : UnityEngine.Screen.height / 2f;
                    var ev = new UnityEngine.EventSystems.PointerEventData(es) { button = UnityEngine.EventSystems.PointerEventData.InputButton.Left, position = new UnityEngine.Vector2(sx, sy) };
                    var hits = new Il2CppSystem.Collections.Generic.List<UnityEngine.EventSystems.RaycastResult>();
                    es.RaycastAll(ev, hits);
                    var names = new JArray(); string via = "none";
                    for (int i = 0; i < hits.Count && i < 8; i++) { var g = hits[i].gameObject; names.Add(g == null ? "null" : g.name); }
                    if (hits.Count > 0 && hits[0].gameObject != null)
                    {
                        var go = hits[0].gameObject;
                        ev.pointerCurrentRaycast = hits[0]; ev.pointerPressRaycast = hits[0];
                        var btn = go.GetComponentInParent<UnityEngine.UI.Button>();
                        if (btn != null && btn.IsActive() && btn.IsInteractable()) { btn.OnPointerDown(ev); btn.OnPointerUp(ev); btn.OnPointerClick(ev); via = "Button " + btn.gameObject.name; }
                        else
                        {
                            var trg = go.GetComponentInParent<UnityEngine.EventSystems.EventTrigger>();
                            if (trg != null) { trg.OnPointerDown(ev); trg.OnPointerUp(ev); trg.OnPointerClick(ev); via = "EventTrigger " + trg.gameObject.name; }
                        }
                    }
                    Plugin.Write($"test: screenclick {sx:F0} {sy:F0} -> {via} (hits {names.Count})");
                    return new JObject { ["ok"] = true, ["x"] = sx, ["y"] = sy, ["via"] = via, ["hits"] = names }.ToString(Formatting.None);
                }
                case "showwarn":
                {
                    // test only (counter-run for #27): the game's own warning line with any text, as the mod calls it
                    string txt = string.Join(" ", a.Skip(1));
                    UI.New.UIViewManager.ShowWarningMessage(txt, false, new Il2CppSystem.Nullable<float>());
                    Plugin.Write($"test api: ShowWarningMessage '{txt}'");
                    return new JObject { ["ok"] = true }.ToString(Formatting.None);
                }
                case "noborder":
                {
                    // test only: border scroll off in this test copy (the PC's real cursor rests anywhere, often at a window
                    // edge; with the window focused the game then scrolls the camera to the map corner: fui2, 2026-12-14)
                    bool on = a.Length > 1 && a[1] == "on";
                    var gd = Il2CppSystems.GameStateSystems.GameState.Settings?.globalSettings?.data;
                    if (gd == null) return Err("no settings");
                    UnfocusedBorderPatch.TestNoBorder = !on;
                    gd.screenMoveBorders = on;
                    Plugin.Write($"test api: border scroll {(on ? "on" : "off")} (test copy)");
                    return new JObject { ["ok"] = true, ["border"] = gd.screenMoveBorders }.ToString(Formatting.None);
                }
                case "fakemouse":
                {
                    // test only: "fakemouse x y | off" = the cursor position the game's input reads (border scroll test)
                    if (a.Length > 1 && a[1] == "off") UnfocusedBorderPatch.FakeX = null;
                    else if (a.Length > 2) { UnfocusedBorderPatch.FakeX = F(a[1]); UnfocusedBorderPatch.FakeY = F(a[2]); }
                    return new JObject { ["ok"] = true, ["fake"] = UnfocusedBorderPatch.FakeX.HasValue, ["focused"] = UnityEngine.Application.isFocused,
                        ["blocked"] = UnfocusedBorderPatch.Blocked, ["screenW"] = UnityEngine.Screen.width, ["screenH"] = UnityEngine.Screen.height,
                        ["guard"] = Features.On("focusscroll"), ["borderoff"] = UnfocusedBorderPatch.Off }.ToString(Formatting.None);
                }
                case "hotkeys":
                {
                    // "hotkeys [PlayerActionType name|number]": the game's own key table (PlayerHotkey assets + the
                    // player's overrides via GetRawBinding): which key or mouse button produces the action
                    var at = typeof(Il2CppSystems.InputSystems.PlayerActionGroups.PlayerActionType);
                    int want = a.Length < 2 ? -1 : int.TryParse(a[1], out var w0) ? w0 : (int)Enum.Parse(at, a[1], true);
                    var arr = new JArray();
                    foreach (var o in UnityEngine.Resources.FindObjectsOfTypeAll<ScriptableObjectDefinitions.Input.PlayerHotkey>())
                    {
                        int pa = (int)o.playerAction;
                        if (want >= 0 && pa != want) continue;
                        var rb = o.GetRawBinding();
                        arr.Add(new JObject { ["name"] = o.name, ["action"] = Enum.GetName(at, pa) ?? pa.ToString(), ["param"] = o.actionParameter,
                            ["source"] = o.sourceType.ToString(), ["button"] = o.buttonId, ["event"] = o.interactionEventType.ToString(),
                            ["mod"] = o.modificationType.ToString(), ["rawSource"] = rb.sourceType.ToString(), ["rawButton"] = rb.buttonId });
                    }
                    return new JObject { ["ok"] = true, ["n"] = arr.Count, ["list"] = arr }.ToString(Formatting.None);
                }
                case "act":
                {
                    // "act <PlayerActionType name|number> [param]": what the key or UI button does (added before UIInputHandler)
                    var at = typeof(Il2CppSystems.InputSystems.PlayerActionGroups.PlayerActionType);
                    int an = int.TryParse(a[1], out var n0) ? n0 : (int)Enum.Parse(at, a[1], true);
                    Acts.Enqueue((an, a.Length > 2 ? int.Parse(a[2]) : 0));
                    return new JObject { ["ok"] = true, ["type"] = an, ["name"] = Enum.GetName(at, an) }.ToString(Formatting.None);
                }
                case "steamjoin":
                {
                    // "steamjoin [fake <friend id>]": the re-routed join-request callback (SteamJoin); fake = dispatcher-style call, no join
                    int ran = -1;
                    if (a.Length > 2 && a[1] == "fake")
                    {
                        SteamJoin.DryRun = true;
                        try { ran = SteamJoin.Fake(ulong.Parse(a[2]), CoopMenu.ConnectPrefix + a[2]); } finally { SteamJoin.DryRun = false; }
                    }
                    if (a.Length > 2 && a[1] == "ident")
                    {
                        // round trip of the transport's raw session-request read: identity -> bytes -> SteamTransport.ReadIdentity
                        var idn = new Steamworks.SteamNetworkingIdentity();
                        idn.SetSteamID(new Steamworks.CSteamID(ulong.Parse(a[2])));
                        IntPtr ip = System.Runtime.InteropServices.Marshal.AllocHGlobal(136);
                        try
                        {
                            System.Runtime.InteropServices.Marshal.StructureToPtr(idn, ip, false);
                            var back = SteamTransport.ReadIdentity(ip);
                            return new JObject { ["ok"] = true, ["id"] = back.GetSteamID().m_SteamID.ToString(), ["type"] = back.m_eType.ToString() }.ToString(Formatting.None);
                        }
                        finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(ip); }
                    }
                    return new JObject { ["ok"] = true, ["installed"] = SteamJoin.Installed, ["ran"] = ran, ["last"] = SteamJoin.LastFriend.ToString(), ["connect"] = SteamJoin.LastConnect }.ToString(Formatting.None);
                }
                case "dlc":
                {
                    // read only: the game's DLC check (Utility.DlcAvailability) and Steam's own answer per DLC item
                    var r = new JObject { ["ok"] = true };
                    var av = Utility.DlcAvailability.Instance;
                    r["instance"] = av != null;
                    var items = new JArray();
                    if (av != null)
                    {
                        r["check"] = av.CheckState.ToString(); r["init"] = av.IsInitialized; r["failed"] = av.HasFailed; r["mainOnly"] = av.IsMainCampaignOnly;
                        var def = av.Definition;
                        if (def != null && def.items != null)
                            foreach (var it in def.items)
                            {
                                if (it == null) continue;
                                var o = new JObject { ["type"] = it.dlcType.ToString(), ["steamId"] = it.steamId.ToString(), ["state"] = av.GetState(it.dlcType).ToString() };
                                try { var app = new Steamworks.AppId_t((uint)it.steamId); o["steamInstalled"] = Steamworks.SteamApps.BIsDlcInstalled(app); o["steamSubscribed"] = Steamworks.SteamApps.BIsSubscribedApp(app); }
                                catch (Exception ex) { o["steamErr"] = ex.Message; }
                                items.Add(o);
                            }
                    }
                    r["items"] = items;
                    return r.ToString(Formatting.None);
                }
                case "timeinfo":
                {
                    // the session clock (speed, last speed), timeScale, research window flag, the system's window toggle flag
                    var r = new JObject { ["ok"] = true, ["ts"] = UnityEngine.Time.timeScale, ["rwin"] = Il2CppSystems.GameStateSystems.GameState.UIState.researchWindowOpened };
                    if (Ecs.TryGetSingleton<Components.SingletonComponents.CurrentSessionTimeSingleton>(em, out var st))
                    { r["speed"] = st.timeSpeed.ToString(); r["last"] = st.lastTimeSpeed.ToString(); r["dirty"] = st.dirty; }
                    var sts = w.GetExistingSystemManaged(Il2CppInterop.Runtime.Il2CppType.Of<Il2CppSystems.SessionTimeUpdateSystem>())?.TryCast<Il2CppSystems.SessionTimeUpdateSystem>();
                    if (sts != null) r["toggleWin"] = sts._hasToggleWindow;
                    if (a.Length > 1 && a[1] == "enums")
                    {
                        string Names(Type t, string f) { var sb = new StringBuilder(); foreach (var v in Enum.GetValues(t)) { var nm = v.ToString(); if (f == null || System.Text.RegularExpressions.Regex.IsMatch(nm, f, System.Text.RegularExpressions.RegexOptions.IgnoreCase)) sb.Append(nm).Append('=').Append(Convert.ToInt32(v)).Append(' '); } return sb.ToString(); }
                        r["tasks"] = Names(typeof(Utility.EnumsStorage.TimeScaleTaskType), null);
                        r["speeds"] = Names(typeof(Utility.EnumsStorage.TimeSpeed), null);
                        r["gstasks"] = Names(typeof(Il2CppSystems.GameStateSystems.GameStateUpdateTaskType), null);
                        r["acts"] = Names(typeof(Il2CppSystems.InputSystems.PlayerActionGroups.PlayerActionType), "research|pause|speed|window|time|menu|escape");
                    }
                    return r.ToString(Formatting.None);
                }
                case "rpanel":
                {
                    // "rpanel [toggle]": the research window (the panel button: UIViewManager.ToggleResearchPanel)
                    if (a.Length > 1 && a[1] == "toggle") UI.New.UIViewManager.ToggleResearchPanel();
                    return new JObject { ["ok"] = true, ["rwin"] = Il2CppSystems.GameStateSystems.GameState.UIState.researchWindowOpened, ["ts"] = UnityEngine.Time.timeScale }.ToString(Formatting.None);
                }
                case "endmission":
                {
                    // "endmission win|lose": the game's own end of the mission (EventTriggersSystem.Process*EndOfMission)
                    var sys = w.GetExistingSystemManaged(Il2CppInterop.Runtime.Il2CppType.Of<Il2CppSystems.MissionEventsSystems.EventTriggersSystem>())?.TryCast<Il2CppSystems.MissionEventsSystems.EventTriggersSystem>();
                    if (sys == null) return Err("no EventTriggersSystem");
                    var fl = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                    var m = typeof(Il2CppSystems.MissionEventsSystems.EventTriggersSystem).GetMethod(a.Length > 1 && a[1] == "win" ? "ProcessWinEndOfMission" : "ProcessLoseEndOfMission", fl, null, Type.EmptyTypes, null);
                    if (m == null) return Err("no end-of-mission method");
                    m.Invoke(sys, null);
                    return new JObject { ["ok"] = true }.ToString(Formatting.None);
                }
                case "branchpanel":
                {
                    // "branchpanel show [link]|close|left|right|other|state": the cutscene's mission-branch panel with the
                    // mission 0 data (the real trigger needs a unit near a map spot); left/right = the button clicks
                    var ci = CutScene._instance;
                    if (ci == null) return Err("no cutscene");
                    var panel = ci._changeMissionBranchPanel;
                    if (panel == null) return Err("no branch panel");
                    string op = a.Length > 1 ? a[1] : "state";
                    if (op == "show")
                    {
                        var ime = w.GetExistingSystemManaged(Il2CppInterop.Runtime.Il2CppType.Of<Il2CppSystems.MissionEventsSystems.InnerMissionEventSystem>())?.TryCast<Il2CppSystems.MissionEventsSystems.InnerMissionEventSystem>();
                        var prop = typeof(Il2CppSystems.MissionEventsSystems.InnerMissionEventSystem).GetProperty("EventSettings", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                        if (prop == null) return Err("no EventSettings");
                        var settings = prop.GetValue(prop.GetGetMethod(true).IsStatic ? null : ime) as ScriptableObjectDefinitions.InnerMissionEventsSettings;
                        if (settings == null) return Err("EventSettings null (system " + (ime != null) + ")");
                        // "show [link] [missionN]": missionN picks the panel data (mission5 = the Ozzie choice into the undead branch)
                        string dn = "mission0"; int link = int.MinValue;
                        for (int k = 2; k < a.Length; k++) { if (int.TryParse(a[k], out var li)) link = li; else dn = a[k]; }
                        var dp = typeof(ScriptableObjectDefinitions.InnerMissionEventsSettings).GetProperty(dn + "ChangeMissionBranchData");
                        if (dp == null) return Err("no " + dn + "ChangeMissionBranchData");
                        var data = (UI.ChangeMissionBranchPanel.ChangeMissionPanelData)dp.GetValue(settings);
                        if (link != int.MinValue) data.campaignTreeLinkId = link; // a test link id the game never adds itself
                        panel.Init(data);
                        panel.Show();
                    }
                    else if (op == "close") panel.Close();
                    else if (op == "left") panel.LeftButtonClick();
                    else if (op == "right") panel.RightButtonCLick();
                    else if (op == "other") panel.GoToOtherBranch();
                    var cv = panel._canvas; var cw = panel._confirmWindow;
                    string lk = "";
                    try { lk = panel._data.campaignTreeLinkId + ">" + panel._data.anotherBranchMissionId; } catch (Exception) { }
                    return new JObject { ["ok"] = true, ["open"] = cv != null && cv.enabled, ["confirm"] = cw != null && cw.Active, ["link"] = lk }.ToString(Formatting.None);
                }
                case "aim":
                {
                    // the partner's spell circle as shown here (AimView, read only) and this player's own circle
                    var t = typeof(AimView);
                    var sh = (Entity)t.GetField("_shown", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
                    int sty = (int)t.GetField("_shownType", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
                    bool shown = sh != Entity.Null && Ecs.Exists(em, sh);
                    string own = "";
                    try { own = AimView.Own(em)?.ToString(Formatting.None) ?? ""; } catch (Exception ex) { own = "error " + ex.Message; }
                    var jo = new JObject { ["ok"] = true, ["shown"] = shown, ["type"] = shown ? sty : 0, ["own"] = own };
                    if (shown && Ecs.Has<LocalTransform>(em, sh)) { var p = Ecs.Get<LocalTransform>(em, sh).Position; jo["x"] = p.x; jo["z"] = p.z; }
                    return jo.ToString(Formatting.None);
                }
                case "sbwave":
                {
                    // sandbox attacks (UI.Sandbox.SandboxAttacksSetupPanel, the in-game "attacks" panel):
                    // "sbwave state" | "sbwave show|hide" | "sbwave preset N" (load preset N's waves, apply) | "sbwave spawn" (the panel's spawn-next-wave)
                    UI.Sandbox.SandboxAttacksSetupPanel pn = null;
                    foreach (var o in UnityEngine.Object.FindObjectsOfType<UI.Sandbox.SandboxAttacksSetupPanel>(true)) { if (o != null) { pn = o; break; } }
                    if (pn == null) return Err("no SandboxAttacksSetupPanel");
                    string sub = a.Length > 1 ? a[1] : "state";
                    var log = new JArray();
                    try
                    {
                        if (sub == "show") { pn.Show(); log.Add("show"); }
                        else if (sub == "hide") { pn.Hide(); log.Add("hide"); }
                        else if (sub == "preset")
                        {
                            int n = a.Length > 2 ? int.Parse(a[2]) : 0;
                            var pr = pn.Presets;
                            if (pr == null || n >= pr.Count) return Err("presets " + (pr == null ? -1 : pr.Count));
                            var set = UI.Sandbox.SandboxAttackSet.FromConfig(pr[n].config);
                            pn.SetAttacksView(set); log.Add("view " + (set.attacks == null ? -1 : set.attacks.Length));
                            pn.ApplySetToConfig(); log.Add("applied");
                            // the "apply" button (writes the game state set); without a state set SpawnNextWave has nothing to spawn
                            try { pn._changed = true; pn.ApplyChanges(); log.Add("applychanges"); } catch (Exception ex) { log.Add("applychanges error " + ex.Message); }
                            var st = Il2CppSystems.GameStateSystems.GameState.SandboxAttackSet;
                            if (st.attacks == null || st.attacks.Length == 0)
                            {
                                Il2CppSystems.GameStateSystems.GameState.SandboxAttackSet = set; log.Add("state set directly");
                            }
                        }
                        else if (sub == "spawn") { pn.SpawnNextWave(); log.Add("spawn"); }
                    }
                    catch (Exception ex) { log.Add("error " + ex.GetType().Name + " " + ex.Message); }
                    var jo = new JObject { ["ok"] = true, ["log"] = log, ["active"] = pn.gameObject.activeInHierarchy };
                    try { jo["presets"] = pn.Presets == null ? -1 : pn.Presets.Count; var names = new JArray(); if (pn.Presets != null) for (int k = 0; k < pn.Presets.Count; k++) names.Add(pn.Presets[k].name + "/" + pn.Presets[k].faction); jo["names"] = names; } catch (Exception ex) { jo["presets"] = "error " + ex.Message; }
                    try { var ca = pn.CurrentAttacks; jo["attacks"] = ca == null ? -1 : ca.Length; } catch (Exception ex) { jo["attacks"] = "error " + ex.Message; }
                    try { jo["spawning"] = pn._inSpawnWaveProcess; jo["changed"] = pn._changed; } catch { }
                    try
                    {
                        var gs = Il2CppSystems.GameStateSystems.GameState.SandboxAttackSet;
                        jo["stateAttacks"] = gs.attacks == null ? -1 : gs.attacks.Length; jo["stateLast"] = gs.lastAttackIndex; jo["repeat"] = gs.repeatLast;
                        var tl = new JArray(); if (gs.attacks != null) for (int k = 0; k < gs.attacks.Length && k < 20; k++) tl.Add(gs.attacks[k].WaveTime); jo["times"] = tl;
                    }
                    catch (Exception ex) { jo["stateAttacks"] = "error " + ex.Message; }
                    return jo.ToString(Formatting.None);
                }
                case "missionid":
                {
                    string mid = "";
                    try { mid = Convert.ToString(Il2CppSystems.GameStateSystems.GameState.Settings.missionConfiguration.missionId); } catch (Exception ex) { return Err(ex.Message); }
                    return new JObject { ["ok"] = true, ["id"] = mid }.ToString(Formatting.None);
                }
                case "wavemini":
                {
                    // wave markers on the minimap (n) and wave fronts (f): what the player sees of a coming wave
                    var vm = UI.New.UIViewManager._instance; var mm = vm == null ? null : vm._minimap;
                    int nw = mm == null || mm._activeWavesIndicators == null ? -1 : mm._activeWavesIndicators.Count;
                    int nf = -1;
                    try { if (mm != null && mm._activeWaveFronts != null) nf = mm._activeWaveFronts.Count; } catch { }
                    return new JObject { ["ok"] = true, ["n"] = nw, ["f"] = nf, ["t"] = Ecs.WorldTime(w).ElapsedTime }.ToString(Formatting.None);
                }
                case "research": return Research(em);
                case "queue": return Queue(em, Ent(a[1]));
                case "ground":
                    // guest tests: the mouse's ground point as if the cursor stood there (the mod's own override, read by
                    // the game's construction/spell systems and the guest's build capture)
                    if (a[1] == "off") Replay.GroundOverride = null; else Replay.GroundOverride = new float2(F(a[1]), F(a[2]));
                    return new JObject { ["ok"] = true, ["ground"] = Replay.GroundOverride?.ToString() ?? "off" }.ToString(Formatting.None);
                case "sessiontime": return new JObject { ["ok"] = true, ["t"] = Snapshot.Now(em), ["world"] = Ecs.WorldTime(w).ElapsedTime }.ToString(Formatting.None);
                default: return TestApiExt.Handle(w, em, a) ?? Err("unknown command " + a[0]);
            }
        }

        private static string Census(EntityManager em)
        {
            var map = Read(em, out var ents);
            var sb = new StringBuilder();
            var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var kv in map)
            {
                var r = kv.Value; var e = ents[kv.Key];
                sb.Append(r.Cat).Append(' ').Append(r.Obj).Append(' ').Append(r.X.ToString("F3", CultureInfo.InvariantCulture)).Append(' ')
                  .Append(r.Z.ToString("F3", CultureInfo.InvariantCulture)).Append(' ').Append(r.Mover ? 1 : 0).Append(' ')
                  .Append(e.Index).Append(':').Append(e.Version).Append(' ').Append(r.Hp.ToString("F2", CultureInfo.InvariantCulture)).Append(';');
                string key = r.Cat + (r.Mover ? "" : "(static)");
                counts.TryGetValue(key, out int n); counts[key] = n + 1;
            }
            counts["projectileFly"] = _flyQ.Count(em);
            counts["projectileStuck"] = _stuckQ.Count(em);
            float st = Snapshot.Now(em);
            // the guest's units are drawn for the host time DrawnAt (smooth display clock, 0.3.7), not its own clock
            float drawn = Plugin.Role == Role.Guest ? GuestPuppetSystem.DrawnAt : -1f;
            return new JObject
            {
                ["ok"] = true, ["session"] = drawn >= 0 ? drawn : st, ["clock"] = st, ["drawn"] = drawn,
                ["counts"] = string.Join(" ", counts.Select(k => $"{k.Key}={k.Value}")), ["list"] = sb.ToString()
            }.ToString(Formatting.None);
        }

        private static string CensusAt(float t)
        {
            if (Frames.Count < 2) return Err("no history");
            int k = Frames.FindIndex(f => f.t >= t);
            if (k <= 0) return Err($"T {t} outside history {Frames[0].t}..{Frames[Frames.Count - 1].t}");
            var f0 = Frames[k - 1]; var f1 = Frames[k];
            float u = (t - f0.t) / Math.Max(1e-6f, f1.t - f0.t);
            var sb = new StringBuilder();
            var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
            var ic = CultureInfo.InvariantCulture;
            foreach (var kv in f1.map)
            {
                var r1 = kv.Value;
                float x = r1.X, z = r1.Z, x0 = r1.X, z0 = r1.Z;
                if (f0.map.TryGetValue(kv.Key, out var r0)) { x = r0.X + (r1.X - r0.X) * u; z = r0.Z + (r1.Z - r0.Z) * u; x0 = r0.X; z0 = r0.Z; }
                uint idx = (uint)(kv.Key & 0xFFFFFFFF); uint ver = (uint)(kv.Key >> 32);
                sb.Append($"{r1.Cat} {r1.Obj} {x.ToString("F3", ic)} {z.ToString("F3", ic)} 1 {idx}:{ver} {r1.Hp.ToString("F2", ic)} {x0.ToString("F3", ic)} {z0.ToString("F3", ic)} {r1.X.ToString("F3", ic)} {r1.Z.ToString("F3", ic)};");
                counts.TryGetValue(r1.Cat, out int n); counts[r1.Cat] = n + 1;
            }
            return new JObject
            {
                ["ok"] = true, ["session"] = t, ["frameGap"] = f1.t - f0.t,
                ["counts"] = string.Join(" ", counts.Select(c => $"{c.Key}={c.Value}")), ["list"] = sb.ToString()
            }.ToString(Formatting.None);
        }

        // ------------------------------------------------------------------ entity tools (find, get/set, queue)
        private static string Ok(string k, string v) => new JObject { ["ok"] = true, [k] = v }.ToString(Formatting.None);
        private static string Short(string n) { int i = Math.Max(n.LastIndexOf('.'), n.LastIndexOf('+')); return i < 0 ? n : n.Substring(i + 1); }

        private static Entity Ent(string s) { var p = s.Split(':'); var e = new Entity(); e.Index = int.Parse(p[0]); e.Version = int.Parse(p[1]); return e; }

        /// <summary>Full ECS name, or a short name (game types under Components.* first).</summary>
        private static TypeIndex Resolve(string name)
        {
            if (Ecs.TryTi(name, out var ti)) return ti;
            var hits = Ecs.ByName.Keys.Where(n => n.EndsWith("." + name, StringComparison.Ordinal) || n.EndsWith("+" + name, StringComparison.Ordinal)).ToList();
            if (hits.Count == 0) throw new KeyNotFoundException("no ECS type " + name);
            return Ecs.Ti(hits.OrderBy(n => n.StartsWith("Components.", StringComparison.Ordinal) ? 0 : 1).ThenBy(n => n.Length).First());
        }

        /// <summary>"find Type [max] [obj N]": entities with that component (optionally one ObjectId), ids "i:v ...".</summary>
        private static string Find(EntityManager em, string[] a)
        {
            var ti = Resolve(a[1]);
            int max = a.Length > 2 && char.IsDigit(a[2][0]) ? int.Parse(a[2]) : 200;
            int obj = int.MinValue;
            var types = new List<ComponentType> { Ecs.RO(ti) };
            for (int i = 2; i < a.Length - 1; i++)
                if (a[i] == "obj") obj = int.Parse(a[i + 1]);
                else if (a[i] == "not") types.Add(Ecs.Excl(Resolve(a[i + 1]))); // "not CurrentBuildingForConstruction": no previews
            if (obj != int.MinValue) types.Add(Ecs.RO(Ecs.Ti<ObjectId>()));
            var q = new Ecs.Query(types.ToArray());
            var ids = new List<string>(); int count = 0;
            foreach (var e in q.Entities(em))
            {
                if (obj != int.MinValue && ((ObjectId*)Ecs.PtrRO(em, e, Ecs.Ti<ObjectId>()))->value != obj) continue;
                count++;
                if (ids.Count < max) ids.Add($"{e.Index}:{e.Version}");
            }
            return new JObject { ["ok"] = true, ["type"] = Ecs.Name(ti), ["count"] = count, ["ids"] = string.Join(" ", ids) }.ToString(Formatting.None);
        }

        private static (int off, Type t) Field(TypeIndex ti, string field)
        {
            var mt = Ecs.ManagedType(Ecs.Name(ti)) ?? throw new KeyNotFoundException("no managed type for " + Ecs.Name(ti));
            var f = mt.GetField(field, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) ?? throw new KeyNotFoundException($"no field {field} in {mt.Name}");
            var fo = f.GetCustomAttribute<FieldOffsetAttribute>();
            return (fo != null ? fo.Value : (int)Marshal.OffsetOf(mt, f.Name), f.FieldType);
        }

        /// <summary>"get i:v Type field" / "set i:v Type field value": int, float, bool or Entity (i:v) fields, raw.</summary>
        private static string GetSet(EntityManager em, string[] a, bool set)
        {
            var e = Ent(a[1]); var ti = Resolve(a[2]);
            if (!Ecs.Exists(em, e) || !Ecs.Has(em, e, ti)) return Err($"{a[1]} has no {a[2]}");
            var (off, t) = Field(ti, a[3]);
            byte* p = (byte*)(set ? Ecs.PtrRW(em, e, ti) : Ecs.PtrRO(em, e, ti)) + off;
            if (set)
            {
                if (t == typeof(int)) *(int*)p = int.Parse(a[4]);
                else if (t == typeof(float)) *(float*)p = F(a[4]);
                else if (t == typeof(bool)) *(bool*)p = a[4] == "1" || a[4] == "true";
                else return Err("cannot set field type " + t.Name);
                Plugin.Write($"test api: set {a[1]} {Ecs.Name(ti)}.{a[3]} = {a[4]}");
            }
            string v = t == typeof(int) ? (*(int*)p).ToString() : t == typeof(float) ? (*(float*)p).ToString(CultureInfo.InvariantCulture)
                : t == typeof(bool) ? (*(bool*)p ? "true" : "false") : t == typeof(Entity) ? $"{((Entity*)p)->Index}:{((Entity*)p)->Version}" : "(" + t.Name + ")";
            return Ok("value", v);
        }

        /// <summary>"res N [Wood]": every Current* resource singleton (value and valueContainer.value) to N.</summary>
        private static string Res(EntityManager em, int n, string only)
        {
            var done = new List<string>();
            foreach (var name in Ecs.ByName.Keys.ToList())
            {
                if (!name.StartsWith("Components.RawComponents.Current", StringComparison.Ordinal)) continue;
                if (only != null && !name.EndsWith(only, StringComparison.Ordinal)) continue;
                var t = Ecs.ManagedType(name);
                var fv = t?.GetField("value", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                var fc = t?.GetField("valueContainer", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (fv == null || fc == null || fv.FieldType != typeof(int)) continue;
                int ov = fv.GetCustomAttribute<FieldOffsetAttribute>()?.Value ?? -1, oc = fc.GetCustomAttribute<FieldOffsetAttribute>()?.Value ?? -1;
                if (ov < 0 || oc < 0) continue;
                var ti = Ecs.Ti(name);
                var q = new Ecs.Query(Ecs.RW(ti));
                foreach (var e in q.Entities(em)) { byte* p = (byte*)Ecs.PtrRW(em, e, ti); *(int*)(p + ov) = n; *(int*)(p + oc) = n; }
                done.Add(Short(name));
            }
            Plugin.Write($"test api: res {n}: {string.Join(",", done)}");
            return Ok("set", string.Join(",", done));
        }

        /// <summary>"research": the research container (the helper's ResearchSync reader, by reflection): current id,
        /// progress, speed and the completed ids.</summary>
        private static string Research(EntityManager em)
        {
            Ecs.CompleteAllJobs(em);
            var rs = typeof(TestApi).Assembly.GetType("DinaoCoop.ResearchSync");
            var bf = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
            var c = rs.GetMethod("Container", bf).Invoke(null, new object[] { em }) as Utility.NativeContainers.ResearchContainer;
            if (c == null) return Err("no research container");
            string done;
            try
            {
                var items = rs.GetMethods(bf).First(m => m.Name == "Items" && m.GetParameters()[0].ParameterType == typeof(Unity.Collections.NativeParallelHashSet<int>));
                done = string.Join(",", (List<int>)items.Invoke(null, new object[] { c.CompleteResearches }));
            }
            catch (Exception ex) { done = "ERR " + (ex.InnerException ?? ex).Message; }
            return new JObject { ["ok"] = true, ["cur"] = c.CurrentResearchId.Value, ["prog"] = c.ResearchProgress.Value, ["speed"] = c.ResearchSpeed.Value, ["done"] = done }.ToString(Formatting.None);
        }

        /// <summary>"queue i:v": a trainer's UnitTrainingProcess buffer (count, then "unit end/full" per entry).</summary>
        private static string Queue(EntityManager em, Entity e)
        {
            var ti = Ecs.Ti("Components.RawComponents.UnitTrainingProcess");
            if (!Ecs.Exists(em, e) || !Ecs.Has(em, e, ti)) return Err("no training buffer");
            int n = Ecs.BufLen(em, e, ti), size = Ecs.Size(ti);
            // the interop struct carries no FieldOffset attributes here: same lookup as the train queue mirror (Mirror.TrainQueue)
            int oU = Mirror.FieldOffset<Components.RawComponents.UnitTrainingProcess>("UnitId"), oE = Mirror.FieldOffset<Components.RawComponents.UnitTrainingProcess>("TimeToTrainingEnd"),
                oF = Mirror.FieldOffset<Components.RawComponents.UnitTrainingProcess>("FullTime");
            if (oU < 0 || oE < 0 || oF < 0) return Err($"queue layout unknown {oU} {oE} {oF}");
            var sb = new StringBuilder();
            byte* b = n > 0 ? (byte*)Ecs.BufRO(em, e, ti) : null;
            for (int i = 0; i < n; i++)
            {
                byte* p = b + i * size;
                sb.Append($"{*(int*)(p + oU)} {(*(float*)(p + oE)).ToString("F1", CultureInfo.InvariantCulture)}/{(*(float*)(p + oF)).ToString("F1", CultureInfo.InvariantCulture)};");
            }
            return new JObject { ["ok"] = true, ["count"] = n, ["size"] = size, ["queue"] = sb.ToString() }.ToString(Formatting.None);
        }

        // ------------------------------------------------------------------ economy
        private static List<(string name, TypeIndex ti, int off, Ecs.Query q)> _eco;

        /// <summary>Every Current* resource singleton (field value) and every *Storage component (field stored),
        /// summed per type: "CurrentWood=120(1) WoodStorage=40(3) ...".</summary>
        private static string Economy(EntityManager em)
        {
            if (_eco == null)
            {
                _eco = new();
                foreach (var name in Ecs.ByName.Keys.OrderBy(n => n.Substring(n.LastIndexOf('.') + 1), StringComparer.Ordinal))
                {
                    string shortName = name.Substring(name.LastIndexOf('.') + 1);
                    bool cur = name.StartsWith("Components.RawComponents.Current", StringComparison.Ordinal);
                    bool sto = name.StartsWith("Components.", StringComparison.Ordinal) && shortName.EndsWith("Storage", StringComparison.Ordinal);
                    if (!cur && !sto) continue;
                    var t = Ecs.ManagedType(name);
                    var f = t?.GetField(cur ? "value" : "stored", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (f == null || f.FieldType != typeof(int)) continue;
                    var fo = f.GetCustomAttribute<FieldOffsetAttribute>();
                    int off = fo != null ? fo.Value : (int)Marshal.OffsetOf(t, f.Name);
                    var ti = Ecs.Ti(name);
                    _eco.Add((shortName, ti, off, new Ecs.Query(Ecs.RO(ti))));
                }
                Plugin.Write($"test api: economy types {string.Join(",", _eco.Select(x => x.name))}");
            }
            var sb = new StringBuilder();
            foreach (var (name, ti, off, q) in _eco)
            {
                if (q.Count(em) == 0) continue;
                long sum = 0; int n = 0;
                foreach (var e in q.Entities(em)) { sum += *(int*)((byte*)Ecs.PtrRO(em, e, ti) + off); n++; }
                sb.Append($"{name}={sum}({n}) ");
            }
            return new JObject { ["ok"] = true, ["economy"] = sb.ToString().Trim() }.ToString(Formatting.None);
        }

        // ------------------------------------------------------------------ commands
        /// <summary>"cmd TypeName [param N] [pos X Z] [target i:v] [late]": a game command entity like the UI makes.
        /// Default: at the start of initialization (time commands must be made there). "late": right after the UI
        /// input handler through the co-op capture queue, like a real click (the guest forwards it to the host).</summary>
        private static string Cmd(string[] a)
        {
            string type = a[1].Contains('.') ? a[1] : "Components.Commands." + a[1];
            if (!Ecs.TryTi(type, out _))
            {
                var hit = Ecs.ByName.Keys.FirstOrDefault(n => n.StartsWith("Components.Commands.", StringComparison.Ordinal) && n.EndsWith("." + a[1], StringComparison.Ordinal));
                if (hit == null) return Err("no command type " + a[1]);
                type = hit;
            }
            float? param = null; float2? pos = null; ulong target = 0; bool late = false;
            for (int i = 2; i < a.Length; i++)
            {
                if (a[i] == "late") late = true;
                else if (a[i] == "param") param = F(a[++i]);
                else if (a[i] == "pos") { pos = new float2(F(a[i + 1]), F(a[i + 2])); i += 2; }
                else if (a[i] == "target") { var tp = a[++i].Split(':'); var t = new Entity(); t.Index = int.Parse(tp[0]); t.Version = int.Parse(tp[1]); target = t.m_RawData; }
            }
            if (late) GuestCaptureSystem.Inject.Enqueue(em => Make(em, (type, param, pos, target), "after input"));
            else InitCmds.Enqueue((type, param, pos, target));
            return new JObject { ["ok"] = true, ["type"] = type }.ToString(Formatting.None);
        }

        private static void MakeInitCmds(EntityManager em)
        {
            while (InitCmds.TryDequeue(out var c))
                try { Make(em, c, "init phase"); }
                catch (Exception ex) { Guard.Report("TestApi.Make", ex); }
        }

        private static void Make(EntityManager em, (string type, float? param, float2? pos, ulong target) c, string phase)
        {
            // 0.4.1 (Review ANALYSE-singleton, Nachtrag 6.7): the UI already makes a ConstructionMoveCommand from "ground"; a second
            // entity makes HasSingleton<ConstructionMoveCommand> throw. Reuse the existing one and only set its position.
            if (c.pos.HasValue && c.type.EndsWith(".ConstructionMoveCommand") && !c.param.HasValue && c.target == 0)
            {
                var gp = Ecs.Ti("Components.Commands.CommandGroundPositionData");
                var moves = new Ecs.Query(Ecs.RO(Ecs.Ti(c.type))).Entities(em);
                if (moves.Length > 0)
                {
                    if (moves.Length == 1 && Ecs.Types(em, moves[0]).Contains(gp))
                    {
                        float2 v0 = c.pos.Value; Ecs.SetRaw(em, moves[0], gp, &v0, 8);
                        Plugin.Write($"test api: ConstructionMoveCommand reused {moves[0].Index}:{moves[0].Version} pos {c.pos} ({phase})");
                    }
                    else Plugin.Write($"test api: move skipped, {moves.Length} moves present ({phase})");
                    return;
                }
            }
            var types = new List<TypeIndex> { Ecs.Ti("Components.Commands.CommandDataTag"), Ecs.Ti(c.type) };
            if (c.param.HasValue) types.Add(Ecs.Ti("Components.Commands.CommandParameterData"));
            if (c.pos.HasValue) types.Add(Ecs.Ti("Components.Commands.CommandGroundPositionData"));
            if (c.target != 0) types.Add(Ecs.Ti("Components.Commands.CommandTargetData"));
            var e = Ecs.Create(em, types.Select(t => Ecs.RW(t)).ToArray());
            if (c.param.HasValue) { int v = (int)c.param.Value; Ecs.SetRaw(em, e, Ecs.Ti("Components.Commands.CommandParameterData"), &v, 4); }
            if (c.pos.HasValue) { float2 v = c.pos.Value; Ecs.SetRaw(em, e, Ecs.Ti("Components.Commands.CommandGroundPositionData"), &v, 8); }
            if (c.target != 0) { ulong v = c.target; Ecs.SetRaw(em, e, Ecs.Ti("Components.Commands.CommandTargetData"), &v, 8); }
            Plugin.Write($"test api: {Commands.ShortName(c.type)} param {c.param} pos {c.pos} target {c.target:X} as {e.Index}:{e.Version} ({phase})");
        }
    }

    /// <summary>Diagnosis (0.4.0 research pause): log every time task with the clock before/after. Feature "timelog".</summary>
    [HarmonyLib.HarmonyPatch(typeof(Il2CppSystems.SessionTimeUpdateSystem), "ProcessTimeTask")]
    internal static class TimeTaskLog
    {
        private static int _n;
        private static string State(Il2CppSystems.SessionTimeUpdateSystem sys)
        {
            string r = $"rwin={Il2CppSystems.GameStateSystems.GameState.UIState.researchWindowOpened} has={sys._hasToggleWindow}";
            try { if (Ecs.TryGetSingleton<Components.SingletonComponents.CurrentSessionTimeSingleton>(sys.EntityManager, out var st)) r += $" speed={st.timeSpeed} last={st.lastTimeSpeed} dirty={st.dirty}"; } catch { }
            return r + $" guestOpen={ResearchWindowSync.GuestOpen}";
        }
        private static void Prefix(Il2CppSystems.SessionTimeUpdateSystem __instance, Utility.EnumsStorage.TimeScaleTaskType __1)
        {
            if ((int)__1 == 0 || _n >= 400 || !Features.On("timelog")) return;
            try { Plugin.Write($"timelog {__1} before: {State(__instance)}"); } catch { }
        }
        private static void Postfix(Il2CppSystems.SessionTimeUpdateSystem __instance, Utility.EnumsStorage.TimeScaleTaskType __1)
        {
            if ((int)__1 == 0 || _n++ >= 400 || !Features.On("timelog")) return;
            try { Plugin.Write($"timelog {__1} after: {State(__instance)}"); } catch { }
        }
    }

    /// <summary>0.4.1: what the test bots used to record with Harmony postfixes on game methods (ShowWarningMessage,
    /// ShowPriceWarnings, CampaignMap.ShowMessage, Minimap.AddAlertIndicator) is now read from the screen. Those patches
    /// crashed the host during the join save (bd2, rj4, bd4 with DINAO_COOP_TESTREC=1; never without them: bd3, rj5 20/20).
    /// Only reads: every 0.2 s the active TMP/UI texts, the game's warning controls and the minimap alert blinks; a new
    /// appearance (inactive -> active, or a new text) is kept with its time. Runs only after a test bot sent a command.</summary>
    internal static class ScreenScan
    {
        internal static bool On;
        /// <summary>M35: the scan runs only in test mode, whatever sets On.</summary>
        internal static bool Allowed => Plugin.TestMode;
        private static float _next;
        internal static readonly List<(float t, string text)> Texts = new();      // every new on-screen text
        internal static readonly List<(float t, string text)> Warnings = new();   // new texts inside a warning control
        internal static int WarnCount, AlertCount;
        internal static string LastWarn = "";
        internal static float LastWarnAt = -1, LastAlertAt = -1;
        internal static UnityEngine.Vector2 LastAlert;
        private static HashSet<string> _seenTexts = new(), _seenWarn = new();
        private static HashSet<int> _seenAlerts = new();
        internal static readonly List<(int id, float t, UnityEngine.Vector2 pos)> Recent = new();   // alerts first seen, newest last

        private static void Keep(List<(float, string)> l, (float, string) x, int max) { l.Add(x); if (l.Count > max) l.RemoveAt(0); }

        internal static void Run()
        {
            if (!On || !Allowed) return;
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (now < _next) return;
            _next = now + 0.2f;
            var texts = new HashSet<string>();
            foreach (var t in UnityEngine.Object.FindObjectsOfType<TMPro.TMP_Text>()) if (t != null && t.isActiveAndEnabled && !string.IsNullOrEmpty(t.text)) texts.Add(t.text);
            foreach (var t in UnityEngine.Object.FindObjectsOfType<UnityEngine.UI.Text>()) if (t != null && t.isActiveAndEnabled && !string.IsNullOrEmpty(t.text)) texts.Add(t.text);
            foreach (var x in texts) if (!_seenTexts.Contains(x)) Keep(Texts, (now, x), 80);
            _seenTexts = texts;
            var warn = new HashSet<string>();
            foreach (var wc in UnityEngine.Object.FindObjectsOfType<UI.WarningMessageUIControl>())
            {
                if (wc == null || !wc.isActiveAndEnabled) continue;
                var parts = new List<string>();
                foreach (var t in wc.GetComponentsInChildren<TMPro.TMP_Text>()) if (t != null && t.isActiveAndEnabled && !string.IsNullOrEmpty(t.text)) parts.Add(t.text);
                string key = wc.GetInstanceID() + "|" + string.Join(" ", parts);
                warn.Add(key);
                if (_seenWarn.Contains(key)) continue;
                string txt = string.Join(" ", parts);
                WarnCount++; LastWarn = txt; LastWarnAt = now;
                foreach (var p in parts) Keep(Warnings, (now, p), 30);
                if (parts.Count == 0) Keep(Warnings, (now, ""), 30);
            }
            _seenWarn = warn;
            var al = new HashSet<int>();
            foreach (var a in UnityEngine.Object.FindObjectsOfType<UI.MinimapAlertObject>())
            {
                if (a == null || !a.isActiveAndEnabled) continue;
                int id = a.GetInstanceID();
                al.Add(id);
                var rt = a.GetComponent<UnityEngine.RectTransform>();
                var pos = rt != null ? rt.anchoredPosition : UnityEngine.Vector2.zero;
                if (_seenAlerts.Contains(id))
                {   // the position is read again while the alert lives (a pooled object can still carry its old place when first seen)
                    for (int i = Recent.Count - 1; i >= 0; i--) if (Recent[i].id == id) { Recent[i] = (id, Recent[i].t, pos); break; }
                    continue;
                }
                AlertCount++; LastAlertAt = now; LastAlert = pos;
                Recent.Add((id, now, pos)); if (Recent.Count > 30) Recent.RemoveAt(0);
            }
            _seenAlerts = al;
        }
    }
}
