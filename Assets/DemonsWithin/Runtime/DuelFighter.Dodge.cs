using UnityEngine;

namespace DemonsWithin
{
    public sealed partial class DuelFighter
    {
        private const float PerfectDodgeSeconds = .16f;
        private float playerDodgeDistance;
        private float playerDodgeTravel;
        private DuelFighter dodgeThreat;
        private int dodgeThreatAction;
        private bool dodgeCounterQueued;

        public bool PerfectDodge { get; private set; }
        internal bool IsSliding { get; private set; }
        internal DuelTacticMove DirectionalDodgeMove { get; private set; }
        internal Vector3 DodgeDirection => dodgeDirection;
        internal Vector3 DodgeOrigin { get; private set; }

        internal bool DodgeCounterOpen => PerfectDodge && actionTime + .0001f >= DodgeTravelEnd;
        private bool CanCounterAfterDodge => dodgeCounterQueued && DodgeCounterOpen;

        private float DodgeTravelEnd
        {
            get
            {
                if (CurrentAction.ActiveDodgePath is not DodgeRootPath path)
                    return DodgeStartTime + DodgeTravelTime;

                ActionMotion motion = CurrentAction.Motions[0];
                float end = Mathf.InverseLerp(motion.ClipIn, Mathf.Max(motion.ClipIn, motion.ClipOut), path.TravelEnd);
                return end * CurrentAction.Length / CurrentAction.Rate;
            }
        }

        private float DodgeStartTime
        {
            get
            {
                float turnTime = (float)Mathf.Min(CurrentAction.TurnWindow.y, CurrentAction.Length - 1) / CurrentAction.Rate;
                return playerDodgeTravel > 0f ? Mathf.Min(turnTime, .045f) : turnTime;
            }
        }

        private float DodgeTravelTime => Mathf.Min(
            Mathf.Max(.02f, playerDodgeTravel > 0f ? playerDodgeTravel : CurrentAction.DodgeTravelSeconds),
            (float)CurrentAction.Length / CurrentAction.Rate - DodgeStartTime);

        private bool TryDirectionalDodge(DuelFighter opponent, Vector3 forward, Vector3 wish, bool longDodge, bool sprint,
            bool slideOnly = false, bool? committedEvasion = null)
        {
            DuelDodgeMoves moves = Loadout.Dodges;
            if (moves == null)
                return false;

            bool neutral = wish.sqrMagnitude < .01f;
            // A bot already chose its footwork before either motor ran. The other motor may have
            // started a new attack this step. Never promote the chosen clip or reserve a perfect
            // dodge from that unseen attack. Actual contact still uses the same collision rules.
            bool automatic = !committedEvasion.HasValue;
            bool threat = committedEvasion ?? (automatic && HasDirectionalDodgeThreat(opponent));
            Vector3 direction = neutral ? -forward : wish.normalized;
            int heading = DuelAnimationProfile.Heading(new Vector2(
                Vector3.Dot(direction, Vector3.Cross(Vector3.up, forward)), Vector3.Dot(direction, forward)));
            int cardinal = (heading + 1) / 2 % 4;
            bool precise = automatic && threat && opponent.SecondsUntilStrike <= PerfectDodgeSeconds;
            bool sliding = slideOnly || !longDodge && sprint && !neutral;

            DuelActionAsset clip;
            float distance;
            float travel;
            if (longDodge)
            {
                clip = At(moves.Long, cardinal);
                distance = 2.15f;
                travel = .39f;
            }
            else if (sliding)
            {
                clip = At(moves.Slide, cardinal);
                distance = 1.8f;
                travel = .34f;
            }
            else if (threat)
            {
                clip = neutral ? (precise ? moves.PreciseNeutral : moves.Neutral) :
                    (precise && heading is >= 3 and <= 5 ? At(moves.PreciseRear, heading - 3) : null) ??
                    At(moves.Fight, heading);
                distance = neutral ? .22f : .9f;
                travel = .2f;
            }
            else
            {
                // A planned lateral step has its own short, authored path.
                // It is selected from the intent alone. Player free movement,
                // long dodge, slide and reactive evasion keep their normal sets.
                clip = committedEvasion == false && heading is 2 or 6 ? moves.Step(cardinal) : null;
                if (clip == null) clip = At(moves.Avoid, cardinal);
                distance = 1.1f;
                travel = .25f;
            }
            if (clip == null)
                return false;

            ClearDodge();
            DirectionalDodgeMove = longDodge ? DuelTacticMove.Dodge : sliding ? DuelTacticMove.Slide :
                threat ? DuelTacticMove.FightAvoid : DuelTacticMove.Avoid;
            int angle = longDodge || sliding || sprint || !threat ? cardinal * 90 : neutral ? 180 : heading * 45;
            dodgeDirection = direction;
            DodgeOrigin = transform.position;
            dodgeFacingOffset = -angle;
            transform.rotation = Quaternion.LookRotation(Quaternion.Euler(0f, dodgeFacingOffset, 0f) * direction);
            if (automatic && threat && opponent.Move is DuelActionAsset attack &&
                attack.HitBoxForStrike(opponent.strikeIndex).Intersects(opponent.transform, motor))
            {
                dodgeThreat = opponent;
                dodgeThreatAction = opponent.ActionVersion;
            }
            playerDodgeDistance = distance;
            playerDodgeTravel = travel;
            IsSliding = sliding;
            BeginAction(clip, FighterPhase.Dodge);
            return true;
        }

        internal bool HasDirectionalDodgeThreat(DuelFighter opponent) =>
            opponent.Move is DuelActionAsset attack && !float.IsPositiveInfinity(opponent.SecondsUntilStrike) &&
            Planar(transform.position - opponent.transform.position).sqrMagnitude <= Mathf.Pow(attack.Reach + .6f, 2f);

        private static DuelActionAsset At(DuelActionAsset[] moves, int index) =>
            moves != null && index < moves.Length ? moves[index] : null;

        private bool ConfirmPerfectDodge(DuelFighter attacker, bool wouldHit)
        {
            if (playerDodgeTravel <= 0f || PerfectDodge || !DodgeWindow || actionTime > PerfectDodgeSeconds)
                return false;
            if (!wouldHit && (dodgeThreat != attacker || dodgeThreatAction != attacker.ActionVersion))
                return false;
            PerfectDodge = true;
            return true;
        }

        private bool QueueDodgeCounter(DuelAction input)
        {
            if (!PerfectDodge || input != DuelAction.Quick)
                return false;
            dodgeCounterQueued = true;
            return true;
        }

        private void ClearDodge()
        {
            playerDodgeDistance = 0f;
            playerDodgeTravel = 0f;
            dodgeThreat = null;
            dodgeThreatAction = 0;
            dodgeCounterQueued = false;
            PerfectDodge = false;
            IsSliding = false;
            DirectionalDodgeMove = DuelTacticMove.None;
        }
    }
}
