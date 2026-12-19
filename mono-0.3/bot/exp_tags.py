"""Experiment (single copy A, no co-op): with the puppet-mode systems off, which tag change crashes the game?
Each step is followed by a 3 s alive check; the last printed step before a crash is the culprit."""
import sys
import time

from common import boot

SIMS = ("FightGroup PathFindingGroup ResourceDeliveryGroup ResourceProducingGroup LoiteringSystem UnitCollisionSystem "
        "EnemiesSpawnerSystem WavesTrackSystem WavesSpawnSystem PeoplePopulationSystem UndeadPopulationSystem ArmyTrainingSystem "
        "ArmyUndeadTrainingSystem DeadProcessor HealthTrackSystem SquadsSystem ZombieSystem CaravanSystem AnimalsBoidsSimulationSystem "
        "AnimalsSimpleSimulationSystem EnemyCitizenSimulationSystem WorkersDistributionSystem DisastersSystem MeteoriteSystem "
        "DeadlyColdSystem DiseaseTrackingSystem DroughtAndPestilenceSystem TombstonesSystem SummonSpellSystem SpellEffectSystem "
        "UnitsFightStateSwitchSystem PickableResourceSystem SarangaRitualsSystem UndeadCitizensConvertSystem FoodConsumingSystem")
ARROW_PREFAB = sys.argv[1] if len(sys.argv) > 1 else "35817:1"

a = boot(47811, "test 1")
time.sleep(2)
print("systems off:", len(a.cmd(f"sys off {SIMS}").get("result", "").split()), flush=True)
enemy = next(it.split()[5] for it in a.cmd("census")["list"].split(";") if it.startswith("enemy ") and it.split()[4] == "1")
sx, sz = next((float(it.split()[2]), float(it.split()[3])) for it in a.cmd("census")["list"].split(";") if it.startswith("citizen "))
arrow = a.cmd(f"spawn {ARROW_PREFAB} {sx} 3 {sz}").get("entity")
print("arrow spawned visible at", sx, sz, arrow, flush=True)
steps = [
    ("arrow +ProjectileStuckData", f"tag {arrow} + ProjectileStuckData"),
    ("arrow -ProjectileFlyData", f"tag {arrow} - ProjectileFlyData"),
    ("enemy +Dead", f"tag {enemy} + Dead"),
    ("enemy +DeadInProgress", f"tag {enemy} + DeadInProgress"),
    ("enemy +DeadProcessed", f"tag {enemy} + DeadProcessed"),
]
for name, cmd in steps:
    print("step:", name, a.cmd(cmd).get("ok"), flush=True)
    time.sleep(3)
    print("  alive, frame", a.cmd("status").get("frame"), flush=True)
print("no crash in any step")
