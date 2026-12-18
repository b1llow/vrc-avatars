using System.Linq;
using UnityEditor.Animations;
using UnityEngine;

// Only for NDMF build copies. Unity's Add/Remove helpers register Undo even for in-memory
// controllers, marking the open scene dirty during previews. NDMF saves the reachable graph.
internal static class BuildAnimatorExtensions
{
    internal static void AppendParameter(this AnimatorController controller, string name, AnimatorControllerParameterType type,
        bool defaultBool = false)
    {
        var input = new AnimatorControllerParameter { name = name, type = type, defaultBool = defaultBool };
        controller.parameters = controller.parameters.Append(input).ToArray();
    }

    internal static AnimatorState AppendState(this AnimatorStateMachine machine, string name)
    {
        var state = new AnimatorState
        {
            name = machine.MakeUniqueStateName(name),
            hideFlags = HideFlags.HideInHierarchy,
            writeDefaultValues = true
        };
        var states = machine.states;
        var position = states.Length == 0 ? new Vector3(200f, 0f) : states.Last().position + new Vector3(35f, 65f);
        machine.states = states.Append(new ChildAnimatorState { state = state, position = position }).ToArray();
        if (!machine.defaultState) machine.defaultState = state;
        return state;
    }

    private static AnimatorStateTransition Transition(AnimatorState target, float duration)
    {
        return new AnimatorStateTransition
        {
            destinationState = target,
            hideFlags = HideFlags.HideInHierarchy,
            hasExitTime = false,
            hasFixedDuration = true,
            duration = duration,
            exitTime = 1f - duration
        };
    }

    internal static AnimatorStateTransition AppendTransition(this AnimatorState state, AnimatorState target)
    {
        var edge = Transition(target, 0.1f);
        state.transitions = state.transitions.Append(edge).ToArray();
        return edge;
    }

    internal static AnimatorStateTransition AppendAnyTransition(this AnimatorStateMachine machine, AnimatorState target)
    {
        var edge = Transition(target, 0.25f);
        machine.anyStateTransitions = machine.anyStateTransitions.Append(edge).ToArray();
        return edge;
    }

    internal static void AppendCondition(this AnimatorStateTransition edge, AnimatorConditionMode mode, float threshold, string parameter)
    {
        var condition = new AnimatorCondition { mode = mode, threshold = threshold, parameter = parameter };
        edge.conditions = edge.conditions.Append(condition).ToArray();
    }
}
