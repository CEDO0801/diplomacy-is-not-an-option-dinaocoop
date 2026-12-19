using System;
using HarmonyLib;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace DinaoCoop
{
    /// <summary>
    /// Owner's wish (playtest 2026-11-28 #13): hold the right mouse button and drag to move the camera, besides WASD.
    /// The ground point under the mouse stays under the mouse: every frame the camera target moves by the ground
    /// distance between the last and the current mouse position. (0.2.2 set isMiddleMousePress, which only stops the
    /// edge scrolling; 0.2.4 added the game's CameraMove action, which was choppy, playtest 2026-11-29 #9.)
    /// Only when nothing is selected and no building is being placed: with units selected a right drag sets the
    /// formation direction, in build mode the right button cancels.
    /// </summary>
    [HarmonyPatch(typeof(Systems.InputSystems.PlayerInputSystem), "OnUpdate")]
    public static class CameraDragPatch
    {
        private static Vector3? _pressAt;
        private static Vector3 _last;
        private static bool _dragging;
        private static EntityQuery _previews, _selected;
        private static World _world;
        public static int Frames; // test: how many frames panned
        public static Func<int, bool> Button = Input.GetMouseButton; // the test driver puts its virtual mouse here
        public static Func<Vector3> Position = () => Input.mousePosition;
        private static readonly System.Reflection.FieldInfo Follow = AccessTools.Field(typeof(Systems.CameraControllerSystem), "_followEntity");
        private static readonly System.Reflection.MethodInfo Move = AccessTools.Method(typeof(Systems.CameraControllerSystem), "SetCameraPosition");

        // Alt + right drag (owner's wish 2026-12-07, feature "altdrag"): pans even with units or buildings selected or in
        // build mode. Alt must be held when the right button goes down; until it is released the game does not see the
        // right button at all (no move order, formation, rally point or build cancel), see AltDragKeyPatch.
        public static Func<bool> Alt = () => Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
        public static bool AltHold;
        private static bool _wasDown;

        private static void Prefix()
        {
            try
            {
                if (Plugin.Role == Role.Off || !Features.On("camdrag") || !Features.On("altdrag")) { AltHold = false; return; }
                bool down = Button(1);
                if (down && !_wasDown) AltHold = Alt();
                if (!down) AltHold = false;
                _wasDown = down;
            }
            catch (Exception ex) { Guard.Report("CameraDragAlt", ex); }
        }

        private static void Postfix(Systems.InputSystems.PlayerInputSystem __instance)
        {
            try
            {
                if (Plugin.Role == Role.Off || !Features.On("camdrag")) return;
                if (!Button(1)) { _pressAt = null; _dragging = false; }
                else
                {
                    var mp = Position();
                    if (_pressAt == null) { _pressAt = mp; _last = mp; }
                    if (!_dragging && (mp - _pressAt.Value).magnitude > 6f && Free(__instance.World)) { _dragging = true; _last = mp; }
                    if (_dragging && mp != _last && Ground(_last, out var from) && Ground(mp, out var to))
                        _rest += new float2(from.x - to.x, from.z - to.z);
                    _last = mp;
                }
                if (math.lengthsq(_rest) < (_dragging ? 1e-6f : 4e-4f)) { _rest = float2.zero; _speed = Vector2.zero; return; }
                // glide: most of the way within a few frames, independent of the frame rate
                // (a spring instead of an exponential since 0.2.8: no jump in speed at every mouse report)
                var at = Vector2.SmoothDamp(Vector2.zero, new Vector2(_rest.x, _rest.y), ref _speed, 0.07f, Mathf.Infinity, Mathf.Max(Time.unscaledDeltaTime, 0.0005f));
                var step = new float2(at.x, at.y);
                _rest -= step;
                var cam = __instance.World.GetExistingSystem<Systems.CameraControllerSystem>();
                if (cam == null) return;
                var em = __instance.EntityManager;
                if (_rootWorld != __instance.World)
                {
                    _rootWorld = __instance.World;
                    _root = em.CreateEntityQuery(ComponentType.ReadOnly<Components.MainCameraRoot>(), ComponentType.ReadWrite<Unity.Transforms.Translation>());
                }
                if (_root.CalculateEntityCount() != 1) return;
                // like the game's instant camera move: stop following a unit, set the position at once
                var root = _root.GetSingletonEntity();
                var t = em.GetComponentData<Unity.Transforms.Translation>(root);
                Follow.SetValue(cam, Entity.Null);
                Move.Invoke(cam, new object[] { t.Value + new float3(step.x, 0, step.y), root, t, true });
                Frames++;
            }
            catch (Exception ex) { Guard.Report("CameraDrag", ex); }
        }

        private static float2 _rest;
        private static Vector2 _speed;

        /// <summary>Camera to a place on the map (a click on the partner's ping).</summary>
        public static void JumpTo(World w, float2 pos)
        {
            var cam = w.GetExistingSystem<Systems.CameraControllerSystem>();
            if (cam == null) return;
            var em = w.EntityManager;
            var q = em.CreateEntityQuery(ComponentType.ReadOnly<Components.MainCameraRoot>(), ComponentType.ReadWrite<Unity.Transforms.Translation>());
            if (q.CalculateEntityCount() != 1) return;
            var root = q.GetSingletonEntity();
            var t = em.GetComponentData<Unity.Transforms.Translation>(root);
            Follow.SetValue(cam, Entity.Null);
            _rest = float2.zero; _speed = Vector2.zero;
            Move.Invoke(cam, new object[] { new float3(pos.x, t.Value.y, pos.y), root, t, true });
        }
        private static World _rootWorld;
        private static EntityQuery _root;

        private static bool Ground(Vector3 screen, out Vector3 hit)
        {
            hit = default;
            var cam = Camera.main;
            if (cam == null) return false;
            var ray = cam.ScreenPointToRay(screen);
            if (ray.direction.y > -0.05f) return false; // at the horizon a pixel would be a kilometre
            hit = ray.origin + ray.direction * (-ray.origin.y / ray.direction.y);
            return true;
        }

        private static bool Free(World w)
        {
            if (AltHold) return true;
            if (w != _world)
            {
                _world = w;
                _previews = w.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<Components.RawComponents.CurrentBuildingForConstruction>());
                _selected = w.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<Components.RawComponents.Selected>());
            }
            if (!_previews.IsEmpty) return false;
            if (_selected.IsEmpty) return true;
            // a selected building (no barracks: right click sets its rally point) does not need the right button
            // (playtest 2026-12-01 #12: the host "could not drag" while paused)
            var em = w.EntityManager;
            using (var arr = _selected.ToEntityArray(Unity.Collections.Allocator.Temp))
                foreach (var e in arr)
                    if (!em.HasComponent<Components.BuildingBase>(e) || em.HasComponent<Components.UnitTrainer>(e)) return false;
            return true;
        }
    }

    /// <summary>While an Alt + right drag runs, the game's own reading of the right mouse button returns false.</summary>
    [HarmonyPatch(typeof(Systems.InputSystems.PlayerInputSystem), "GetKey")]
    public static class AltDragKeyPatch
    {
        public static int Swallowed; // test: right button reads hidden from the game
        private static void Postfix(Systems.InputSystems.Raw.RawKeyBinding rawKeyBinding, ref bool __result)
        {
            if (__result && CameraDragPatch.AltHold && (int)rawKeyBinding.sourceType == 2 && rawKeyBinding.buttonId == 1)
            { __result = false; Swallowed++; }
        }
    }
}
