"""Publish an EventPump service event over the current JSON/ZeroMQ wire protocol."""
import argparse
import json
import sys
import uuid
from datetime import datetime, timezone

import zmq


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("name", help="Event name, e.g. Caster.NewSection")
    parser.add_argument("payload", nargs="?", default="null", help="JSON payload")
    parser.add_argument("--endpoint", default="tcp://127.0.0.1:51250")
    args = parser.parse_args()
    if not args.name.strip():
        parser.error("event name must not be empty")
    try:
        payload = json.loads(args.payload)
    except json.JSONDecodeError as error:
        parser.error(f"invalid JSON payload: {error}")
    event_id = str(uuid.uuid4())
    envelope = {
        "Id": event_id,
        "Timestamp": datetime.now(timezone.utc).isoformat().replace("+00:00", "Z"),
        "Name": args.name,
        "PayloadJson": None if payload is None else json.dumps(payload, separators=(",", ":")),
        "Publisher": "python:" + sys.argv[0],
    }
    context = zmq.Context()
    socket = context.socket(zmq.REQ)
    socket.linger = 0
    socket.connect(args.endpoint)
    try:
        socket.send_json(envelope)
        if not socket.poll(5000):
            raise TimeoutError("No acknowledgement; delivery outcome is unknown")
        reply = socket.recv_string()
        if reply != event_id:
            raise RuntimeError(f"Clearinghouse rejected event: {reply}")
        print(f"Accepted {event_id} ({args.name})")
    finally:
        socket.close()
        context.term()


if __name__ == "__main__":
    main()
