using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json.Linq;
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
    internal class PartnerView : MonoBehaviour
    {
        public static readonly ConcurrentQueue<JObject> Incoming = new ConcurrentQueue<JObject>();
        private JObject _latest;
        private float _latestAt, _next, _lastSentAt;
        private string _lastSent = "";
        private World _world;
        private EntityQuery _previews, _prefabs, _buildings;
        private Dictionary<int, Entity> _prefabById;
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
            var ui = Systems.GameStateSystems.GameState.UIState;
            return ui.researchWindowOpened || ui.marketWindowOpened || ui.statisticPanelOpened || ui.mainMenuOpened
                   || ui.winLosePanelOpened || ui.missionPanelOpened || ui.confirmOpened || ui.photoModActive || ui.cutsceneIsPlaying;
        }

        private void Update()
        {
            try { Tick(); }
            catch (Exception ex) { Guard.Report("PartnerView", ex); }
        }

        private bool InGame() =>
            Plugin.Role != Role.Off && Plugin.Net != null && Plugin.Net.Connected && !UI.LoadingProgressBar.inProgress
            && UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "GameWorld";

        private void Tick()
        {
            if (!InGame()) { _latest = null; _world = null; return; }
            if (_world == null || !_world.IsCreated) Hook();
            if (_world == null) return;
            var em = _world.EntityManager;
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
                foreach (var part in model) Graphics.DrawMesh(part.Item1, root * part.Item4, part.Item2, 0, null, part.Item3);
            }
            HeldView.Draw();
            AimView.Tick(em);
        }

        private void Hook()
        {
            _world = null;
            foreach (var w in World.All)
                if (w.IsCreated && w.GetExistingSystem<Systems.GameStateSystems.UIInputHandler>() != null) { _world = w; break; }
            if (_world == null) return;
            var em = _world.EntityManager;
            _previews = em.CreateEntityQuery(ComponentType.ReadOnly<Components.RawComponents.CurrentBuildingForConstruction>(),
                ComponentType.ReadOnly<Components.RawComponents.ObjectId>(), ComponentType.ReadOnly<Translation>(), ComponentType.ReadOnly<Rotation>());
            _prefabs = em.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Components.RawComponents.ObjectId>(), ComponentType.ReadOnly<Prefab>() },
                Options = EntityQueryOptions.IncludePrefab,
            });
            _buildings = em.CreateEntityQuery(ComponentType.ReadOnly<Components.BuildingBase>(), ComponentType.ReadOnly<Translation>());
            _prefabById = null;
            _models.Clear();
            _groundY = float.NaN;
        }

        public static string MyName()
        {
            if (_myName != null) return _myName;
            try { _myName = Steamworks.SteamFriends.GetPersonaName(); } catch { }
            if (string.IsNullOrEmpty(_myName)) _myName = Plugin.Role == Role.Host ? "Host" : "Gast";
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
            else using (var ents = _previews.ToEntityArray(Allocator.Temp))
                for (int i = 0; i < ents.Length && i < 60; i++)
                {
                    var e = ents[i];
                    int obj = em.GetComponentData<Components.RawComponents.ObjectId>(e).value;
                    var p = em.GetComponentData<Translation>(e).Value;
                    var q = em.GetComponentData<Rotation>(e).Value.value;
                    list.Add(new JArray(obj, R(p.x), R(p.y), R(p.z), R(q.x), R(q.y), R(q.z), R(q.w)));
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
                foreach (var part in model)
                    Graphics.DrawMesh(part.Item1, root * part.Item4, part.Item2, 0, null, part.Item3);
            }
        }

        private List<(Mesh, Material, int, Matrix4x4)> Model(EntityManager em, int obj)
        {
            if (_models.TryGetValue(obj, out var cached)) return cached;
            if (_prefabById == null)
            {
                _prefabById = new Dictionary<int, Entity>();
                using (var arr = _prefabs.ToEntityArray(Allocator.Temp))
                    foreach (var p in arr)
                    {
                        int id = em.GetComponentData<Components.RawComponents.ObjectId>(p).value;
                        if (!_prefabById.ContainsKey(id)) _prefabById[id] = p;
                    }
            }
            List<(Mesh, Material, int, Matrix4x4)> parts = null;
            if (_prefabById.TryGetValue(obj, out var prefab))
            {
                parts = new List<(Mesh, Material, int, Matrix4x4)>();
                Matrix4x4 rootInv = em.HasComponent<LocalToWorld>(prefab) ? ((Matrix4x4)(float4x4)em.GetComponentData<LocalToWorld>(prefab).Value).inverse : Matrix4x4.identity;
                var members = new List<Entity> { prefab };
                if (em.HasComponent<LinkedEntityGroup>(prefab))
                {
                    members.Clear();
                    var buf = em.GetBuffer<LinkedEntityGroup>(prefab);
                    for (int i = 0; i < buf.Length; i++) members.Add(buf[i].Value);
                }
                foreach (var m in members)
                {
                    if (!em.Exists(m) || !em.HasComponent<RenderMesh>(m)) continue;
                    var rm = em.GetSharedComponentData<RenderMesh>(m);
                    if (rm.mesh == null || rm.material == null) continue;
                    // health/progress bars and selection markers are parts of the prefab too: not part of the model
                    string mn = (rm.material.name + " " + rm.mesh.name).ToLowerInvariant();
                    if (mn.Contains("bar") || mn.Contains("select") || mn.Contains("indicator") || mn.Contains("circle")) continue;
                    // vertex-animated parts (gate rigs, cranes) read per-instance animation data that only the game's
                    // own renderer provides: not drawn here (a guest crashed in a render thread during gate previews)
                    if (mn.Contains("animtex")) continue;
                    if (_logParts++ < 30) Plugin.Write($"partner view part of {obj}: mesh {rm.mesh.name}, material {rm.material.name}");
                    Matrix4x4 local = em.HasComponent<LocalToWorld>(m) ? rootInv * (Matrix4x4)(float4x4)em.GetComponentData<LocalToWorld>(m).Value : Matrix4x4.identity;
                    parts.Add((rm.mesh, rm.material, rm.subMesh, local));
                }
                if (parts.Count == 0) parts = null;
            }
            _models[obj] = parts;
            if (parts == null) Plugin.Write($"partner view: no model for building {obj}");
            return parts;
        }

        // ---- the partner's mouse: a name tag on the ground

        private void OnGUI()
        {
            try
            {
                if (_latest == null || !InGame() || Time.realtimeSinceStartup - _latestAt > 3f || WindowOpen()) return;
                var cam = Camera.main;
                if (cam == null) return;
                if (float.IsNaN(_groundY) && _world != null && _world.IsCreated)
                    using (var arr = _buildings.ToComponentDataArray<Translation>(Allocator.Temp))
                        if (arr.Length > 0) _groundY = arr[0].Value.y;
                float y = float.IsNaN(_groundY) ? 0f : _groundY;
                var list = (JArray)_latest["b"];
                if (list != null && list.Count > 0) y = (float)list[0][2];
                var s = cam.WorldToScreenPoint(new Vector3(_shown.x, y, _shown.y));
                if (s.z <= 0) return;
                if (_tag == null)
                {
                    _tag = new GUIStyle(GUI.skin.label) { fontSize = 15, fontStyle = FontStyle.Bold, alignment = TextAnchor.LowerCenter };
                    _tag.normal.textColor = new Color(1f, 0.75f, 0.2f);
                }
                string name = (string)_latest["n"] ?? "";
                var shadow = new GUIStyle(_tag); shadow.normal.textColor = Color.black;
                var r = new Rect(s.x - 100, Screen.height - s.y - 44, 200, 46);
                GUI.Label(new Rect(r.x + 1, r.y + 1, r.width, r.height), name + "\n▼", shadow);
                GUI.Label(r, name + "\n▼", _tag);
            }
            catch (Exception ex) { Guard.Report("PartnerView.OnGUI", ex); }
        }
    }
}
