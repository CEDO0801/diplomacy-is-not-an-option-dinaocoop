using System;
using System.Collections.Generic;
using Components.RawComponents;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using Unity.Collections;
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
            em.CompleteAllJobs();
            while (SpellSync.Incoming.TryDequeue(out var m)) Cast(em, m);
        }

        private static bool Free()
        {
            var s = Systems.GameStateSystems.GameState.Settings;
            return s.missionConfiguration.type == ScriptableObjectDefinitions.MissionConfiguration.MissionType.Sandbox
                && s.sandboxOverride.HasValue && s.sandboxOverride.Value.cheats.freeSpells;
        }

        private static void Cast(EntityManager em, JObject m)
        {
            var type = (Utility.EnumsStorage.SpellType)(int)m["type"];
            var ground = new float3((float)m["x"], 0, (float)m["z"]);
            var data = Systems.GameStateSystems.GameState.Settings.globalSettings.data;
            var summon = Systems.GameStateSystems.GameState.CurrentSummonSpellData;
            int cost, target;
            float radius;
            switch (type)
            {
                case Utility.EnumsStorage.SpellType.Meteorite: cost = data.meteoriteSpellData.meteoriteCost; target = data.meteoriteSpellData.meteoriteFinalTarget; radius = data.meteoriteSpellData.meteoriteRadius; break;
                case Utility.EnumsStorage.SpellType.Heal: cost = data.healSpellData.healCost; target = data.healSpellData.healFinalTarget; radius = data.healSpellData.healRadius; break;
                case Utility.EnumsStorage.SpellType.Summon: cost = summon.summonCost; target = summon.summonFinalTarget; radius = summon.summonRadiusPerUnitFactor * math.sqrt(SummonCount(em)); break;
                case Utility.EnumsStorage.SpellType.DeathRay: cost = data.deathRaySpellData.deathRayCost; target = 0; radius = data.deathRaySpellData.deathRayRadius; break;
                default: Plugin.Write($"guest spell {type}: not supported in co-op"); return;
            }
            if (type == Utility.EnumsStorage.SpellType.DeathRay && GuestRay.Active) { Plugin.Write("guest ray: one is still running"); return; }
            // pay: the soul count directly, as the game's own job changes it. (Its CheckAndSpentResources needs containers that
            // exist only after the host itself has aimed once: the host crashed in the resource job without them.)
            int price = Free() ? 0 : cost;
            var sq = em.CreateEntityQuery(ComponentType.ReadWrite<CurrentSouls>());
            bool ok = sq.CalculateEntityCount() == 1;
            if (ok)
            {
                var souls = sq.GetSingleton<CurrentSouls>();
                ok = souls.CurrentAmount() >= price;
                if (ok && price > 0)
                {
                    souls.DecreaseAmount(price);
                    em.SetComponentData(sq.GetSingletonEntity(), souls);
                    Systems.GameStateSystems.GameStateUpdateTasksUtility.UpdateGameState(em, Systems.GameStateSystems.GameStateUpdateTaskType.Resources);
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
                    em.SetComponentData(em.Instantiate(Prefab(data.meteoriteSpellData.meteorite)), new Translation { Value = start });
                    Sound(em, Audio.NotificationAudioEventType.Meteorite);
                    break;
                case Utility.EnumsStorage.SpellType.Heal:
                    em.AddComponentData(em.CreateEntity(), new SpellEffect { SpellType = type, targetPosition = ground });
                    Sound(em, Audio.NotificationAudioEventType.Heal);
                    break;
                case Utility.EnumsStorage.SpellType.Summon:
                    em.AddComponentData(em.CreateEntity(), new SummonSpell { remainingCount = SummonCount(em), position = ground, timeForNextSummon = 0 });
                    Sound(em, Audio.NotificationAudioEventType.Summon);
                    break;
                case Utility.EnumsStorage.SpellType.DeathRay:
                    var ray = em.Instantiate(Prefab(data.deathRaySpellData.deathRayFlash));
                    em.SetComponentData(ray, new Translation { Value = ground });
                    GuestRay.Start(em, ray, ground, data.deathRaySpellData.deathRayTime);
                    break;
            }
            if (target != 0)
            {
                // the burnt-in target on the ground
                var t = em.Instantiate(Prefab(target));
                em.SetComponentData(t, new Translation { Value = ground });
                em.AddComponentData(t, new Scale { Value = radius / 13f });
                em.AddComponentData(t, new ShaderStartTime { Value = Now(em) });
            }
        }

        private static Entity Prefab(int id) => Systems.GameStateSystems.GameState.PrefabsMap[id];

        private static void Sound(EntityManager em, Audio.NotificationAudioEventType type) =>
            em.AddComponentData(em.CreateEntity(), new PlayNotificationAudioTask { audioEventTypeType = type });

        private static float Now(EntityManager em)
        {
            var q = em.CreateEntityQuery(ComponentType.ReadOnly<Components.SingletonComponents.CurrentSessionTimeSingleton>());
            return q.CalculateEntityCount() == 1 ? q.GetSingleton<Components.SingletonComponents.CurrentSessionTimeSingleton>().elapsedTime : 0f;
        }

        private static int SummonCount(EntityManager em)
        {
            var q = em.CreateEntityQuery(ComponentType.ReadOnly<Components.SingletonComponents.SpellsSettingSingleton>());
            return q.CalculateEntityCount() == 1 ? q.GetSingleton<Components.SingletonComponents.SpellsSettingSingleton>().summonCount : Systems.GameStateSystems.GameState.CurrentSummonSpellData.summonCount;
        }
    }
}
