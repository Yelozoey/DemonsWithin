#if UNITY_STANDALONE_WIN && ENABLE_MONO && !UNITY_EDITOR
using System;
using System.Collections;
using System.Diagnostics;
using System.Reflection;

namespace DemonsWithin
{
    // The first attack can start a pose correction, a style brush and a
    // model request on the same frame. Compile these paths while the menu is
    // already open. No synthetic fight, network request or model observation.
    internal static class DuelCombatWarmup
    {
        private const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;

        internal static IEnumerator Prepare()
        {
            yield return null;
            LlmTacticsRequest.PrepareDecoder();
            yield return null;
            var slice = Stopwatch.StartNew();
            var types = new[]
            {
                typeof(DuelStyleEffects), typeof(DuelCombatEffects), typeof(DuelContactReach),
                typeof(DuelContactSurface), typeof(DuelHitString), typeof(DuelPoseTiming),
                typeof(DuelLaunchLog), typeof(DuelFighter), typeof(DuelArena),
                typeof(LlmTacticsPlanner), typeof(LlmTacticsRequest), typeof(DuelSound),
                typeof(DuelFilmComparison)
            };
            foreach (var type in types)
            {
                foreach (var method in type.GetMethods(Declared))
                {
                    if (method.IsAbstract || method.ContainsGenericParameters || method.IsSpecialName ||
                        (method.Attributes & MethodAttributes.PinvokeImpl) != 0 || !Needed(type, method.Name))
                        continue;
                    if (!PrepareMethod(method)) yield break;
                    if (slice.Elapsed.TotalMilliseconds < 2.4) continue;
                    yield return null;
                    slice.Restart();
                }
            }
        }

        // Mono can defer compilation past RuntimeHelpers.PrepareMethod. Get
        // the native entry point without storing it or invoking the method.
        private static bool PrepareMethod(MethodInfo method)
        {
            try { method.MethodHandle.GetFunctionPointer(); return true; }
            catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or
                ArgumentException or MemberAccessException or NotImplementedException)
            {
                return false;
            }
        }

        private static bool Needed(Type type, string name)
        {
            if (type == typeof(DuelArena))
                return name is "AdvanceFrame" or "ApplyStrike" or "PlayImpact" or "SetImpactPause" or
                    "IndexPlayback" or "SaveFilm" or "RenderFilm" or "StepBot";
            if (type == typeof(DuelFighter))
                return name is "TryBegin" or "Step" or "BeginAction" or "ApplyQueuedRootMotion" or
                    "AssessStrike" or "ReceiveStrike" or "MarkContact" or "FollowAirHit" or
                    "AdvanceAirRoute" or "StepFlight" or "LiftFromHit" or "RecoverFailedLaunch" or
                    "ReactOnGround" or "TryStartAirDive" or "StepAirDive";
            if (type == typeof(LlmTacticsPlanner))
                return name is "BuildGoals" or "SealWindow" or "DispatchRequest" or "ObserveFrame" or
                    "Tick" or "CompactContext" or "BuildSchema" or "Accept" or "Activate" or "Log";
            if (type == typeof(LlmTacticsRequest))
                return name is "Start" or "Poll" or "Decode" or "RecordOllamaCompletion";
            return true;
        }
    }
}
#endif
