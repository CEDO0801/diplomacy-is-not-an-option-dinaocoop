using System;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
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
    [HarmonyPatch(typeof(Il2CppSystems.InputSystems.PlayerInputSystem), "OnUpdate")]
    public static class CameraDragPatch
    {
        private static Vector3? _pressAt;
        private static Vector3 _last;
        private static bool _dragging;
        // 0.4.0: cached raw queries (follow a new world by themselves), built on first use
        private static Ecs.Query _previews, _selected, _root;
        public static int Frames; // test: how many frames panned
        public static Func<int, bool> Button = Inp.GetMouseButton; // the test driver puts its virtual mouse here
        public static Func<Vector3> Position = () => Inp.mousePosition;

        /// <summary>0.4.0: GetExistingSystem&lt;T&gt; returns a SystemHandle now, the managed system comes from
        /// GetExistingSystemManaged (same way as Mirror.cs).</summary>
        private static Il2CppSystems.CameraControllerSystem Cam(World w) =>
            w.GetExistingSystemManaged(Il2CppType.Of<Il2CppSystems.CameraControllerSystem>())?.TryCast<Il2CppSystems.CameraControllerSystem>();

        /// <summary>Like the game's instant camera move: stop following a unit, set the position at once.
        /// 0.4.0: SetCameraPosition(float3, Entity, bool), the transform argument is gone; _followEntity is a property.</summary>
        private static void MoveTo(Il2CppSystems.CameraControllerSystem cam, Entity root, float3 pos)
        {
            cam._followEntity = Entity.Null;
            cam.SetCameraPosition(pos, root, true);
        }

        // Alt + right drag (owner's wish 2026-12-07, feature "altdrag"): pans even with units or buildings selected or in
        // build mode. Alt must be held when the right button goes down; until it is released the game does not see the
        // right button at all (no move order, formation, rally point or build cancel), see AltDragKeyPatch.
        public static Func<bool> Alt = () => Inp.GetKey(KeyCode.LeftAlt) || Inp.GetKey(KeyCode.RightAlt);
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

        private static void Postfix(Il2CppSystems.InputSystems.PlayerInputSystem __instance)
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
                var at = SmoothDamp(Vector2.zero, new Vector2(_rest.x, _rest.y), ref _speed, 0.07f, float.PositiveInfinity, Mathf.Max(Time.unscaledDeltaTime, 0.0005f));
                var step = new float2(at.x, at.y);
                _rest -= step;
                var cam = Cam(__instance.World);
                if (cam == null) return;
                var em = __instance.EntityManager;
                var root = RootOf(em);
                if (root == Entity.Null) return;
                var t = Ecs.Get<LocalTransform>(em, root);
                MoveTo(cam, root, t.Position + new float3(step.x, 0, step.y));
                Frames++;
            }
            catch (Exception ex) { Guard.Report("CameraDrag", ex); }
        }

        private static float2 _rest;
        private static Vector2 _speed;

        /// <summary>The camera root (exactly one), or Entity.Null.</summary>
        private static Entity RootOf(EntityManager em)
        {
            _root ??= new Ecs.Query(Ecs.RO<Components.MainCameraRoot>(), Ecs.RW<LocalTransform>());
            return _root.Single(em);
        }

        /// <summary>Camera to a place on the map (a click on the partner's ping).</summary>
        public static void JumpTo(World w, float2 pos)
        {
            var cam = Cam(w);
            if (cam == null) return;
            var em = w.EntityManager;
            var root = RootOf(em);
            if (root == Entity.Null) return;
            var t = Ecs.Get<LocalTransform>(em, root);
            _rest = float2.zero; _speed = Vector2.zero;
            MoveTo(cam, root, new float3(pos.x, t.Position.y, pos.y));
        }

        /// <summary>Unity's Vector2.SmoothDamp (critically damped spring, Unity docs / Game Programming Gems 4,
        /// 1.10), written out because the interop has no Vector2.SmoothDamp.</summary>
        private static Vector2 SmoothDamp(Vector2 current, Vector2 target, ref Vector2 velocity, float smoothTime, float maxSpeed, float dt)
        {
            smoothTime = Math.Max(0.0001f, smoothTime);
            float omega = 2f / smoothTime;
            float x = omega * dt;
            float exp = 1f / (1f + x + 0.48f * x * x + 0.235f * x * x * x);
            float cx = current.x - target.x, cy = current.y - target.y;
            float maxChange = maxSpeed * smoothTime, sq = cx * cx + cy * cy;
            if (sq > maxChange * maxChange) { float m = (float)Math.Sqrt(sq); cx = cx / m * maxChange; cy = cy / m * maxChange; }
            float tx = current.x - cx, ty = current.y - cy; // target after the speed clamp
            float tempX = (velocity.x + omega * cx) * dt, tempY = (velocity.y + omega * cy) * dt;
            float vx = (velocity.x - omega * tempX) * exp, vy = (velocity.y - omega * tempY) * exp;
            float ox = tx + (cx + tempX) * exp, oy = ty + (cy + tempY) * exp;
            // no overshoot past the original target
            if ((target.x - current.x) * (ox - target.x) + (target.y - current.y) * (oy - target.y) > 0)
            {
                ox = target.x; oy = target.y;
                vx = 0; vy = 0; // (output - target) / dt
            }
            velocity = new Vector2(vx, vy);
            return new Vector2(ox, oy);
        }

        private static bool Ground(Vector3 screen, out Vector3 hit)
        {
            hit = new Vector3();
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
            var em = w.EntityManager;
            _previews ??= new Ecs.Query(Ecs.RO<Components.RawComponents.CurrentBuildingForConstruction>());
            if (_previews.Any(em)) return false;
            _selected ??= new Ecs.Query(Ecs.RO<Components.RawComponents.Selected>()); // own: Commands.Selected is made only in Commands.Init
            var selected = _selected.Entities(em);
            if (selected.Length == 0) return true;
            // a selected building (no barracks: right click sets its rally point) does not need the right button
            // (playtest 2026-12-01 #12: the host "could not drag" while paused)
            // 0.4.0: BuildingBase and UnitTrainer hold blob references (not blittable): BuildingBase via its mirror
            // BuildingBaseM from Comp.cs, UnitTrainer by TiOf (Has only, no data read)
            var trainer = Ecs.TiOf<Components.UnitTrainer>();
            foreach (var e in selected)
                if (!Ecs.Has<BuildingBaseM>(em, e) || Ecs.Has(em, e, trainer)) return false;
            return true;
        }
    }

    /// <summary>While an Alt + right drag runs, the game's own reading of the right mouse button returns false.</summary>
    [HarmonyPatch(typeof(Il2CppSystems.InputSystems.PlayerInputSystem), "GetKey")]
    public static class AltDragKeyPatch
    {
        public static int Swallowed; // test: right button reads hidden from the game
        private static void Postfix(Il2CppSystems.InputSystems.Raw.RawKeyBinding rawKeyBinding, ref bool __result)
        {
            if (__result && CameraDragPatch.AltHold && (int)rawKeyBinding.sourceType == 2 && rawKeyBinding.buttonId == 1)
            { __result = false; Swallowed++; }
        }
    }
}
