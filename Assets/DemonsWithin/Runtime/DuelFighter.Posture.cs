using UnityEngine;

namespace DemonsWithin
{
    public sealed partial class DuelFighter
    {
        public const float MaxPosture = 100f;
        public float CurrentMaxPosture => roundRules.MaxPosture;
        private float postureDelay, breakRemaining;

        public float Posture { get; private set; }
        public bool IsPostureBroken => breakRemaining > 0f;
        internal bool ImpactPaused { get; set; }

        internal bool AddPosturePressure(float pressure)
        {
            if (pressure <= 0f || IsPostureBroken || Phase == FighterPhase.Down)
                return false;

            Posture = Mathf.Min(CurrentMaxPosture, Posture + pressure);
            postureDelay = roundRules.PostureRecoveryDelay;
            if (Posture < CurrentMaxPosture)
                return false;

            breakRemaining = roundRules.PostureBreakDuration;
            // A confirmed hit already chose a directional or airborne reaction.
            // CounterStun adds a long grounded retreat which breaks the next link.
            if (Phase == FighterPhase.Stagger && CurrentAction?.Action == DuelAction.HitStun)
                Phase = FighterPhase.Broken;
            else
                BeginAction(GetMove(DuelAction.CounterStun), FighterPhase.Broken);
            return true;
        }

        internal void TickPosture(float delta)
        {
            if (IsPostureBroken)
            {
                breakRemaining = Mathf.Max(0f, breakRemaining - delta);
                if (breakRemaining <= 0f)
                {
                    Posture = 0f;
                    if (Phase == FighterPhase.Broken)
                        BeginAction(null, FighterPhase.Ready);
                }
                return;
            }

            float recoveryTime = Mathf.Max(0f, delta - postureDelay);
            postureDelay = Mathf.Max(0f, postureDelay - delta);
            Posture = Mathf.Max(0f, Posture - roundRules.PostureRecovery * recoveryTime);
        }

        private void ClearPosture()
        {
            Posture = postureDelay = breakRemaining = 0f;
            ImpactPaused = false;
        }
    }
}
