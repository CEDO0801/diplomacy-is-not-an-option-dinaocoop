"""Experiment (single copy A, already in a game): switch the guest's 35 sim systems off like puppet mode, then spawn
an arrow from its prefab (and variants). Which step crashes the game?  Usage: exp_arrow_puppet.py <prefab idx:ver> <variant>
variant: plain | stuck (add ProjectileStuckData, remove ProjectileFlyData)"""
import sys
import time

from drv import Driver

SIMS = ("FightGroup PathFindingGroup ResourceDeliveryGroup ResourceProducingGroup LoiteringSystem UnitCollisionSystem "
        "EnemiesSpawnerSystem WavesTrackSystem WavesSpawnSystem PeoplePopulationSystem UndeadPopulationSystem ArmyTrainingSystem "
        "ArmyUndeadTrainingSystem DeadProcessor HealthTrackSystem SquadsSystem ZombieSystem CaravanSystem AnimalsBoidsSimulationSystem "
        "AnimalsSimpleSimulationSystem EnemyCitizenSimulationSystem WorkersDistributionSystem DisastersSystem MeteoriteSystem "
        "DeadlyColdSystem DiseaseTrackingSystem DroughtAndPestilenceSystem TombstonesSystem SummonSpellSystem SpellEffectSystem "
        "UnitsFightStateSwitchSystem PickableResourceSystem SarangaRitualsSystem UndeadCitizensConvertSystem FoodConsumingSystem")
a = Driver(47811)
prefab, variant = sys.argv[1], sys.argv[2] if len(sys.argv) > 2 else "plain"
print("systems off:", len(a.cmd(f"sys off {SIMS}").get("result", "").split()))
a.cmd("timecmd 3")
time.sleep(1)
r = a.cmd(f"spawn {prefab} 0 5 0")
print("spawned", r)
time.sleep(3)
print("alive after 3 s:", a.cmd("status").get("frame"))
