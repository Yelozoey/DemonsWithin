using System;
using UnityEngine;
using ObservedLine = DemonsWithin.DuelSequenceMemory.Sample;
using Motion = DemonsWithin.DuelFootwork.Motion;

namespace DemonsWithin
{
    public sealed partial class LlmTacticsPlanner
    {
        internal ObservedLine PlannedSequence(int step)
        {
            if (!CanUseStyle || plan.PauseReason != null || plan.Names[0] != SequenceEcho ||
                plan.Sequence == null || !FreshMove(plan, step)) return null;
            // Use the exact example available to this request. A more recent
            // compatible example cannot supply a new timing behind its back.
            var lead = plan.Sequence.Lead;
            return StrategyRemaining > (lead.Moving + lead.Pause) * Time.fixedDeltaTime ? plan.Sequence : null;
        }

        internal void SequenceEvent(int id, int step, ObservedLine sample, string stage, string reason = null)
        {
            if (id == 0) return;
            Log(stage, step, id, plan?.Id == id ? plan.Window : 0, SequenceEcho, reason, "read_style",
                evidence: new[] { sample.Previous, sample.Lead.Begin, sample.Lead.Stop, sample.Step },
                basis: sample.Opener.name);
        }

        internal void TraceSequence(DuelSequenceMemory.Replay attempt)
        {
            if (attempt.owner <= 0 || moveReport == null || attempt.owner > moveReport.moves.Count) return;
            moveReport.moves[attempt.owner - 1].sequence = attempt;
        }
    }

    public sealed partial class DuelFighter
    {
        // Use the player's existing combo graph, contact result, range and legal
        // frame. A historical sample never extends an input or strike window.
        internal bool ResolveSequence(DuelContinuationMemory.Link note, int number, float distance, out float remaining)
        {
            remaining = 0;
            // A follow-up demonstrated against a guard can be legal on hit.
            // Resolve the actual outcome against the live move graph below.
            if (!styleChain || ActiveAttackStyle == null || Move != note.From || ComboLength != number ||
                comboInput != DuelAction.None || PrimaryCombo == null ||
                strikeResult is not (StrikeResult.Hit or StrikeResult.Guarded) ||
                Phase is not (FighterPhase.Active or FighterPhase.Recovery) || distance > note.To.Reach + .12f)
                return false;
            int frame = Mathf.FloorToInt(ActionFrame);
            var link = PrimaryCombo.Resolve(Move, note.Input, frame, frame, strikeResult, out _,
                roundRules.GroundComboWindowScale);
            if (link == null || link.To != note.To || !CanBeginInSpace(note.To)) return false;
            remaining = (link.RuntimeCloseFrame(roundRules.GroundComboWindowScale) - ActionFrame) / Move.Rate;
            return remaining > 0;
        }
    }

    public sealed partial class DuelOpponent
    {
        private ObservedLine echoLine;
        private DuelSequenceMemory.Replay playingLine;
        private int lastLineExample, echoVersion;
        private const string LineTactic = LlmTacticsPlanner.SequenceEcho;

        private void ResetSequence()
        {
            playingLine = null;
            echoLine = null;
            lastLineExample = echoVersion = 0;
        }

        internal void EndSequence(int step, string result)
        {
            if (playingLine == null) return;
            playingLine.result = result;
            playingLine.end = step;
            Tactics.SequenceEvent(playingLine.owner, step, echoLine, "sequence_end", result);
            Tactics.ReserveFollowup(playingLine.owner, false);
            playingLine = null;
            echoLine = null;
        }

        internal void SequenceContact(int step, StrikeResult incoming, StrikeResult outgoing)
        {
            if (playingLine == null) return;
            if (playingLine.opener > 0 && outgoing != StrikeResult.None)
            {
                if (playingLine.firstContact == 0) playingLine.firstContact = step;
                if (outgoing == StrikeResult.Hit && playingLine.hit == 0) playingLine.hit = step;
            }
            if (incoming != StrikeResult.Hit) return;
            playingLine.hurt = step;
            if (playingLine.hit == 0)
            {
                mirror.Sequences.Punish(echoLine, step);
                playingLine.punished = true;
            }
            EndSequence(step, "hit");
        }

        private OpponentIntent ExactOpener(ObservedLine sample)
        {
            for (int index = 0; index < fighter.StyleCount; index++)
            {
                var style = fighter.Loadout.Styles[index];
                if (style == null || (sample.Launch ? style.Launch : style.Ground) != sample.Opener) continue;
                return new OpponentIntent(sample.Launch ? DuelTacticMove.AirChain : DuelTacticMove.GroundChain,
                    action: sample.Launch ? DuelAction.AirOpener : DuelAction.Quick,
                    styleIndex: index, replaysStyle: true, exampleStep: sample.Step);
            }
            return default;
        }

        private bool PlaySequence(DuelFighter target, int step, float distance, bool threat, bool holding,
            bool ready, out OpponentIntent intent)
        {
            intent = default;
            if (playingLine == null)
            {
                if (!Imitating || !CopyOpeners || Mirror == null || !ready || holding || wait > 0f ||
                    threat || fighter.IsAirborne || target.IsAirborne || target.Phase == FighterPhase.Dodge ||
                    pairOwner > 0 || mirror.Cadence.Committed || armedRoute.PlanId != 0) return false;
                var sample = llmMode ? Tactics.PlannedSequence(step) : mirror.Sequences.Learned;
                if (!mirror.Sequences.Current(sample, step, mirror.Air) || sample.Step <= lastLineExample ||
                    distance > sample.Opener.Reach + .32f ||
                    sample.Lead.Direction == Motion.Out && distance > sample.Range) return false;
                var opener = ExactOpener(sample);
                if (!opener.IsAttack) return false;
                echoLine = sample;
                lastLineExample = sample.Step;
                int owner = llmMode ? Tactics.ActivePlanId : 0;
                playingLine = mirror.Sequences.Begin(sample, owner, step);
                Tactics.TraceSequence(playingLine);
                Tactics.ReserveFollowup(owner, true);
                Tactics.SequenceEvent(owner, step, sample, "sequence_lead");
            }

            var line = playingLine;
            var source = echoLine;
            int age = step - line.begin;
            bool Abort(string result)
            {
                EndSequence(step, result);
                return false;
            }
            if (!Imitating || !CopyOpeners || Mirror == null || (line.owner > 0) != llmMode ||
                target.Phase == FighterPhase.Down || fighter.Phase is FighterPhase.Broken or FighterPhase.Stagger
                    or FighterPhase.Dodge or FighterPhase.Down)
                return Abort("interrupted");
            if (line.opener > 0)
            {
                if (source.Launch) return Abort(line.started == line.expected ? "ended" : "air_ended");
                if (fighter.Move == null || fighter.ActionVersion != echoVersion)
                    return Abort(line.started == line.expected ? "ended" : "opener_lost");
                if (line.started >= line.expected) return true;
                if (target.IsAirborne || target.Phase == FighterPhase.Dodge) return Abort("target_lost");
                var link = source.Links[line.started - 1];
                int due = line.opener + link.Step - source.Step;
                if (step < due) return true;
                if (threat || step != due || !fighter.ResolveSequence(link, line.started, distance, out float remaining))
                    return Abort(threat ? "threat" : "link_closed");
                intent = new OpponentIntent(DuelTacticMove.GroundChain, action: link.Input,
                    branchTarget: link.To, branchReason: "demonstrated_sequence", exampleStep: link.Step,
                    branchDistance: distance, branchWindow: remaining, replaysStyle: true);
                return true;
            }

            if (!mirror.Engaged) return Abort("quiet");
            if (!mirror.Sequences.Current(source, step, mirror.Air)) return Abort("example_changed");
            if (line.owner > 0 && (Tactics.ActivePlanId != line.owner || Tactics.PauseReason != null ||
                Tactics.StrategyRemaining <= 0f)) return Abort("answer_expired");
            if (!ready || threat || fighter.IsAirborne || target.IsAirborne || target.Phase == FighterPhase.Dodge)
                return Abort("opportunity_closed");
            if (age < line.travel)
            {
                var lead = source.Lead;
                var direction = lead.Side != 0 ? Vector2.right * lead.Side :
                    lead.Direction == Motion.In ? Vector2.up : Vector2.down;
                intent = new OpponentIntent(lead.Side != 0 ? DuelTacticMove.Circle :
                    lead.Direction == Motion.In ? DuelTacticMove.Chase : DuelTacticMove.Retreat,
                    direction, gait: lead.Gait, exampleStep: lead.Begin);
                if (TraceEnabled) Decision.tactic = "copy_stride";
                return true;
            }
            if (line.rest == 0) line.rest = step;
            if (line.actualMovement * 2 < line.travel) return Abort("stride_blocked");
            if (age < line.travel + line.pause)
            {
                if (TraceEnabled) Decision.tactic = "copy_pause";
                return true;
            }
            var attack = ExactOpener(source);
            if (age != line.travel + line.pause || !attack.IsAttack || !CanStrike(attack, distance) ||
                source.Launch && !CanStartLaunch(target, source.Opener) && !CanEchoLaunch(target, distance))
                return Abort("outside_window");
            var nodes = TreeNodes;
            for (int index = 0; index < nodes.Count; ++index)
            {
                var node = nodes[index];
                if (!node.Enabled || node.Type != DuelBehavior.Strike) continue;
                if (line.owner != 0) attack = attack.WithPlan(line.owner, LineTactic);
                pendingLesson = new DuelImitation.Lesson(source.Opener, source.Step, source.Number, source.Examples,
                    -1f, distance: source.Range);
                RegisterAttack(attack, Baseline(distance, target),
                    line.owner != 0 ? OpponentTactic.LlmPlan : OpponentTactic.Imitation,
                    OpponentModel.Band(distance), false, node);
                ActiveNode = index;
                trace[index] = DuelNodeState.Success;
                if (TraceEnabled) Decision.tactic = "copy_opener";
                intent = attack;
                return true;
            }
            return Abort("attack_disabled");
        }

        private void RecordSequence(OpponentIntent intent, int step, bool started, bool branch)
        {
            if (playingLine == null) return;
            var line = playingLine;
            if (line.opener == 0)
            {
                if (step - line.begin < line.travel)
                {
                    if (intent.ExampleStep != echoLine.Lead.Begin || started)
                    {
                        EndSequence(step, "changed_stride");
                        return;
                    }
                    if (fighter.WantsMovement && fighter.ActualVelocity.sqrMagnitude > .04f)
                        line.actualMovement++;
                }
                if (step - line.begin < line.travel + line.pause) return;
                if (!started || fighter.Move != echoLine.Opener || !fighter.IsGroundOpener ||
                    intent.ExampleStep != echoLine.Step || LastChoice.PlanId != line.owner)
                {
                    EndSequence(step, "opener_rejected");
                    return;
                }
                line.opener = step;
                Tactics.SequenceEvent(line.owner, step, echoLine, "sequence_opened");
            }
            else
            {
                if (!started || fighter.Move == null) return;
                if (!branch || ContinuationExample <= 0 || !echoLine.Launch &&
                    (line.started > echoLine.Links.Count || ContinuationExample != echoLine.Links[line.started - 1].Step ||
                     fighter.Move != echoLine.Links[line.started - 1].To))
                {
                    EndSequence(step, "different_branch");
                    return;
                }
            }
            line.last = fighter.Move.name;
            line.started++;
            echoVersion = fighter.ActionVersion;
            if (line.started >= line.expected || echoLine.Launch) Tactics.ReserveFollowup(line.owner, false);
        }
    }
}
