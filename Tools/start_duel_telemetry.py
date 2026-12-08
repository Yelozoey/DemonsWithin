"""Start the playtest receiver in the background and write its demo configuration."""

import argparse
import http.client
import ipaddress
import json
import os
import secrets
import subprocess
import sys
import time
from pathlib import Path


def health(host, port):
    connection = http.client.HTTPConnection(host, port, timeout=.3)
    try:
        connection.request("GET", "/health")
        response = connection.getresponse()
        return response.status == 200 and json.loads(response.read()).get("ok") is True
    except (OSError, ValueError, http.client.HTTPException):
        return False
    finally:
        connection.close()


def main():
    script = Path(__file__).with_name("duel_telemetry_server.py").resolve()
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", type=ipaddress.IPv4Address, default=ipaddress.IPv4Address("127.0.0.1"))
    parser.add_argument("--port", type=int, default=8765)
    parser.add_argument("--allow-subnet", type=ipaddress.IPv4Network)
    parser.add_argument("--data-dir", type=Path, default=script.parents[1] / "PlaytestData")
    args = parser.parse_args()
    if not args.host.is_loopback and (args.allow_subnet is None or args.host not in args.allow_subnet):
        parser.error("A LAN listener requires --allow-subnet covering its listening address.")
    if not 1 <= args.port <= 65535:
        parser.error("Port must be between 1 and 65535.")
    data = args.data_dir.resolve()
    data.mkdir(parents=True, exist_ok=True)
    host = str(args.host)
    endpoint = f"http://{host}:{args.port}"
    config = data / "demons-telemetry.json"
    pid_path = data / "server.pid"
    saved = json.loads(config.read_text(encoding="utf-8")) if config.exists() else {}
    if health(host, args.port):
        if saved.get("endpoint") == endpoint + "/v1/matches" and saved.get("token") and pid_path.is_file():
            print(f"Already listening | PID {pid_path.read_text().strip()} | {endpoint} | {config}")
            return
        raise RuntimeError(f"{endpoint} is already in use.")
    token = saved.get("token") or secrets.token_hex(24)
    command = [sys.executable, str(script), "--db", str(data / "rounds.sqlite"),
               "serve", "--host", host, "--port", str(args.port)]
    if args.allow_subnet is not None:
        command.extend(["--allow-subnet", str(args.allow_subnet)])
    log = data / "server.log"
    with log.open("a", encoding="utf-8") as output:
        child = subprocess.Popen(command, env=dict(os.environ, DEMONS_TELEMETRY_TOKEN=token),
                                 stdin=subprocess.DEVNULL, stdout=output, stderr=subprocess.STDOUT,
                                 creationflags=subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0,
                                 start_new_session=os.name != "nt")
    try:
        for _ in range(30):
            time.sleep(.15)
            if child.poll() is not None:
                raise RuntimeError(f"Receiver exited with {child.returncode}. See {log}")
            if health(host, args.port):
                break
        else:
            raise RuntimeError(f"Receiver did not pass its health check. See {log}")
        temporary = config.with_suffix(".tmp")
        temporary.write_text(json.dumps({"enabled": True, "endpoint": endpoint + "/v1/matches",
                                        "token": token}, indent=2) + "\n", encoding="utf-8")
        temporary.replace(config)
        pid_path.write_text(str(child.pid) + "\n", encoding="ascii")
    except Exception:
        if child.poll() is None:
            child.terminate()
        raise
    print(f"PID {child.pid} | {endpoint} | {config}")


if __name__ == "__main__":
    main()
