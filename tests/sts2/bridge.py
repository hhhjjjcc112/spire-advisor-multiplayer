"""Small client for Sts2Bridge 0.1.0. No MCP runtime or third-party Python packages."""

import argparse
import json
import os
import socket
import time
from pathlib import Path


def data_dir():
    return Path(os.environ["APPDATA"]) / "SlayTheSpire2"


def discovery(pid):
    return data_dir() / "bridge" / "instances" / f"{pid}.json"


class Bridge:
    def __init__(self, pid, profile=None):
        self.info = json.loads(discovery(pid).read_text(encoding="utf-8-sig"))
        expected = dict(pid=pid, gameVersion="v0.115.0", protocol=1, bridgeVersion="0.1.0")
        if profile is not None:
            expected["clientId"] = profile
        for key, value in expected.items():
            if self.info.get(key) != value:
                raise RuntimeError(f"PID {pid}: expected {key}={value}, got {self.info.get(key)}")
        if not self.info["port"]:
            raise RuntimeError(f"PID {pid}: bridge has no available TCP port")

    def call(self, cmd, **args):
        # A new connection per action also lets a second client inspect a running test.
        with socket.create_connection(("127.0.0.1", self.info["port"]), timeout=15) as conn, \
                conn.makefile("rb") as stream:
            for seq, name, params in [(1, "hello", {"token": self.info["token"]}), (2, cmd, args)]:
                req = dict(id=seq, cmd=name, args=params, deadlineMs=int(time.time() * 1000) + 14000)
                conn.sendall((json.dumps(req) + "\n").encode())
                response = json.loads(stream.readline(1 << 20))
                if response["id"] != seq or not response["ok"]:
                    raise RuntimeError(f"PID {self.info['pid']} {name}: {response.get('error')}")
                result = response["result"]
                if seq == 1 and result["pid"] != self.info["pid"]:
                    raise RuntimeError("Bridge instance changed")
            return result

    def buttons(self, suffix):
        return [b["id"] for b in self.call("buttons", match=suffix)["buttons"]
                if b["id"].endswith("/" + suffix)]


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Inspect one running test copy by PID")
    parser.add_argument("pid", type=int)
    parser.add_argument("command", choices=["ping", "look", "state", "screen", "buttons", "events", "speed"])
    args = parser.parse_args()
    print(json.dumps(Bridge(args.pid).call(args.command), ensure_ascii=False, indent=2))
