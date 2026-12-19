"""0.2.9 playtest #14 diagnosis: storage resource stacks (ResourceStack children, OnStorage) on host vs guest."""
import sys, time
from start_pair import start
save = sys.argv[1] if len(sys.argv) > 1 else "sandbox owner"
a, b = start(save)
def n(d, t): return len(d.cmd(f"find {t} 5000").get("ids", "").split())
for t in ("StoneStorage", "WoodStorage", "ResourceStack", "OnStorage", "ResourceStackRefreshTrigger"):
    print(t, "host", n(a, t), "guest", n(b, t))
for st in ("StoneStorage", "WoodStorage"):
    for i in a.cmd(f"find {st} 5").get("ids", "").split(): a.cmd(f"set {i} {st} stored 300")
time.sleep(8)
print("after filling host storages:")
for t in ("ResourceStack", "OnStorage", "ResourceStackRefreshTrigger"):
    print(t, "host", n(a, t), "guest", n(b, t))
print("guest disabled systems:", b.cmd("sys list").get("r", b.cmd("sys list"))[:900] if False else str(b.cmd("sys list"))[:900])
