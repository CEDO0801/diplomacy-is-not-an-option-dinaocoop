"""Tiny client for the DINAO test driver port. Usage: python -I drv.py [--port N] <command...> ['; ' more commands]"""
import json
import socket
import sys
import time


class Driver:
    def __init__(self, port=47811, timeout=40):
        self.sock = socket.create_connection(("127.0.0.1", port), timeout=timeout)
        self.file = self.sock.makefile("rw", encoding="utf-8", newline="\n")

    def cmd(self, line):
        self.file.write(line + "\n")
        self.file.flush()
        return json.loads(self.file.readline())

    def click(self, button, x, y, hold=0.12):
        self.cmd(f"mouse {x} {y}")
        time.sleep(0.08)
        self.cmd(f"down {button}")
        time.sleep(hold)
        return self.cmd(f"up {button}")

    def drag(self, button, x1, y1, x2, y2, steps=8):
        self.cmd(f"mouse {x1} {y1}")
        time.sleep(0.08)
        self.cmd(f"down {button}")
        for i in range(1, steps + 1):
            self.cmd(f"mouse {x1 + (x2 - x1) * i / steps:.0f} {y1 + (y2 - y1) * i / steps:.0f}")
            time.sleep(0.04)
        time.sleep(0.08)
        return self.cmd(f"up {button}")


def wait_port(port=47811, seconds=180):
    end = time.time() + seconds
    while time.time() < end:
        try:
            d = Driver(port, timeout=5)
            d.cmd("ping")
            # hw1 (z14w): a sandbox new game stalls the main thread for more than 5 s right after
            # the load; the 5 s connect timeout then killed the bot on the next command. Connect fast,
            # then wait like a normal Driver (40 s). The game's watchdog still logs every stall.
            d.sock.settimeout(40)
            return d
        except OSError:
            time.sleep(2)
    raise SystemExit(f"driver port {port} not reachable")


if __name__ == "__main__":
    args = sys.argv[1:]
    port = 47811
    if args[:1] == ["--port"]:
        port, args = int(args[1]), args[2:]
    d = Driver(port)
    for c in " ".join(args).split(";"):
        if c.strip():
            print(json.dumps(d.cmd(c.strip()), ensure_ascii=False))
