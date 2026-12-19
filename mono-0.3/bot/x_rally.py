import time
from drv import wait_port
from place import pos
a,b=wait_port(47811,20),wait_port(47812,20)
def val(d,e,c): return d.cmd(f"get {e} {c}").get("value","")
g=[i for i in b.cmd("find UnitTrainer 20")["ids"].split()][0]; p=pos(b,g)
h=[i for i in a.cmd("find UnitTrainer 20")["ids"].split()][0]
print(g,h,p,pos(a,h))
b.cmd(f"tag {g} + Selected"); time.sleep(1)
for dx,dz in ((10,0),(-12,0),(0,12),(0,-12),(-25,-20)):
    b.cmd(f"cmd UnitTrainerFlagSetCommand pos {p[0]+dx:.1f} {p[1]+dz:.1f} late"); time.sleep(2)
    print(dx,dz, val(a,h,"UnitTrainer")[-45:], "|", val(b,g,"UnitTrainer")[-45:])
a.cmd("timecmd 0"); time.sleep(1)
for _ in range(5): b.cmd("cmd UnitTrainCommand param 66 late"); time.sleep(.8)
def q(): return a.cmd(f"queue {h}").get("queue"), b.cmd(f"queue {g}").get("queue")
time.sleep(1.5); print("queue", q())
for par in (0,1,66):
    b.cmd(f"cmd UnitTrainCancelCommand param {par} late"); time.sleep(2); print("cancel",par,q())
b.cmd(f"tag {g} - Selected"); a.cmd("timecmd 3")
