using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using DinaoCoop.Json;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Rendering;
using Unity.Transforms;
using UnityEngine;

namespace DinaoCoop
{
    /// <summary>
    /// Shows the other player's mouse (a name tag on the ground) and the building they are about to place (their
    /// construction preview, walls included) drawn with the game's own models. Both sides send their cursor and
    /// previews 10 times a second; only drawing happens here (Graphics.DrawMesh), no entities are made, so the game
    /// state cannot be touched by it. Owner's wish from the playtest on 2026-11-28.
    /// </summary>
    internal unsafe class PartnerView : MonoBehaviour
    {
        public static readonly ConcurrentQueue<JObject> Incoming = new ConcurrentQueue<JObject>();
        private JObject _latest;
        private float _latestAt, _next, _lastSentAt;
        private string _lastSent = "";
        // 0.4.0: ECS only in system context. The work of the old Update runs in a Driver handler (Register below);
        // OnGUI only reads fields filled there (_groundY, _latest, _shown).
        private IntPtr _hooked;
        private Ecs.Query _previews, _prefabs, _buildings;
        private TypeIndex _rmaTi;
        private bool _rmaKnown, _modelsOff;
        // 0.4.1 #43: the Unity 6.7 game stores building looks as WeakRenderMeshReference (weak mesh + material + submesh);
        // the prefab's MaterialMeshInfo stays 0 and there is no RenderMeshArray, so the old way finds nothing
        private TypeIndex _wrmTi;
        private bool _wrmKnown;
        private readonly Dictionary<int, float> _retryAt = new Dictionary<int, float>();
        private readonly Dictionary<int, int> _tries = new Dictionary<int, int>();
        private Dictionary<int, Entity> _prefabById;
        private static PartnerView _me;
        private GUIStyle _shadow;

        public PartnerView(IntPtr p) : base(p) { _me = this; }

        /// <summary>Called once from Plugin.Load (port chat): the per-frame ECS work runs in SimLast, after the game's
        /// simulation, in system context. Order 510: after RestoreSelectionSystem (400).</summary>
        internal static void Register() => Driver.On(Slot.SimLast, 510, "PartnerView", w => _me?.SysTick(w));
        private readonly Dictionary<int, List<(Mesh mesh, Material mat, int sub, Matrix4x4 local)>> _models =
            new Dictionary<int, List<(Mesh, Material, int, Matrix4x4)>>();
        private float _groundY = float.NaN;
        private GUIStyle _tag;
        private static string _myName;
        private int _logParts;
        private long _lastSeq, _seq;
        private int _from;
        private JArray _lastList = new JArray();
        private static readonly int MyId = Guid.NewGuid().GetHashCode();
        private Vector2 _shown;
        /// <summary>Where the partner points on the ground.</summary>
        public static Vector2? PartnerGround;
        private bool _hasShown;

        /// <summary>A full-screen window is open (research tree, market, statistics...): the tag would float over it (#4b).</summary>
        public static bool WindowOpen()
        {
            var ui = Il2CppSystems.GameStateSystems.GameState.UIState;
            return ui.researchWindowOpened || ui.marketWindowOpened || ui.statisticPanelOpened || ui.mainMenuOpened
                   || ui.winLosePanelOpened || ui.missionPanelOpened || ui.confirmOpened || ui.photoModActive || ui.cutsceneIsPlaying;
        }

        private void Update()
        {
            // out of the game the Driver handler may not run at all: forget the partner here
            try { if (!InGame()) { _latest = null; _hooked = IntPtr.Zero; } }
            catch (Exception ex) { Guard.Report("PartnerView", ex); }
        }

        /// <summary>Driver handler (system context): the former Update work.</summary>
        private void SysTick(World w)
        {
            try
            {
                if (w == null || !w.IsCreated || Runner.GameWorld == IntPtr.Zero || w.Pointer != Runner.GameWorld) return;
                if (!InGame()) { _latest = null; _hooked = IntPtr.Zero; return; }
                if (_hooked != w.Pointer) Hook(w);
                Tick(w.EntityManager);
            }
            catch (Exception ex) { Guard.Report("PartnerView", ex); }
        }

        private bool InGame() =>
            Plugin.Role != Role.Off && Plugin.Net != null && Plugin.Net.Connected && !UI.LoadingProgressBar.inProgress
            && UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "GameWorld";

        private void Tick(EntityManager em)
        {
            // ground height for the name tag (read here, OnGUI only uses the field)
            if (float.IsNaN(_groundY))
                foreach (var b in _buildings.Entities(em)) { _groundY = Ecs.Get<Unity.Transforms.LocalTransform>(em, b).Position.y; break; }
            while (Incoming.TryDequeue(out var m))
            {
                // unreliable channel: drop messages that arrive after a newer one
                long seq = (long?)m["s"] ?? 0;
                // a partner that came back counts from 1 again: without this every message of theirs was "old" and the
                // host never saw their mouse again (playtest 2026-11-30 #1.1)
                int from = (int?)m["i"] ?? 0;
                if (from != _from) { _from = from; _lastSeq = 0; }
                if (seq != 0 && seq <= _lastSeq && seq > _lastSeq - 100000) continue;
                _lastSeq = seq;
                _latest = m; _latestAt = Time.realtimeSinceStartup;
                PartnerGround = m["g"] is JArray pg ? new Vector2((float)pg[0], (float)pg[1]) : (Vector2?)null;
                AimView.Remote = m["a"] as JArray;
                AimView.RemoteAt = Time.realtimeSinceStartup;
            }
            if (Time.realtimeSinceStartup >= _next) { _next = Time.realtimeSinceStartup + 0.05f; Send(em); }
            // the tag glides to the partner's cursor instead of jumping 20 times a second (#11)
            if (_latest?["g"] is JArray tg)
            {
                var target = new Vector2((float)tg[0], (float)tg[1]);
                if (!_hasShown || (target - _shown).sqrMagnitude > 2500f) { _shown = target; _hasShown = true; }
                else _shown = Vector2.Lerp(_shown, target, 1f - Mathf.Exp(-Time.unscaledDeltaTime * 18f));
            }
            if (_latest != null && Time.realtimeSinceStartup - _latestAt < 3f && Features.On("pvdraw")) DrawPreviews(em);
            foreach (var (obj, root) in GhostBuild.Draw(em))
            {
                var model = Model(em, obj);
                if (model == null) continue;
                foreach (var part in model) DrawPart(part, root);
            }
            HeldView.Draw();
            AimView.Tick(em);
        }

        /// <summary>Unity 6: the 6-argument DrawMesh is gone; the 7-argument one (MaterialPropertyBlock null) is the same call.</summary>
        private static void DrawPart((Mesh mesh, Material mat, int sub, Matrix4x4 local) part, Matrix4x4 root)
            => Graphics.DrawMesh(part.mesh, root * part.local, part.mat, 0, null, part.sub, null);

        /// <summary>World is the game world (Runner.GameWorld). Queries are made once; Ecs.Query renews itself per world.
        /// A query that names Prefab explicitly also matches prefab entities (replaces EntityQueryOptions.IncludePrefab).</summary>
        private void Hook(World w)
        {
            _hooked = w.Pointer;
            if (_previews == null)
            {
                _previews = new Ecs.Query(Ecs.RO<Components.RawComponents.CurrentBuildingForConstruction>(),
                    Ecs.RO<Door407.DOTS.Core.Runtime.Components.ObjectId>(), Ecs.RO<Unity.Transforms.LocalTransform>());
                _prefabs = new Ecs.Query(Ecs.RO<Door407.DOTS.Core.Runtime.Components.ObjectId>(), Ecs.RO<Prefab>());
                _buildings = new Ecs.Query(Ecs.RO<BuildingBaseM>(), Ecs.RO<Unity.Transforms.LocalTransform>());
                _rmaKnown = Ecs.TryTi("Unity.Rendering.RenderMeshArray", out _rmaTi);
                _wrmKnown = Ecs.TryTi("Door407.DOTS.Core.Runtime.Components.WeakRenderMeshReference", out _wrmTi);
                if (_wrmKnown)
                    Plugin.Write($"partner view: weak render reference size {Ecs.Info[_wrmTi.Value].ElementSize}, id size {sizeof(Unity.Entities.Serialization.UntypedWeakReferenceId)}");
                if (!_rmaKnown && !_wrmKnown) Plugin.Write("partner view: no RenderMeshArray type, building models off");
            }
            _prefabById = null;
            ReleaseOwnLoads();
            _models.Clear();
            _retryAt.Clear();
            _tries.Clear();
            _groundY = float.NaN;
        }

        public static string MyName()
        {
            if (_myName != null) return _myName;
            try { _myName = Steamworks.SteamFriends.GetPersonaName(); } catch { }
            if (string.IsNullOrEmpty(_myName)) _myName = Plugin.Role == Role.Host ? "Host" : Txt.Guest.S;
            return _myName;
        }

        private void Send(EntityManager em)
        {
            var g = GroundOverridePatch.RealGround;
            var list = new JArray();
            // while the host replays a guest building its preview jumps about (the guest saw copies of its fishing hut
            // flash around it, playtest 2026-12-01 #11): the last own preview is shown meanwhile
            bool replay = Plugin.Role == Role.Host && (HostWall.Replaying || Time.realtimeSinceStartup < HostWall.QuietUntil);
            if (replay) list = _lastList;
            else
            {
                var ents = _previews.Entities(em);
                for (int i = 0; i < ents.Length && i < 60; i++)
                {
                    var e = ents[i];
                    int obj = Ecs.Get<Door407.DOTS.Core.Runtime.Components.ObjectId>(em, e).value;
                    var t = Ecs.Get<Unity.Transforms.LocalTransform>(em, e);
                    var p = t.Position;
                    var q = t.Rotation.value;
                    list.Add(new JArray(obj, R(p.x), R(p.y), R(p.z), R(q.x), R(q.y), R(q.z), R(q.w)));
                }
            }
            if (!replay) _lastList = list;
            var msg = new JObject { ["t"] = "pv", ["n"] = MyName(), ["g"] = new JArray(R(g.x), R(g.y)), ["b"] = list };
            var aim = AimView.Own(em);
            if (aim != null) msg["a"] = aim;
            string line = Replay.Line(msg);
            msg["s"] = ++_seq;
            msg["i"] = MyId;
            // only on change, plus once a second so the other side knows we are still there
            if (line == _lastSent && Time.realtimeSinceStartup - _lastSentAt < 1f) return;
            _lastSent = line;
            _lastSentAt = Time.realtimeSinceStartup;
            Plugin.Net.SendFast(Replay.Line(msg));
        }

        private static float R(float v) => (float)Math.Round(v, 2);

        // ---- drawing the partner's previews with the prefab's meshes

        private void DrawPreviews(EntityManager em)
        {
            var list = (JArray)_latest["b"];
            if (list == null || list.Count == 0) return;
            foreach (JArray b in list)
            {
                var model = Model(em, (int)b[0]);
                if (model == null) continue;
                var root = Matrix4x4.TRS(new Vector3((float)b[1], (float)b[2], (float)b[3]),
                    new Quaternion((float)b[4], (float)b[5], (float)b[6], (float)b[7]), Vector3.one);
                foreach (var part in model) DrawPart(part, root);
            }
        }

        private List<(Mesh, Material, int, Matrix4x4)> Model(EntityManager em, int obj)
        {
            // weak meshes still loading: the parts found so far are drawn, the model is read again every 0.5 s until
            // everything is loaded (at most 40 times), instead of keeping a half model or "no model" for good
            bool retry = _retryAt.TryGetValue(obj, out var ra);
            if (_models.TryGetValue(obj, out var cached) && (!retry || Time.realtimeSinceStartup < ra)) return cached;
            if (retry && Time.realtimeSinceStartup < ra) return null;
            // switch: no RenderMeshArray type, or reading the models failed once (logged): no models, rest keeps working
            if (_modelsOff || (!_rmaKnown && !_wrmKnown)) return null;
            if (_prefabById == null)
            {
                _prefabById = new Dictionary<int, Entity>();
                foreach (var p in _prefabs.Entities(em))
                {
                    int id = Ecs.Get<Door407.DOTS.Core.Runtime.Components.ObjectId>(em, p).value;
                    if (!_prefabById.ContainsKey(id)) _prefabById[id] = p;
                }
            }
            List<(Mesh, Material, int, Matrix4x4)> parts = null;
            bool pending = false;
            if (_prefabById.TryGetValue(obj, out var prefab))
            {
                try { parts = ReadModel(em, obj, prefab, out pending); }
                catch (Exception ex)
                {
                    _modelsOff = true;
                    Plugin.Write($"partner view: reading building models failed, models off: {ex}");
                    return null;
                }
            }
            _tries.TryGetValue(obj, out int tries);
            if (pending && tries < 40)
            {
                _tries[obj] = tries + 1;
                _retryAt[obj] = Time.realtimeSinceStartup + 0.5f;
                if (tries == 0) Plugin.Write($"partner view: model {obj} still loading ({parts?.Count ?? 0} parts so far), asking again");
                _models[obj] = parts;
                return parts;
            }
            _retryAt.Remove(obj);
            if (tries > 0) Plugin.Write($"partner view model {obj}: complete after {tries} retries, {parts?.Count ?? 0} parts{(pending ? " (gave up waiting)" : "")}");
            _models[obj] = parts;
            if (parts == null) Plugin.Write($"partner view: no model for building {obj}");
            return parts;
        }

        /// <summary>Unity 6 / Entities Graphics: RenderMesh is gone at runtime. Each drawn entity has MaterialMeshInfo
        /// (indices) and the shared RenderMeshArray (meshes, materials). The shared component is read boxed by TypeIndex
        /// (EntityManager.GetSharedComponentData(Entity, TypeIndex), non-generic) and wrapped via its IntPtr constructor.</summary>
        private List<(Mesh, Material, int, Matrix4x4)> ReadModel(EntityManager em, int obj, Entity prefab, out bool pending)
        {
            pending = false;
            var parts = new List<(Mesh, Material, int, Matrix4x4)>();
            Matrix4x4 rootInv = Ecs.Has<LocalToWorld>(em, prefab) ? ((Matrix4x4)(float4x4)Ecs.Get<LocalToWorld>(em, prefab).Value).inverse : Matrix4x4.identity;
            var members = new List<Entity> { prefab };
            if (Ecs.Has<LinkedEntityGroup>(em, prefab))
            {
                members.Clear();
                foreach (var l in Ecs.Buf<LinkedEntityGroup>(em, prefab)) members.Add(l.Value);
            }
            var found = new List<(Mesh, Material, int)>();
            int listParts = 0, idParts = 0, weakParts = 0;
            foreach (var m in members)
            {
                if (!Ecs.Exists(em, m) || !Ecs.Has<MaterialMeshInfo>(em, m)) continue;
                if (_wrmKnown && Ecs.Has(em, m, _wrmTi) && !(_rmaKnown && Ecs.Has(em, m, _rmaTi)))
                {
                    found.Clear();
                    if (ReadWeak(em, m, found, ref pending)) weakParts++;
                    AddParts(em, obj, m, rootInv, found, parts);
                    continue;
                }
                if (!_rmaKnown || !Ecs.Has(em, m, _rmaTi)) continue;
                var boxed = em.GetSharedComponentData(m, _rmaTi);
                if (boxed == null) continue;
                var rma = new RenderMeshArray(boxed.Pointer);
                var mmi = Ecs.Get<MaterialMeshInfo>(em, m);
                found.Clear();
                if (mmi.HasMaterialMeshIndexRange)
                {
                    // several materials on one entity: the range points into MaterialMeshIndices (array indices)
                    var range = mmi.MaterialMeshIndexRange;
                    var idx = rma.MaterialMeshIndices;
                    var meshes = rma.Meshes;
                    var mats = rma.Materials;
                    if (idx == null || meshes == null || mats == null) continue;
                    for (int i = range.start; i < range.start + range.length && i < idx.Length; i++)
                    {
                        var mi = idx[i];
                        if (mi.MeshIndex < 0 || mi.MeshIndex >= meshes.Length || mi.MaterialIndex < 0 || mi.MaterialIndex >= mats.Length) continue;
                        found.Add((meshes[mi.MeshIndex], mats[mi.MaterialIndex], mi.SubMeshIndex));
                    }
                }
                else found.Add((rma.GetMesh(mmi), rma.GetMaterial(mmi), mmi.SubMesh));
                // 0.4.1 (#43, owner OK via orchestrator): the list-index way first; when it finds nothing, the ids may be
                // runtime ids registered with Entities Graphics (positive Mesh/Material) -> ask EntitiesGraphicsSystem
                if (!found.Exists(x => x.Item1 != null && x.Item2 != null) && !mmi.HasMaterialMeshIndexRange)
                {
                    found.Clear();
                    if (RenderIds.TryGet(em, mmi, out var rm, out var rmat)) { found.Add((rm, rmat, mmi.SubMesh)); idParts++; }
                }
                else listParts++;
                AddParts(em, obj, m, rootInv, found, parts);
            }
            string way = weakParts > 0 ? "weak references" : idParts > 0 && listParts == 0 ? "runtime ids (EntitiesGraphicsSystem)" : idParts > 0 ? "list + runtime ids" : listParts > 0 ? "list index" : "none";
            if (!pending) Plugin.Write($"partner view model {obj}: way {way}, weak parts {weakParts}, list parts {listParts}, id parts {idParts}, drawn parts {parts.Count}{(pending ? ", some still loading" : "")}");
            return parts.Count == 0 ? null : parts;
        }

        /// <summary>WeakRenderMeshReference = WeakObjectReference&lt;Mesh&gt;, WeakObjectReference&lt;Material&gt;, ushort SubMesh.
        /// The interop struct is not unmanaged (generic wrappers), so the two ids are read from the raw component and
        /// wrapped again. Loaded objects come from Result; unloaded ones are requested once (LoadAsync), pending = true.</summary>
        // 0.4.1 z14 (REVIEW-041 #5): mesh/material loads this view requested itself (LoadAsync on a reference nobody had
        // loaded) are counted in RuntimeContentManager; they are released again on a world change or teardown.
        private static readonly List<Unity.Entities.Serialization.UntypedWeakReferenceId> _ownMesh = new List<Unity.Entities.Serialization.UntypedWeakReferenceId>();
        private static readonly List<Unity.Entities.Serialization.UntypedWeakReferenceId> _ownMat = new List<Unity.Entities.Serialization.UntypedWeakReferenceId>();

        private static void ReleaseOwnLoads()
        {
            int n = 0, bad = 0;
            foreach (var id in _ownMesh) { try { new Unity.Entities.Content.WeakObjectReference<Mesh>(id).Release(); n++; } catch { bad++; } }
            foreach (var id in _ownMat) { try { new Unity.Entities.Content.WeakObjectReference<Material>(id).Release(); n++; } catch { bad++; } }
            if (n + bad > 0) Plugin.Write($"partner view: released {n} own model loads{(bad > 0 ? $", {bad} failed" : "")}");
            _ownMesh.Clear(); _ownMat.Clear();
        }

        private void OnDestroy() { try { ReleaseOwnLoads(); } catch { } }

        private bool ReadWeak(EntityManager em, Entity m, List<(Mesh, Material, int)> found, ref bool pending)
        {
            byte* p = (byte*)Ecs.PtrRO(em, m, _wrmTi);
            if (p == null) return false;
            int s = sizeof(Unity.Entities.Serialization.UntypedWeakReferenceId);
            if (Ecs.Info[_wrmTi.Value].ElementSize < 2 * s + 2) return false;
            var meshId = *(Unity.Entities.Serialization.UntypedWeakReferenceId*)p;
            var matId = *(Unity.Entities.Serialization.UntypedWeakReferenceId*)(p + s);
            int sub = *(ushort*)(p + 2 * s);
            var wm = new Unity.Entities.Content.WeakObjectReference<Mesh>(meshId);
            var wa = new Unity.Entities.Content.WeakObjectReference<Material>(matId);
            if (!wm.IsReferenceValid || !wa.IsReferenceValid) return false;
            Mesh mesh = null; Material mat = null;
            if (wm.LoadingStatus == Unity.Entities.Content.ObjectLoadingStatus.Completed) mesh = wm.Result;
            else if (wm.LoadingStatus == Unity.Entities.Content.ObjectLoadingStatus.None) { wm.LoadAsync(); if (!_ownMesh.Contains(meshId)) _ownMesh.Add(meshId); pending = true; }
            else if (wm.LoadingStatus != Unity.Entities.Content.ObjectLoadingStatus.Error) pending = true;
            if (wa.LoadingStatus == Unity.Entities.Content.ObjectLoadingStatus.Completed) mat = wa.Result;
            else if (wa.LoadingStatus == Unity.Entities.Content.ObjectLoadingStatus.None) { wa.LoadAsync(); if (!_ownMat.Contains(matId)) _ownMat.Add(matId); pending = true; }
            else if (wa.LoadingStatus != Unity.Entities.Content.ObjectLoadingStatus.Error) pending = true;
            if (mesh == null || mat == null) return false;
            found.Add((mesh, mat, sub));
            return true;
        }

        private void AddParts(EntityManager em, int obj, Entity m, Matrix4x4 rootInv, List<(Mesh, Material, int)> found, List<(Mesh, Material, int, Matrix4x4)> parts)
        {
                Matrix4x4 local = Ecs.Has<LocalToWorld>(em, m) ? rootInv * (Matrix4x4)(float4x4)Ecs.Get<LocalToWorld>(em, m).Value : Matrix4x4.identity;
                foreach (var (mesh, mat, sub) in found)
                {
                    if (mesh == null || mat == null) continue;
                    // health/progress bars and selection markers are parts of the prefab too: not part of the model
                    string mn = (mat.name + " " + mesh.name).ToLowerInvariant();
                    if (mn.Contains("bar") || mn.Contains("select") || mn.Contains("indicator") || mn.Contains("circle")) continue;
                    // vertex-animated parts (gate rigs, cranes) read per-instance animation data that only the game's
                    // own renderer provides: not drawn here (a guest crashed in a render thread during gate previews)
                    if (mn.Contains("animtex")) continue;
                    if (_logParts++ < 30) Plugin.Write($"partner view part of {obj}: mesh {mesh.name}, material {mat.name}, sub {sub}");
                    parts.Add((mesh, mat, sub, local));
                }
        }

        // ---- the partner's mouse: a name tag on the ground

        private void OnGUI()
        {
            try
            {
                if (_latest == null || !InGame() || Time.realtimeSinceStartup - _latestAt > 3f || WindowOpen()) return;
                var cam = Camera.main;
                if (cam == null) return;
                float y = float.IsNaN(_groundY) ? 0f : _groundY;
                var list = (JArray)_latest["b"];
                if (list != null && list.Count > 0) y = (float)list[0][2];
                var s = cam.WorldToScreenPoint(new Vector3(_shown.x, y, _shown.y));
                if (s.z <= 0) return;
                if (_tag == null)
                {
                    // 0.4.0: GUIStyle setters are stripped, styles come from GuiCompat (made once, not per frame)
                    _tag = GuiCompat.Make(GUI.skin.label, fontSize: 15, fontStyle: FontStyle.Bold, alignment: TextAnchor.LowerCenter,
                        textColor: new Color(1f, 0.75f, 0.2f));
                    _shadow = GuiCompat.Make(_tag, textColor: Color.black);
                }
                string name = (string)_latest["n"] ?? "";
                var r = new Rect(s.x - 100, Screen.height - s.y - 44, 200, 46);
                GUI.Label(new Rect(r.x + 1, r.y + 1, r.width, r.height), name + "\n▼", _shadow);
                GUI.Label(r, name + "\n▼", _tag);
            }
            catch (Exception ex) { Guard.Report("PartnerView.OnGUI", ex); }
        }
    }
}
