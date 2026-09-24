"""Receive GlobalPump broadcasts, register subscriptions, and send heartbeats."""
import argparse
import json
import os
import re
import time
import uuid

import zmq


def send_registration(context, endpoint, client_id, pattern, unregister=False):
    request = {
        "ClientId": client_id,
        "Process": f"python:{os.getpid()}",
        "Patterns": [] if unregister else [pattern],
        "Unregister": unregister,
    }
    control = context.socket(zmq.REQ)
    control.linger = 0
    control.connect(endpoint)
    try:
        control.send_json(request)
        if not control.poll(1000):
            raise TimeoutError("GlobalPump registration timed out")
        reply = control.recv_string()
        if reply != client_id:
            raise RuntimeError(f"GlobalPump rejected registration: {reply}")
    finally:
        control.close()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--pattern", default=r"^Caster\.New.*$", help="Case-insensitive name regex")
    parser.add_argument("--endpoint", default="tcp://127.0.0.1:51251")
    parser.add_argument("--control-endpoint", default="tcp://127.0.0.1:51252")
    args = parser.parse_args()
    matcher = re.compile(args.pattern, re.IGNORECASE)
    client_id = str(uuid.uuid4())
    context = zmq.Context()
    socket = context.socket(zmq.SUB)
    socket.linger = 0
    socket.connect(args.endpoint)
    socket.setsockopt_string(zmq.SUBSCRIBE, "")
    print(f"Listening on {args.endpoint} for {args.pattern}; press Ctrl+C to stop", flush=True)
    next_heartbeat = 0
    registered = False
    try:
        while True:
            if time.monotonic() >= next_heartbeat:
                try:
                    send_registration(context, args.control_endpoint, client_id, args.pattern)
                    registered = True
                except (TimeoutError, RuntimeError, zmq.ZMQError) as error:
                    print(f"Registration: {error}", flush=True)
                next_heartbeat = time.monotonic() + 5

            if not socket.poll(250):
                continue

            envelope = json.loads(socket.recv_string())
            if matcher.search(envelope["Name"]):
                payload_json = envelope.get("PayloadJson")
                payload = json.loads(payload_json) if payload_json is not None else None
                print(f'{envelope["Name"]}: {payload!r}', flush=True)
    except KeyboardInterrupt:
        pass
    finally:
        if registered:
            try:
                send_registration(
                    context, args.control_endpoint, client_id, args.pattern, unregister=True
                )
            except (TimeoutError, RuntimeError, zmq.ZMQError):
                pass
        socket.close()
        context.term()


if __name__ == "__main__":
    main()
