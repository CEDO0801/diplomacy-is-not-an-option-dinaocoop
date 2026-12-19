"""Experiment (single copy A, no co-op, puppet-mode systems off like a guest): which step of the rejoin crashes?
Usage: exp_rejoin_crash.py <step>   step = kill | disable | spawn"""
import sys
import time

from common import boot

SIMS = ("FightGroup PathFindingGroup ResourceDeliveryGroup ResourceProducingGroup LoiteringSystem UnitCollisionSystem "
        "EnemiesSpawnerSystem WavesTrackSystem WavesSpawnSystem PeoplePopulationSystem UndeadPopulationSystem ArmyTrainingSystem "
        "ArmyUndeadTrainingSystem DeadProcessor HealthTrackSystem SquadsSystem ZombieSystem CaravanSystem AnimalsBoidsSimulationSystem "
        "AnimalsSimpleSimulationSystem EnemyCitizenSimulationSystem WorkersDistributionSystem DisastersSystem MeteoriteSystem "
        "DeadlyColdSystem DiseaseTrackingSystem DroughtAndPestilenceSystem TombstonesSystem SummonSpellSystem SpellEffectSystem "
        "UnitsFightStateSwitchSystem PickableResourceSystem SarangaRitualsSystem UndeadCitizensConvertSystem FoodConsumingSystem")
step = sys.argv[1]
a = boot(47811, "test 1")
time.sleep(2)
print("systems off:", len(a.cmd(f"sys off {SIMS}").get("result", "").split()), flush=True)
if step == "kill":
    print("killcat citizen", a.cmd("killcat citizen"), "animal", a.cmd("killcat animal"), flush=True)
elif step == "disable":
    print("disablecat citizen", a.cmd("disablecat citizen"), "animal", a.cmd("disablecat animal"), flush=True)
elif step == "spawn":
    print("spawncat citizen", a.cmd("spawncat citizen 20"), "animal", a.cmd("spawncat animal 5"), flush=True)
elif step == "spawnstatic":
    print("spawncat enemystatic", a.cmd("spawncat enemystatic 1"), flush=True)
for i in range(4):
    time.sleep(3)
    print("alive, frame", a.cmd("status").get("frame"), flush=True)
print("no crash")
