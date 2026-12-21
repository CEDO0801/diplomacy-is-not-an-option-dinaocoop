using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using HarmonyLib;
using DinaoCoop.Json;
using Unity.Collections;
using Unity.Entities;
using ObjectId = Door407.DOTS.Core.Runtime.Components.ObjectId;
using Unity.Mathematics;
using DeathRay = Components.RawComponents.DeathRay;

namespace DinaoCoop
{
    /// <summary>
    /// Magic (playtest 2026-11-29 #16: the guest's spell ran only on the guest: its resource went down there, nothing
    /// was summoned). Choosing a spell and aiming stay local; the cast goes to the host (spell type and ground
    /// position), which chooses and casts it there. The host's input is told the guest's ground position meanwhile,
    /// because the spell system takes the target from the mouse, not from the command.
    /// </summary>
    internal static class SpellSync
    {
        public static readonly ConcurrentQueue<JObject> Incoming = new ConcurrentQueue<JObject>();
        // 0.4.0: Ecs.Query follows the world itself (no per-world EntityQuery)
        private static Ecs.Query _cast, _target;
        public static readonly ConcurrentQueue<string> RayMessages = new ConcurrentQueue<string>();
        /// <summary>Guest: its ray runs on the host; the display follows the guest's own mouse.</summary>
        public static bool MyRay, MyRayFixed;
        private static float _myRayAt;
        private static Ecs.Query _cancel;
        private static int _cancelLocal;

        private static void Init(EntityManager em)
        {
            _cast ??= new Ecs.Query(Ecs.RO<Components.Commands.SpellCommands.SpellCastCommand>());
            _target ??= new Ecs.Query(Ecs.RO<Components.SingletonComponents.SpellCastSingleton>());
        }

        public static void GuestCapture(EntityManager em)
        {
            if (!GuestPuppetSystem.Active || !Features.On("spells")) return;
            Init(em);
            TickMyRay(em);
            if (!_cast.Any(em)) return;
            var type = Il2CppSystems.GameStateSystems.GameState.CommonState.activeSpellType;
            if (type == Utility.EnumsStorage.SpellType.None)
            {
                var te = _target.Single(em);
                if (te.m_RawData != 0) type = Ecs.Get<Components.SingletonComponents.SpellCastSingleton>(em, te).spellType;
            }
            var g = Il2CppSystems.InputSystems.PlayerInputSystem.PlayerInputState.groundPosition;
            Ecs.Destroy(em, _cast);
            if (type == Utility.EnumsStorage.SpellType.None) { Plugin.Write("guest spell cast without a type: dropped"); return; }
            if (type == Utility.EnumsStorage.SpellType.DeathRay)
            {
                if (MyRay)
                {
                    // second click: the ray stays where it is, as in the game
                    MyRayFixed = true;
                    _cancelLocal = 2;
                    Plugin.Net.Send("{\"t\":\"rayfix\"}");
                    return;
                }
                MyRay = true; MyRayFixed = false; _myRayAt = UnityEngine.Time.realtimeSinceStartup;
            }
            var msg = new JObject { ["t"] = "spell", ["type"] = (int)type, ["x"] = g.x, ["z"] = g.y };
            Plugin.Net.Send(Replay.Line(msg));
            Plugin.Write($"guest -> host spell: {Replay.Line(msg)}");
            // the guest keeps aiming, as in the game (playtest 2026-11-29 #8: only one cast per selection)
        }

        private static void TickMyRay(EntityManager em)
        {
            while (RayMessages.TryDequeue(out var m))
                if (m == "rayend" && MyRay) { MyRay = false; if (!MyRayFixed) _cancelLocal = 2; }
            if (MyRay && UnityEngine.Time.realtimeSinceStartup - _myRayAt > 60f) MyRay = false;
            _cancel ??= new Ecs.Query(Ecs.RO<Components.Commands.SpellCommands.SpellCancelCommand>());
            if (_cancelLocal > 0)
            {
                // the game ends the aiming together with the ray
                if (--_cancelLocal == 0 && !_cancel.Any(em)) GuestCaptureSystem.LocalCmd<Components.Commands.SpellCommands.SpellCancelCommand>(em, null, null);
                return;
            }
            if (MyRay && _cancel.Any(em))
            {
                MyRay = false;
                Plugin.Net.Send("{\"t\":\"raystop\"}");
                VfxMirror.HideOwn(em);
                Plugin.Write("guest ray stopped");
            }
        }

        /// <summary>Host, after the input handler: the guest's running ray.</summary>
        public static void HostTick(EntityManager em)
        {
            GuestCast.HostTick(em);
            GuestRay.HostTick(em);
        }
    }

    [HarmonyPatch(typeof(Il2CppSystems.InputSystems.PlayerInputSystem), "OnUpdate")]
    internal static class GroundOverridePatch
    {
        public static float2 RealGround; // this player's own mouse, also while a guest command is replayed

        private static void Postfix()
        {
            RealGround = Il2CppSystems.InputSystems.PlayerInputSystem.PlayerInputState.groundPosition;
            PingView.AfterInput(RealGround, Il2CppSystems.InputSystems.PlayerInputSystem.PlayerInputState.isOverGui, Il2CppSystems.InputSystems.PlayerInputSystem.PlayerInputState.isOverMinimap);
            // 0.4.0: PlayerInputState is a static property (struct): copy, change, assign back
            var st = Il2CppSystems.InputSystems.PlayerInputSystem.PlayerInputState;
            bool dirty = false;
            if (PingView.Blocks && Replay.GroundOverride == null) { st.isOverGui = true; dirty = true; }
            // 0.4.7: the middle button is the game's camera rotation (mouse delta); while the ping wheel is open the mouse
            // picks a direction and the camera stays still
            if (PingView.WheelOpen) { st.mouseDelta = float2.zero; dirty = true; }
            if (Replay.ShiftOverride) { st.isShiftPress = true; dirty = true; }
            if (Replay.GroundOverride != null)
            {
                st.groundPosition = Replay.GroundOverride.Value;
                st.isOverGui = false;
                dirty = true;
            }
            if (dirty) Il2CppSystems.InputSystems.PlayerInputSystem.PlayerInputState = st;
        }
    }

    /// <summary>Host: while a guest command borrows the selection, the rally flag and its line do not flash up
    /// (playtest 2026-11-30 #8).</summary>
    [HarmonyPatch(typeof(Il2CppSystems.UnitTrainerFlagSystem), "OnUpdateSimulation")]
    internal static class FlagFlashPatch
    {
        private static bool Prefix() => Plugin.Role != Role.Host || !Replay.Holding || Replay.HoldingFlag;
    }

    /// <summary>Guest: the host's game refused a building.</summary>
    internal static class GuestNotice
    {
        public static volatile bool Pending;

        public static void Tick()
        {
            if (!Pending) return;
            Pending = false;
            try { UI.New.UIViewManager.ShowWarningMessage(Txt.HostCannotBuild.S, false, new Il2CppSystem.Nullable<float>()); }
            catch (Exception ex) { Plugin.Write($"notice: {ex.Message}"); }
        }
    }

    /// <summary>The game's construction system state. 0.4.0: the interop exposes the private fields as properties
    /// (AccessTools.Field found nothing there), so they are read directly.</summary>
    internal static class BuildState
    {
        public static string Last = "";

        private static Il2CppSystems.ConstructionSystems.ConstructionSystem Sys(World w) =>
            // like TowerSync.GuestTick: the managed system by Il2Cpp type, then TryCast (no generic system lookup)
            w?.GetExistingSystemManaged(Il2CppInterop.Runtime.Il2CppType.Of<Il2CppSystems.ConstructionSystems.ConstructionSystem>())
                ?.TryCast<Il2CppSystems.ConstructionSystems.ConstructionSystem>();

        /// <summary>The preview stands where it may be built and the resources suffice (as the game itself judges it).</summary>
        public static bool Allowed(World w)
        {
            var sys = Sys(w);
            if (sys == null) return true;
            var a = sys._constructionIsAllowed;
            var r = sys._resourceEnough;
            Last = $"place {(a.IsCreated ? a.Value.ToString() : "?")}, resources {(r.IsCreated ? r.Value.ToString() : "?")}";
            return (!a.IsCreated || a.Value) && (!r.IsCreated || r.Value);
        }

        public static Entity FarmEntity(World w)
        {
            var sys = Sys(w);
            return sys == null ? Entity.Null : sys._constructionFarmEntity;
        }

        /// <summary>The preview entity that follows the mouse (Null when not placing).</summary>
        public static Entity CurrentEntity(World w)
        {
            var sys = Sys(w);
            if (sys == null) return Entity.Null;
            var e = sys._constructionEntity;
            return e.m_RawData != 0 && Ecs.Exists(w.EntityManager, e) ? e : Entity.Null;
        }

        /// <summary>What this player is placing (object id), -1 if not in build mode.</summary>
        public static int CurrentObject(World w)
        {
            var sys = Sys(w);
            if (sys == null) return -1;
            var e = sys._constructionEntity;
            return e.m_RawData != 0 && Ecs.Exists(w.EntityManager, e) ? sys._buildingObjectId.value : -1;
        }
    }
}
