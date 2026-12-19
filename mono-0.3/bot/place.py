"""helper: guest places building `obj` near screen points; returns the new host building id (copies running)."""
import time
def ids(d): return set(d.cmd("find BuildingBase 3000")["ids"].split())
def pos(d, e):
    v = d.cmd(f"get {e} Translation").get("value", "")
    nums = [float(t) for t in v.replace("float3(", "").replace("f", "").replace(")", "").replace("Value=", "").replace(";", "").split(",")]
    return nums[0], nums[2]
def place(a, b, obj=91, spots=((620, 350), (680, 350), (620, 300), (560, 350), (700, 420), (540, 420), (500, 300), (760, 300))):
    ba = ids(a)
    for sx, sy in spots:
        b.cmd(f"cmd ConstructionSelectCommand param {obj}"); time.sleep(0.6)
        b.cmd(f"mouse {sx} {sy}"); time.sleep(0.4)
        b.click(0, sx, sy); time.sleep(1.5)
        b.click(1, sx, sy); time.sleep(1.5)
        n = ids(a) - ba
        if n:
            b.cmd("virtual off"); return list(n)[0]
    b.cmd("virtual off"); return None
