# metalTools.StateMachine

A small class-per-state state machine with explicit allowed transitions and
`Enter`, `Update`, and `Exit` hooks. State instances belong to one machine;
each update invokes the currently active state's hook. It is synchronous and
does not serialize concurrent calls.

```csharp
using metalTools.StateMachine;
```

Register states before declaring valid transitions and calling
`SetInitialState<T>()`. `TransitionTo<T>()` returns false for a disallowed
transition. EventPump is an optional application-level integration rather than
a required package dependency.

For richer triggers, guards, hierarchical states and async transitions,
consider the established Stateless library.

