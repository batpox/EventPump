using System;
using System.Collections.Generic;

namespace metalTools.StateMachine;

//=========================== abstract StateMachine Base ==================================
// A base class for a generic state machine.
// The idea is that states are highly customizable classes with Enter, Update, and Exit logic,
// but the StateMachineBase class generically handles the logic of managing states,
// transitions, and enforcing valid transitions.
// There is not only a generic base StateMachine class, but also a generic base State class.
// The State class is where the Enter, Update, and Exit logic lives, and it has a reference to
// the parent StateMachine, which it can use to request transitions to other states.
// See at the end for an example of how to extend these base classes to implement a
// 'Gizmo' specific solution.

/// <summary>A generic state machine that manages states and valid transitions.</summary>
public abstract class StateMachineBase<TMachine, TState>
    where TMachine : StateMachineBase<TMachine, TState>
    where TState : StateBase<TMachine, TState>
{
    private readonly Dictionary<Type, TState> statesByType = new();
    private readonly Dictionary<Type, HashSet<Type>> validTransitionsByFromType = new();

    /// <summary>Gets the currently active state, or null if no initial state has been set.</summary>
    public TState? CurrentState { get; private set; }

    /// <summary>Creates a state machine with registered state instances.</summary>
    protected StateMachineBase()
    {
    }

    /// <summary>Adds a state instance to the state machine.</summary>
    protected void AddState(TState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        Type stateType = state.GetType();
        statesByType[stateType] = state;
    }

    /// <summary>Updates the current state, if one is active.</summary>
    public void Update()
    {

        CurrentState?.InternalUpdate();
    }

    /// <summary>Gets a registered state or throws if it is missing.</summary>
    protected TState GetRequiredState(Type stateType)
    {
        ArgumentNullException.ThrowIfNull(stateType);

        if (!statesByType.TryGetValue(stateType, out TState? state))
        {
            throw new InvalidOperationException(
                $"State '{stateType.Name}' is not registered.");
        }

        return state;
    }

    /// <summary>Adds valid transitions from one state type to one or more targets.</summary>
    protected void AddValidTransition<TFrom>(params Type[] toStateTypes)
        where TFrom : TState
    {
        AddValidTransition(typeof(TFrom), toStateTypes);
    }

    /// <summary>Adds valid transitions from one state type to one or more targets.</summary>
    protected void AddValidTransition(Type fromStateType, params Type[] toStateTypes)
    {
        ArgumentNullException.ThrowIfNull(fromStateType);
        ArgumentNullException.ThrowIfNull(toStateTypes);

        ValidateRegisteredStateType(fromStateType, nameof(fromStateType));

        if (!validTransitionsByFromType.TryGetValue(fromStateType, out HashSet<Type>? targets))
        {
            targets = new HashSet<Type>();
            validTransitionsByFromType[fromStateType] = targets;
        }

        foreach (Type toStateType in toStateTypes)
        {
            ArgumentNullException.ThrowIfNull(toStateType);
            ValidateRegisteredStateType(toStateType, nameof(toStateTypes));
            targets.Add(toStateType);
        }
    }

    /// <summary>Sets the first active state for the state machine.</summary>
    public void SetInitialState<TStateType>(object? entryData = null)
        where TStateType : TState
    {
        if (CurrentState is not null)
            throw new InvalidOperationException("Initial state is already set.");

        TState nextState = GetRequiredState(typeof(TStateType));
        CurrentState = nextState;
        CurrentState.Enter(entryData);
    }

    /// <summary>Returns true if the current state can transition to the target.</summary>
    public bool CanTransitionTo<TTarget>()
        where TTarget : TState
    {
        if (CurrentState is null)
            return false;

        return CanTransition(CurrentState.GetType(), typeof(TTarget));
    }

    /// <summary>Attempts to transition from the current state to the target state.</summary>
    public bool TransitionTo<TTarget>(object? entryData = null)
        where TTarget : TState
    {
        return TransitionTo(typeof(TTarget), entryData);
    }

    /// <summary>Attempts to transition from the current state to the target state.</summary>
    public bool TransitionTo(Type targetType, object? entryData = null)
    {
        ArgumentNullException.ThrowIfNull(targetType);

        if (CurrentState is null)
            throw new InvalidOperationException("CurrentState is not set.");

        Type fromType = CurrentState.GetType();

        if (!CanTransition(fromType, targetType))
            return false;

        TState oldState = CurrentState;
        TState newState = GetRequiredState(targetType);

        if (ReferenceEquals(oldState, newState))
            return false;

        oldState.Exit();
        CurrentState = newState;
        CurrentState.Enter(entryData);
        return true;
    }

    /// <summary>Attempts a transition only if the current state matches TFrom.</summary>
    public bool TransitionTo<TFrom, TTarget>(object? entryData = null)
        where TFrom : TState
        where TTarget : TState
    {
        if (CurrentState is null)
            throw new InvalidOperationException("CurrentState is not set.");

        if (CurrentState.GetType() != typeof(TFrom))
            return false;

        return TransitionTo<TTarget>(entryData);
    }

    /// <summary>Returns true if a transition exists from fromType to toType.</summary>
    protected bool CanTransition(Type fromType, Type toType)
    {
        return validTransitionsByFromType.TryGetValue(fromType, out HashSet<Type>? targets)
            && targets.Contains(toType);
    }

    /// <summary>Creates the directed graph of valid state transitions.</summary>
    protected abstract void CreateValidTransitions();

    /// <summary>Throws if the supplied state type has not been registered.</summary>
    private void ValidateRegisteredStateType(Type stateType, string parameterName)
    {
        if (!statesByType.ContainsKey(stateType))
        {
            throw new InvalidOperationException(
                $"State '{stateType.Name}' must be registered before it can be used in a transition.");
        }
    }
}

//=========================== abstract State Base ==================================

/// <summary>Base class for states owned by a state machine.</summary>
public abstract class StateBase<TMachine, TState>
    where TMachine : StateMachineBase<TMachine, TState>
    where TState : StateBase<TMachine, TState>
{
    private bool isEntered;

    /// <summary>Creates a state owned by the supplied machine.</summary>
    protected StateBase(TMachine machine)
    {
        StateMachine = machine ?? throw new ArgumentNullException(nameof(machine));
    }

    /// <summary>Gets the state machine that owns this state.</summary>
    protected TMachine StateMachine { get; }

    /// <summary>Enters the state and then invokes custom enter logic.</summary>
    public void Enter(object? entryData = null)
    {
        isEntered = true;
        OnEnter(entryData);
    }

    /// <summary>Exits the state after invoking custom exit logic.</summary>
    public void Exit()
    {
        EnsureEntered();
        OnExit();
        isEntered = false;
    }

    /// <summary>Runs state-specific update logic after entry validation.</summary>
    internal void InternalUpdate()
    {
        EnsureEntered();
        OnUpdate();
    }

    /// <summary>Override to perform state-specific enter logic.</summary>
    protected virtual void OnEnter(object? entryData)
    {
    }

    /// <summary>Override to perform state-specific update logic.</summary>
    protected virtual void OnUpdate()
    {
    }

    /// <summary>Override to perform state-specific exit logic.</summary>
    protected virtual void OnExit()
    {
    }

    /// <summary>Attempts to transition this state's machine to another state.</summary>
    protected bool TransitionTo<TTarget>(object? entryData = null)
        where TTarget : TState
    {
        return StateMachine.TransitionTo<TTarget>(entryData);
    }

    /// <summary>Throws if this state has not been entered.</summary>
    private void EnsureEntered()
    {
        if (!isEntered)
        {
            throw new InvalidOperationException(
                $"Cannot update or exit state '{GetType().Name}' before it has been entered.");
        }
    }

    /// <summary>Gets typed entry data or throws a useful state-entry error.</summary>
    protected static TEntryData RequireEntryData<TEntryData>(object? entryData)
    {
        if (entryData is TEntryData typedEntryData)
            return typedEntryData;

        string actualTypeName = entryData?.GetType().Name ?? "null";

        throw new InvalidOperationException(
            $"Expected entry data of type '{typeof(TEntryData).Name}', but got '{actualTypeName}'.");
    }


}

//======================= Example Usage =======================

////public abstract class GizmoStateBase
////    : StateBase<GizmoStateMachine, GizmoStateBase>
////{
////    protected GizmoStateBase(GizmoStateMachine machine)
////        : base(machine)
////    {
////    }
////}

////public sealed class DormantState : GizmoStateBase
////{
////    public DormantState(GizmoStateMachine machine)
////        : base(machine)
////    {
////    }

////    protected override void OnEnter()
////    {
////        // enter logic
////    }
////}

////public sealed class ExpandingState : GizmoStateBase
////{
////    public ExpandingState(GizmoStateMachine machine)
////        : base(machine)
////    {
////    }

////    protected override void OnUpdate()
////    {
////        // update logic
////    }
////}

////public sealed class GizmoStateMachine
////    : StateMachineBase<GizmoStateMachine, GizmoStateBase>
////{
////    public DormantState DormantState { get; }
////    public ExpandingState ExpandingState { get; }

////    public GizmoStateMachine()
////    {
////        DormantState = new DormantState(this);
////        ExpandingState = new ExpandingState(this);

////        AddState(DormantState);
////        AddState(ExpandingState);

////        CreateValidTransitions();
////        SetInitialState<DormantState>();
////    }

////    protected override void CreateValidTransitions()
////    {
////        AddValidTransition<DormantState>(typeof(ExpandingState));
////        AddValidTransition<ExpandingState>(typeof(DormantState));
////    }
////}

