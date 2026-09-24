using EventPump.LiveUi;
using EventPumpCore;

var settings = new GlobalPumpSettings
{
    PublishEndpoint = "tcp://127.0.0.1:51260",
    SubscribeEndpoint = "tcp://127.0.0.1:51261",
    ControlEndpoint = "tcp://127.0.0.1:51262",
    JournalPath = "sample-eventpump-journal.jsonl"
};

using var globalPump = new GlobalPump(settings);
var liveUi = EventPumpLiveUi.Attach(globalPump);

Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    globalPump.Stop();
};

Console.WriteLine($"GlobalPump running; LiveUi at {liveUi.IpcAddress}. Press Ctrl+C to stop.");
globalPump.Run();
