using ObjectId = Door407.DOTS.Core.Runtime.Components.ObjectId;
using System;
using System.Collections.Generic;
using Components.RawComponents;
using HarmonyLib;
using DinaoCoop.Json;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Transforms;

namespace DinaoCoop
{
    /// <summary>
    /// Host: a guest's spell, made exactly like the game makes it after the click (SpellTargetSystem.ProcessSpellTarget):
    /// the price is paid by the game's own code, then the same things are created. Until 0.2.8 the host's own spell choice
    /// was borrowed for it: refused whenever the host's game did not allow a choice at that moment (its own ray, a window,
    /// "targets 0" in the log of 2026-12-01: the guest's laser simply did not come), and the host's circle went away.
    /// </summary>
    internal static class GuestCast
    {
        /// <summary>From HostApplySystem, every frame: the game's spell system itself only runs while the host aims.</summary>
        public static void HostTick(EntityManager em)
        {
            if (SpellSync.Incoming.IsEmpty) return;
            Ecs.CompleteAllJobs(em);
            while (SpellSync.Incoming.TryDequeue(out var m)) Cast(em, m);
        }

        private static bool Free()
        {
            var s = Il2CppSystems.GameStateSystems.GameState.Settings;
            return s.missionConfiguration.type == ScriptableObjectDefinitions.MissionConfiguration.MissionType.Sandbox
                && SandboxRaw.SpellsFree(s);
        }

        private static void Cast(EntityManager em, JObject m)
        {
            var type = (Utility.EnumsStorage.SpellType)(int)m["type"];
            var ground = new float3((float)m["x"], 0, (float)m["z"]);
            var data = Il2CppSystems.GameStateSystems.GameState.Settings.globalSettings.data;
            var summon = Il2CppSystems.GameStateSystems.GameState.CurrentSummonSpellData;
            int cost;
            var target = new ObjectId(); // 0.4.0: the spell settings name prefabs by ObjectId
            float radius;
            switch (type)
            {
                case Utility.EnumsStorage.SpellType.Meteorite: cost = data.meteoriteSpellData.meteoriteCost; target = data.meteoriteSpellData.meteoriteFinalTarget; radius = data.meteoriteSpellData.meteoriteRadius; break;
                case Utility.EnumsStorage.SpellType.Heal: cost = data.healSpellData.healCost; target = data.healSpellData.healFinalTarget; radius = data.healSpellData.healRadius; break;
                case Utility.EnumsStorage.SpellType.Summon: cost = summon.summonCost; target = summon.summonFinalTarget; radius = summon.summonRadiusPerUnitFactor * math.sqrt(SummonCount(em)); break;
                case Utility.EnumsStorage.SpellType.DeathRay: cost = data.deathRaySpellData.deathRayCost; radius = data.deathRaySpellData.deathRayRadius; break;
                default: Plugin.Write($"guest spell {type}: not supported in co-op"); return;
            }
            if (type == Utility.EnumsStorage.SpellType.DeathRay && GuestRay.Active) { Plugin.Write("guest ray: one is still running"); return; }
            // pay: the soul count directly, as the game's own job changes it. (Its CheckAndSpentResources needs containers that
            // exist only after the host itself has aimed once: the host crashed in the resource job without them.)
            bool free;
            try { free = Free(); }
            catch (Exception x) { Plugin.Write($"guest spell {type}: sandbox check failed ({x.Message}), cast dropped"); return; }
            int price = free ? 0 : cost;
            var soulsE = Ecs.SingletonEntity<CurrentSouls>(em);
            bool ok = soulsE.m_RawData != 0;
            if (ok)
            {
                var souls = Ecs.Get<CurrentSouls>(em, soulsE);
                ok = souls.CurrentAmount() >= price;
                if (ok && price > 0)
                {
                    souls.DecreaseAmount(price);
                    Ecs.Set(em, soulsE, souls);
                    Il2CppSystems.GameStateSystems.GameStateUpdateTasksUtility.UpdateGameState(em, Il2CppSystems.GameStateSystems.GameStateUpdateTaskType.Resources);
                }
            }
            Plugin.Write($"guest spell {type} at {ground.x:F1},{ground.z:F1}: {(ok ? "cast" : "not enough souls")}");
            if (!ok)
            {
                if (type == Utility.EnumsStorage.SpellType.DeathRay) Plugin.Net.Send("{\"t\":\"rayend\"}");
                return;
            }
            switch (type)
            {
                case Utility.EnumsStorage.SpellType.Meteorite:
                    var v = data.meteoriteSpellData.meteoriteSpeed;
                    var start = ground - v * (data.meteoriteSpellData.meteoriteHeight / math.dot(math.normalizesafe(v), math.down()) / math.length(v));
                    GuestRay.SetPos(em, Ecs.Instantiate(em, Prefab(data.meteoriteSpellData.meteorite)), start);
                    Sound(em, Audio.NotificationAudioEventType.Meteorite);
                    break;
                case Utility.EnumsStorage.SpellType.Heal:
                    Ecs.Add(em, Ecs.Create(em), new SpellEffect { SpellType = type, targetPosition = ground });
                    Sound(em, Audio.NotificationAudioEventType.Heal);
                    break;
                case Utility.EnumsStorage.SpellType.Summon:
                    Ecs.Add(em, Ecs.Create(em), new SummonSpell { remainingCount = SummonCount(em), position = ground, timeForNextSummon = 0 });
                    Sound(em, Audio.NotificationAudioEventType.Summon);
                    break;
                case Utility.EnumsStorage.SpellType.DeathRay:
                    var ray = Ecs.Instantiate(em, Prefab(data.deathRaySpellData.deathRayFlash));
                    GuestRay.SetPos(em, ray, ground);
                    GuestRay.Start(em, ray, ground, data.deathRaySpellData.deathRayTime);
                    break;
            }
            if (target.value != 0)
            {
                // the burnt-in target on the ground; scale in the same LocalTransform (was an added Scale component)
                var t = Ecs.Instantiate(em, Prefab(target));
                GuestRay.SetPos(em, t, ground);
                var lt = Ecs.Get<LocalTransform>(em, t);
                lt.Scale = radius / 13f;
                Ecs.Set(em, t, lt);
                Ecs.Add(em, t, new ShaderStartTime { Value = Now(em) });
            }
        }

        private static Entity Prefab(ObjectId id) => Il2CppSystems.GameStateSystems.GameState.PrefabsMap[id];

        private static void Sound(EntityManager em, Audio.NotificationAudioEventType type) =>
            Ecs.Add(em, Ecs.Create(em), new PlayNotificationAudioTask { audioEventTypeType = type });

        private static float Now(EntityManager em)
        {
            return Ecs.TryGetSingleton<Components.SingletonComponents.CurrentSessionTimeSingleton>(em, out var st) ? st.elapsedTime : 0f;
        }

        private static int SummonCount(EntityManager em)
        {
            return Ecs.TryGetSingleton<Components.SingletonComponents.SpellsSettingSingleton>(em, out var ss) ? ss.summonCount : Il2CppSystems.GameStateSystems.GameState.CurrentSummonSpellData.summonCount;
        }
    }
}
