using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using Unity.Entities;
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
        private static EntityQuery _cast, _target;
        private static World _world;
        public static readonly ConcurrentQueue<string> RayMessages = new ConcurrentQueue<string>();
        /// <summary>Guest: its ray runs on the host; the display follows the guest's own mouse.</summary>
        public static bool MyRay, MyRayFixed;
        private static float _myRayAt;
        private static EntityQuery _cancel;
        private static int _cancelLocal;

        private static void Init(EntityManager em)
        {
            if (_world == em.World) return;
            _world = em.World;
            _cast = em.CreateEntityQuery(ComponentType.ReadOnly<Components.Commands.SpellCommands.SpellCastCommand>());
            _target = em.CreateEntityQuery(ComponentType.ReadOnly<Components.SingletonComponents.SpellCastSingleton>());
        }

        public static void GuestCapture(EntityManager em)
        {
            if (!GuestPuppetSystem.Active || !Features.On("spells")) return;
            Init(em);
            TickMyRay(em);
            if (_cast.IsEmpty) return;
            var type = Systems.GameStateSystems.GameState.CommonState.activeSpellType;
            if (type == Utility.EnumsStorage.SpellType.None && !_target.IsEmpty) type = _target.GetSingleton<Components.SingletonComponents.SpellCastSingleton>().spellType;
            var g = Systems.InputSystems.PlayerInputSystem.PlayerInputState.groundPosition;
            em.DestroyEntity(_cast);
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
            if (_cancel == default || _cancelWorld != em.World) { _cancelWorld = em.World; _cancel = em.CreateEntityQuery(ComponentType.ReadOnly<Components.Commands.SpellCommands.SpellCancelCommand>()); }
            if (_cancelLocal > 0)
            {
                // the game ends the aiming together with the ray
                if (--_cancelLocal == 0 && _cancel.IsEmpty) GuestCaptureSystem.LocalCmd<Components.Commands.SpellCommands.SpellCancelCommand>(em, null, null);
                return;
            }
            if (MyRay && !_cancel.IsEmpty)
            {
                MyRay = false;
                Plugin.Net.Send("{\"t\":\"raystop\"}");
                VfxMirror.HideOwn(em);
                Plugin.Write("guest ray stopped");
            }
        }

        private static World _cancelWorld;

        /// <summary>Host, after the input handler: the guest's running ray.</summary>
        public static void HostTick(EntityManager em)
        {
            GuestCast.HostTick(em);
            GuestRay.HostTick(em);
        }
    }

    [HarmonyPatch(typeof(Systems.InputSystems.PlayerInputSystem), "OnUpdate")]
    internal static class GroundOverridePatch
    {
        public static float2 RealGround; // this player's own mouse, also while a guest command is replayed

        private static void Postfix()
        {
            RealGround = Systems.InputSystems.PlayerInputSystem.PlayerInputState.groundPosition;
            PingView.AfterInput(RealGround, Systems.InputSystems.PlayerInputSystem.PlayerInputState.isOverGui, Systems.InputSystems.PlayerInputSystem.PlayerInputState.isOverMinimap);
            if (PingView.Blocks && Replay.GroundOverride == null) Systems.InputSystems.PlayerInputSystem.PlayerInputState.isOverGui = true;
            if (Replay.ShiftOverride) Systems.InputSystems.PlayerInputSystem.PlayerInputState.isShiftPress = true;
            if (Replay.GroundOverride == null) return;
            Systems.InputSystems.PlayerInputSystem.PlayerInputState.groundPosition = Replay.GroundOverride.Value;
            Systems.InputSystems.PlayerInputSystem.PlayerInputState.isOverGui = false;
        }
    }

    /// <summary>Host: while a guest command borrows the selection, the rally flag and its line do not flash up
    /// (playtest 2026-11-30 #8).</summary>
    [HarmonyPatch(typeof(Systems.UnitTrainerFlagSystem), "OnUpdateSimulation")]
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
            try { AccessTools.Method(typeof(UI.New.UIViewManager), "ShowWarningMessage").Invoke(null, new object[] { "Host: hier kann nicht gebaut werden", false, null }); }
            catch (Exception ex) { Plugin.Write($"notice: {ex.Message}"); }
        }
    }

    /// <summary>The game's construction system state (private fields, read by reflection).</summary>
    internal static class BuildState
    {
        private static readonly System.Reflection.FieldInfo
            FAllowed = AccessTools.Field(typeof(Systems.ConstructionSystems.ConstructionSystem), "_constructionIsAllowed"),
            FEnough = AccessTools.Field(typeof(Systems.ConstructionSystems.ConstructionSystem), "_resourceEnough"),
            FObj = AccessTools.Field(typeof(Systems.ConstructionSystems.ConstructionSystem), "_buildingObjectId"),
            FEntity = AccessTools.Field(typeof(Systems.ConstructionSystems.ConstructionSystem), "_constructionEntity");

        public static string Last = "";

        /// <summary>The preview stands where it may be built and the resources suffice (as the game itself judges it).</summary>
        public static bool Allowed(World w)
        {
            var sys = w.GetExistingSystem<Systems.ConstructionSystems.ConstructionSystem>();
            if (sys == null) return true;
            var a = (NativeReference<bool>)FAllowed.GetValue(sys);
            var r = (NativeReference<bool>)FEnough.GetValue(sys);
            Last = $"place {(a.IsCreated ? a.Value.ToString() : "?")}, resources {(r.IsCreated ? r.Value.ToString() : "?")}";
            return (!a.IsCreated || a.Value) && (!r.IsCreated || r.Value);
        }

        private static readonly System.Reflection.FieldInfo FFarm = AccessTools.Field(typeof(Systems.ConstructionSystems.ConstructionSystem), "_constructionFarmEntity");

        public static Entity FarmEntity(World w)
        {
            var sys = w.GetExistingSystem<Systems.ConstructionSystems.ConstructionSystem>();
            return sys == null ? Entity.Null : (Entity)FFarm.GetValue(sys);
        }

        /// <summary>The preview entity that follows the mouse (Null when not placing).</summary>
        public static Entity CurrentEntity(World w)
        {
            var sys = w.GetExistingSystem<Systems.ConstructionSystems.ConstructionSystem>();
            if (sys == null) return Entity.Null;
            var e = (Entity)FEntity.GetValue(sys);
            return e != Entity.Null && w.EntityManager.Exists(e) ? e : Entity.Null;
        }

        /// <summary>What this player is placing (object id), -1 if not in build mode.</summary>
        public static int CurrentObject(World w)
        {
            var sys = w.GetExistingSystem<Systems.ConstructionSystems.ConstructionSystem>();
            if (sys == null) return -1;
            var e = (Entity)FEntity.GetValue(sys);
            return e != Entity.Null && w.EntityManager.Exists(e) ? (int)FObj.GetValue(sys) : -1;
        }
    }
}
