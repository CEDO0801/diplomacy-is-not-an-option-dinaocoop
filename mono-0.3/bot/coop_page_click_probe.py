"""0.3.5 (click part: no proof, see below): while the co-op page is open, clicks must not reach the game's own menu under it.
A alone, main menu, no co-op. Virtual mouse click on CAMPAIGN (Unity coordinates, y from the bottom) with the page
open -> menu unchanged; control: the same click with the page closed -> menu changes. Pure-Python PNG compare of the
left half (the DLC box at the top right animates)."""
import subprocess, time, zlib, struct
from common import until
from drv import wait_port

OUT = "D:/coop-test/dinao/logs"
def ps(cmd):
    r = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", cmd], capture_output=True, text=True)
    return (r.stdout + r.stderr).strip()

def png(path):
    data = open(path, "rb").read(); pos = 8; idat = b""; w = h = 0
    while pos < len(data):
        n, t = struct.unpack(">I4s", data[pos:pos + 8]); c = data[pos + 8:pos + 8 + n]; pos += 12 + n
        if t == b"IHDR": w, h, depth, ctype = struct.unpack(">IIBB", c[:10])
        elif t == b"IDAT": idat += c
    bpp = 4 if ctype == 6 else 3; raw = zlib.decompress(idat); stride = w * bpp; rows = []; prev = bytearray(stride); i = 0
    for _ in range(h):
        f = raw[i]; line = bytearray(raw[i + 1:i + 1 + stride]); i += 1 + stride
        for x in range(stride):
            a = line[x - bpp] if x >= bpp else 0; b = prev[x]; c = prev[x - bpp] if x >= bpp else 0
            if f == 1: line[x] = (line[x] + a) & 255
            elif f == 2: line[x] = (line[x] + b) & 255
            elif f == 3: line[x] = (line[x] + (a + b) // 2) & 255
            elif f == 4:
                p = a + b - c; pa, pb, pc = abs(p - a), abs(p - b), abs(p - c)
                line[x] = (line[x] + (a if pa <= pb and pa <= pc else b if pb <= pc else c)) & 255
        rows.append(line); prev = line
    return w, h, bpp, rows

def diff_left(p1, p2):
    w, h, bpp, r1 = png(p1); _, _, _, r2 = png(p2); d = 0
    for y in range(0, h, 4):
        for x in range(0, (w // 2) * bpp, bpp * 4):
            d += abs(r1[y][x] - r2[y][x]) + abs(r1[y][x + 1] - r2[y][x + 1])
    return d / ((h // 4) * (w // 8))

def shot(d, name): d.cmd(f"shot {OUT}/{name}.png"); time.sleep(2); return f"{OUT}/{name}.png"
def ui(d, line): return d.cmd("coopui " + line).get("result", "")

ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'"); time.sleep(4)
ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy A")
a = wait_port(47811, 180)
until(a, lambda s: s.get("scene") == "MainMenu", 150, "main menu")
time.sleep(8)
res = {}
m0 = shot(a, "click_m0")
ui(a, "page"); time.sleep(1)
st = ui(a, "state"); print("open:", st); res["blocks game menu while open"] = "page=True menublock=True" in st
a.click(0, 275, 322); time.sleep(2.5)
ui(a, "close"); time.sleep(1)
st = ui(a, "state"); print("closed:", st); res["unblocks after close"] = "page=False menublock=False" in st
m1 = shot(a, "click_m1")
d1 = diff_left(m0, m1); print(f"diff after click through the page: {d1:.1f}")
a.click(0, 275, 322); time.sleep(2.5)
m2 = shot(a, "click_m2")
d2 = diff_left(m0, m2); print(f"diff after the same click without the page (control): {d2:.1f}")
# 2026-12-09: the control fails too (the virtual mouse does not reach the game's uGUI menu at all, hover neither),
# so the click-through itself is NOT tested here; only the EventSystem switch above counts.
print("info only, no proof: virtual mouse does not drive the uGUI menu")
for k, v in res.items(): print(("PASS " if v else "FAIL ") + k)
print(f"{'PASS' if all(res.values()) else 'FAIL'} {sum(res.values())}/{len(res)}")
