using System;
using UnityEngine;

namespace DemonsWithin
{
    public sealed class DuelObservation
    {
        private const float DistanceMargin = 0.25f;
        private const float MovementThreshold = 0.28f;

        private readonly OpponentModel model;
        private readonly DuelRecording recording;
        private DuelOpportunity pending;
        private int actionVersion = -1;
        private int tellIndex;
        private readonly DuelAlternationModel sequence = new();
        private float radialTravel, lateralTravel;

        public DuelOpportunity LastOpportunity { get; private set; }
        public DuelOpportunity Pending => pending;
        public event Action<DuelOpportunity> Completed;

#if UNITY_EDITOR
        internal int VisibleTells => tellIndex;

        // Evaluate the original opener before either fighter consumes this step's input.
        internal DuelOpportunity PreviewNext(int step, DuelActionAsset original)
        {
            if (pending != null)
                return null;
            var probe = new DuelOpportunity
            {
                StartStep = step, TellIndex = tellIndex + 1, StartPlayerPhase = FighterPhase.Ready,
                WindupSeconds = (float)original.StrikeWindow(0).x / original.Rate
            };
            sequence.Forecast(probe, Time.fixedDeltaTime);
            return string.IsNullOrEmpty(probe.SequenceForecast) ? null : probe;
        }
#endif

        public DuelObservation(OpponentModel model, DuelRecording recording)
        {
            this.model = model;
            this.recording = recording;
        }

        public void Reset()
        {
            pending = null;
            LastOpportunity = null;
            actionVersion = -1;
            tellIndex = 0;
            sequence.Reset();
        }

        public void ObserveStep(int step, float delta, DuelFighter player, DuelFighter demon,
            Vector3 playerBefore, Vector3 demonBefore, int playerVersionBefore, OpponentChoice choice)
        {
            if (actionVersion != demon.ActionVersion)
            {
                Close(step, StrikeResult.None, interrupted: true);
                actionVersion = demon.ActionVersion;
                DuelActionAsset move = demon.Move;
                if (move != null)
                    Open(step, delta, player, demon, move, choice);
                return;
            }

            if (pending == null || pending.Status != OpportunityStatus.Eligible || pending.Response != DuelResponse.Wait)
                return;

            if (player.ActionVersion != playerVersionBefore)
            {
                DuelResponse response = ResponseFor(player, demon, delta);
                if (response != DuelResponse.Wait)
                {
                    RecordResponse(step, demon.ActionFrame, response);
                    return;
                }
            }

            if (player.Movement.sqrMagnitude <= 0.01f)
                return;

            Vector3 away = Vector3.ProjectOnPlane(playerBefore - demonBefore, Vector3.up).normalized;
            Vector3 travel = Vector3.ProjectOnPlane(player.transform.position - playerBefore, Vector3.up);
            radialTravel += Vector3.Dot(travel, away);
            lateralTravel += Vector3.Dot(travel, Vector3.Cross(Vector3.up, away));

            if (radialTravel >= MovementThreshold)
                RecordResponse(step, demon.ActionFrame, DuelResponse.Retreat);
            else if (radialTravel <= -MovementThreshold)
                RecordResponse(step, demon.ActionFrame, DuelResponse.Approach);
            else if (Mathf.Abs(lateralTravel) >= MovementThreshold)
                RecordResponse(step, demon.ActionFrame, DuelResponse.Strafe);
        }

        public void Close(int step, StrikeResult result, bool interrupted = false)
        {
            if (pending == null)
                return;
            if (interrupted && pending.Status == OpportunityStatus.Eligible)
                pending.Status = OpportunityStatus.Interrupted;
            pending.EndStep = step;
            pending.Result = result;
            // Only available after the exchange. Never an input to that exchange's forecast.
            pending.RadialMetres = radialTravel;
            if (pending.Status == OpportunityStatus.Eligible)
            {
                model.Observe(pending.Opener, pending.Distance, pending.Response);
                model.Responses.Observe(pending);
                sequence.Observe(pending);
            }
            recording.RecordOpportunity(pending);
            LastOpportunity = pending;
            pending = null;
            Completed?.Invoke(LastOpportunity);
        }

        private void Open(int step, float delta, DuelFighter player, DuelFighter demon, DuelActionAsset move,
            OpponentChoice choice)
        {
            float distance = Vector3.ProjectOnPlane(player.transform.position - demon.transform.position, Vector3.up).magnitude;
            OpportunityStatus status = OpportunityStatus.Eligible;
            if (!player.CanAct)
                status = OpportunityStatus.BusyAtTell;
            else if (distance > move.Reach + DistanceMargin)
                status = OpportunityStatus.OutsideReach;
            else if (move.HitStart <= delta * move.Rate)
                status = OpportunityStatus.NoReactionWindow;

            radialTravel = lateralTravel = 0f;
            float remaining = demon.SecondsUntilStrike;
            pending = new DuelOpportunity
            {
                StartStep = step,
                TellIndex = ++tellIndex,
                AttackSegment = demon.ComboLength,
                StartPlayerPhase = player.Phase,
                EndStep = -1,
                Opener = move.Action,
                Move = move,
                Clip = move.Motions.Count > 0 && move.Motions[0].Clip != null ? move.Motions[0].Clip.name : move.name,
                StartMetres = distance,
                WindupSeconds = float.IsFinite(remaining) ? Mathf.Max(0f, remaining) : 0f,
                Distance = OpponentModel.Band(distance),
                Status = status,
                ResponseStep = -1,
                ResponseFrame = -1f,
                Choice = choice
            };
            if (status == OpportunityStatus.Eligible)
            {
                pending.Prediction = model.Responses.Predict(pending, delta, out pending.SharedRetreatSteps);
                sequence.Forecast(pending, delta);
            }
            if (status == OpportunityStatus.Eligible && player.Phase == FighterPhase.Guard)
                RecordResponse(step, 0f, DuelResponse.Guard);
        }

        private void RecordResponse(int step, float frame, DuelResponse response)
        {
            pending.Response = response;
            pending.ResponseStep = step;
            pending.ResponseFrame = frame;
        }

        private static DuelResponse ResponseFor(DuelFighter player, DuelFighter demon, float delta)
        {
            if (player.Move != null)
                return DuelResponse.Attack;

            switch (player.Phase)
            {
                case FighterPhase.Guard: return DuelResponse.Guard;
                case FighterPhase.Dodge: return DuelResponse.Dodge;
                case FighterPhase.Mikiri: return DuelResponse.Mikiri;
                case FighterPhase.Parry:
                    DuelActionAsset opener = demon.Move;
                    DuelActionAsset parry = player.CurrentAction;
                    // Both actions have already advanced by this step when observed.
                    float untilContact = (opener.HitStart - demon.ActionFrame) / opener.Rate;
                    float untilParryCloses = (parry.DefenseEnd - player.ActionFrame) / parry.Rate;
                    return untilContact > untilParryCloses + delta ? DuelResponse.EarlyParry : DuelResponse.Parry;
                default: return DuelResponse.Wait;
            }
        }
    }
}
