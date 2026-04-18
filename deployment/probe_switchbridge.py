import json
import socket
import sys


def main() -> int:
    host = sys.argv[1] if len(sys.argv) > 1 else "127.0.0.1"
    port = int(sys.argv[2]) if len(sys.argv) > 2 else 5000

    payload = {
        "messageType": "clientHello",
        "payload": {
            "clientName": "deploy-check",
            "protocolVersion": "1.0",
            "sentAtUtc": "2026-04-18T05:10:00Z",
        },
    }

    with socket.create_connection((host, port), timeout=3) as connection:
        connection.settimeout(2)
        connection.sendall((json.dumps(payload) + "\n").encode("utf-8"))
        for _ in range(2):
            data = connection.recv(4096)
            print(repr(data))

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
