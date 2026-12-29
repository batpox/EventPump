using EventPumpCore;

// The two clients share one LocalPump instance inside this process.
// They do not connect to the GlobalPump service.
using var local = new LocalPump();
using var stateMachine = new StateMachineClient(local);
using var statusDisplay = new StatusDisplayClient(local);

stateMachine.Advance("Ready", "Casting");
stateMachine.Advance("Casting", "Cutting");

/// <summary>Publishes state transitions within the process.</summary>
internal sealed class StateMachineClient : IDisposable
{
    private readonly IEventPump pump;
    private readonly IDisposable registration;

    /// <summary>Subscribes the sample state machine to transitions on the shared pump.</summary>
    public StateMachineClient(IEventPump pump)
    {
        this.pump = pump;
        registration = pump.Subscribe(@"^State\.Transition$", OnTransition);
    }

    /// <summary>Publishes a transition from the previous state to the next state.</summary>
    public void Advance(string previous, string next)
    {
        pump.Publish("State.Transition", new StateTransition(previous, next));
    }

    private void OnTransition(EventMessage message)
    {
        var transition = message.GetPayload<StateTransition>();
        Console.WriteLine($"Logic: entered {transition?.Next}");
    }

    /// <summary>Removes this sample client's transition subscription.</summary>
    public void Dispose()
    {
        registration.Dispose();
    }
}

/// <summary>Observes state transitions through the same local pump.</summary>
internal sealed class StatusDisplayClient : IDisposable
{
    private readonly IDisposable registration;

    /// <summary>Subscribes the sample display to transitions on the shared pump.</summary>
    public StatusDisplayClient(IEventPump pump)
    {
        registration = pump.Subscribe(@"^State\.Transition$", OnTransition);
    }

    private void OnTransition(EventMessage message)
    {
        var transition = message.GetPayload<StateTransition>();
        Console.WriteLine($"Display: {transition?.Previous} >> {transition?.Next}");
    }

    /// <summary>Removes this sample client's transition subscription.</summary>
    public void Dispose()
    {
        registration.Dispose();
    }
}

internal sealed record StateTransition(string Previous, string Next);

