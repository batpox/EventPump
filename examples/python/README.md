# Python ↔ EventPump clearinghouse

These examples use [pyzmq](https://pyzmq.readthedocs.io/) to speak the current service wire protocol; there is no Python EventPump package yet. Local mode is .NET in-process only.

From the repository root:

```sh
python -m pip install -r examples/python/requirements.txt
dotnet run --project source/EventPump.Service -- eventpump.json
```

In separate terminals, start the subscriber first, allow the connection to establish, and then publish:

```sh
python examples/python/subscribe.py
python examples/python/publish.py Caster.NewSection '{"Strand":1,"Section":42}'
```

Both scripts accept `--endpoint`; the subscriber also accepts `--pattern` and `--control-endpoint`. It registers its pattern and sends heartbeats every five seconds. Defaults use the loopback endpoints from `eventpump.json`. Events may be missed during startup or disconnection. See [the guide](../../docs/guide.html#python) for the envelope and delivery details.
