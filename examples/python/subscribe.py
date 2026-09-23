"""Receive EventPump service broadcasts and match names locally."""
import argparse
import json
import re

import zmq


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--pattern", default=r"^Caster\\.New.*$", help="Case-insensitive name regex")
    parser.add_argument("--endpoint", default="tcp://127.0.0.1:51251")
    args = parser.parse_args()
    matcher = re.compile(args.pattern, re.IGNORECASE)
    context = zmq.Context()
    socket = context.socket(zmq.SUB)
    socket.linger = 0
    socket.connect(args.endpoint)
    socket.setsockopt_string(zmq.SUBSCRIBE, "")
    print(f"Listening on {args.endpoint} for {args.pattern}; press Ctrl+C to stop", flush=True)
    try:
        while True:
            envelope = json.loads(socket.recv_string())
            if matcher.search(envelope["Name"]):
                payload_json = envelope.get("PayloadJson")
                payload = json.loads(payload_json) if payload_json is not None else None
                print(f'{envelope["Name"]}: {payload!r}', flush=True)
    except KeyboardInterrupt:
        pass
    finally:
        socket.close()
        context.term()


if __name__ == "__main__":
    main()
