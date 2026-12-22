using System;
using System.Collections.Generic;
using UnityEngine;

namespace DemonsWithin
{
    public sealed partial class LlmTacticsPlanner
    {
        private sealed class Turn
        {
            internal DuelMoveReport.Row Row;
            internal Window Evidence;
            internal double At;
            internal float CombatTime;
        }

        private readonly Queue<Turn> turns = new();
        private DuelMoveReport moveReport;
        internal DuelMoveReport CompletedMoves { get; private set; }
        private DuelMoveReport.Row measuring;
        private DuelBehaviorExecution occurred;
        private int lastMoveId;
        internal bool PerMove => active && !sharedSpectatorModel && !spectatorThinking &&
            spectatorRequests == null && settings?.MoveBackend != null && settingsError == null;
        internal DuelMoveReport.Row LastReading => moveReport?.Last;
        internal int PendingMoves => moveReport == null ? 0 : moveReport.moves.Count - moveReport.Seen;
        internal int MoveAge => moveReport?.Age ?? 0;
        internal int LastSeenId => moveReport?.Seen ?? 0;

        private bool FreshMove(Strategy candidate, int step)
        {
            if (Mirror?.Engaged != true || Time.realtimeSinceStartupAsDouble - candidate.Requested >= WindowSeconds)
                return false;
            return candidate.Names[0] switch {
                "bait_step" => FreshProbe(candidate),
                SequenceEcho => Mirror.Sequences.Current(candidate.Sequence, step, Mirror.Air),
                PairEcho => candidate.GroundPair.Current(style.GroundPair, step),
                GuardEcho => candidate.BeatRevision == Mirror.Cadence.Revision &&
                    Mirror.Air.Current(candidate.Lesson.Asset, candidate.AirExample, step),
                BeatStep => candidate.BeatRevision == Mirror.Cadence.Revision,
                _ => true
            };
        }

        internal void ReserveFollowup(int id, bool hold)
        {
            if (id > 0 && plan?.Id == id && plan.LiveMove) plan.SequenceReserved = hold;
        }

        internal int StringOrder(int first)
        {
            if (plan?.LiveMove != true || plan.Origin < first || plan.PauseReason != null ||
                StrategyRemaining <= 0 || plan.StartedActions.Count != 0) return 0;
            return plan.Names[0] is LeaveString or CoverString ? plan.Id : 0;
        }

        internal void ResolvedDefense(int id, int step, string result)
        {
            if (id <= 0 || moveReport == null || id > moveReport.moves.Count) return;
            var row = moveReport.moves[id - 1];
            if (row.usedAt > 0)
                Log("outcome", step, id, tactic: row.used, reason: result);
        }

        internal void ObserveActions(int step, float dt, DuelFighter player, DuelFighter demon, int p, int d,
            StrikeResult playerStrike, StrikeResult demonStrike, DuelBehaviorExecution behavior, int stepCooldownMs)
        {
            if (!PerMove) return;
            moveReport ??= new DuelMoveReport { model = settings.model, instruction = MoveInstruction };
            occurred = behavior;
            moveReport.History.Observe(step, dt, player, demon, p, d, playerStrike, demonStrike);
            moveReport.History.StepCooldownMs = stepCooldownMs;
            moveReport.History.NoteSequence(Mirror?.Sequences.Learned);
        }

        internal void NoteLift(int version) => moveReport?.History.NoteLift(version);

        internal void FinishMoveStep(int step, int playerVersion, StrikeResult playerResult, int dealt, int afterPlayer,
            int demonVersion, StrikeResult demonResult, int taken, int afterDemon)
        {
            if (moveReport == null) return;
            moveReport.Contact(step, true, playerVersion, playerResult, dealt, afterPlayer);
            moveReport.Contact(step, false, demonVersion, demonResult, taken, afterDemon);
        }

        private void StopMoves(string reason)
        {
            if (moveReport != null)
            {
                moveReport.Finish(reason, settings);
                CompletedMoves = moveReport;
            }
            if (reason == "Rematch") CompletedMoves = null;
            moveReport = null;
            turns.Clear();
            lastMoveId = 0;
            measuring = null;
        }

        private void SendMoves(Window window, DuelMoveHistory.Look look)
        {
            foreach (var start in moveReport.History.Pending)
            {
                var impacts = start.Player && start.Attack && start.Ground
                    ? moveReport.SeenImpacts(start.Clip, start.Segment, start.Step, moveReport.History.LastSwitch,
                        Time.fixedDeltaTime) : default;
                var options = MoveChoices(window, look, start, impacts, out string input, out int pairBreak, out int priorBreak,
                    out int counterProof);
                var names = Array.ConvertAll(options, c => c.reply);
                var row = new DuelMoveReport.Row {
                    id = ++lastMoveId, step = start.Step, actorVersion = start.Version, action = start.Action,
                    spacingOf = start.SpacingOf, observedMs = start.ObservedMs, motion = start.Motion,
                    attack = start.Attack, player = start.Player, asset = start.Clip, segment = start.Segment,
                    fromStep = look.First, observation = input, options = options, pairBreak = pairBreak, priorBreak = priorBreak,
                    counterProof = counterProof,
                    distanceCm = Mathf.RoundToInt(window.endMetres * 100),
                    Ticket = DuelLocalInference.Send(settings, MoveInstruction, input, names)
                };
                DuelMoveReport.AttachHistory(row, impacts);
                moveReport.Add(row, occurred);
                turns.Enqueue(new Turn { Row = row, At = Time.realtimeSinceStartupAsDouble,
                    CombatTime = fightTime, Evidence = window });
                measuring = row;
                requestedWindow = window;
                Log("request", start.Step, row.id, window.number, offers: names, context: input,
                    basis: row.spacingOf > 0 ? "spacing" : start.Player ? "player_move" : "demon_move",
                    evidence: row.spacingOf > 0 ? new[] { row.spacingOf, row.step } : new[] { start.Step });
                measuring = null;
                requestedWindow = null;
                Status = "Thinking";
            }
        }

        private void ReceiveMoves(int step, DuelFighter player, DuelFighter demon)
        {
            while (turns.Count > 0)
            {
                var turn = turns.Peek();
                var row = turn.Row;
                if (!row.Ticket.Completion.IsCompleted) return;
                if (row.answer == null)
                {
                    row.Read();
                    row.receivedAt = step;
                    row.polledMs = row.Ticket.Age;
                    moveReport.Seen++;
                    moveReport.Last = row;
                }
                // A fast response is still subject to the visual recognition delay.
                // Do not turn recognition of a new clip into a same-tick defense.
                if (row.player && row.attack && row.actorVersion == player.ActionVersion &&
                    player.Move != null && player.Phase is FighterPhase.Windup or FighterPhase.Active &&
                    fightTime - turn.CombatTime < .30f && row.Ticket.Age < DuelLocalInference.MaxAgeMs) return;
                turns.Dequeue();
                measuring = row;
                AcceptMove(turn, step, player, demon);
                measuring = null;
            }
        }

        private void AcceptMove(Turn turn, int step, DuelFighter player, DuelFighter demon)
        {
            var row = turn.Row;
            var sample = turn.Evidence;
            row.reviewedAt = step;
            row.reviewCm = Mathf.RoundToInt(windows.Distance * 100f);
            var answer = row.answer;
            var choice = row.selection;
            int latency = answer.elapsedMs;
            int delay = Math.Max(0, row.polledMs - latency);
            void Decline(string code, string description)
            {
                row.verdict = description;
                Log("rejected", step, row.id, sample.number, tactic: choice?.tactic, reason: code, latency: latency, dispatch: delay);
                if (plan == null) Status = "Observing";
            }

            if (choice == null)
            {
                LastServiceIssue = answer.complete ? "回答格式有误" : "模型未完成";
                Decline(answer.error ?? "Invalid answer", LastServiceIssue);
                return;
            }
            LastServiceIssue = null;
            SelectedCount++;
            bool returnAfterStep = choice.label == ChangeReturn && choice.follow == RecoveryBranch &&
                choice.goal == "read_style" && choice.tactic == "bait_step";
            string[] names = returnAfterStep ? new[] { choice.tactic, choice.follow } : new[] { choice.tactic };
            var evidence = new[] { row.step };
            Log("selected", step, row.id, sample.number, tactic: choice.tactic, goal: choice.goal,
                branches: names, latency: latency, dispatch: delay, evidence: evidence, context: answer.text);
            if (row.Ticket.Age >= DuelLocalInference.MaxAgeMs || fightTime - turn.CombatTime >= WindowSeconds)
            {
                Decline("Answer arrived late", "已过时");
                return;
            }
            if (choice.tactic is "observe_only" or "keep_space" ||
                Mirror == null || !Mirror.Engaged || player == null || demon == null ||
                player.Health <= 0 || demon.Health <= 0)
            {
                Decline("Player disengaged", "已收手");
                return;
            }

            if (choice.tactic == DuelApproach.Draw && moveReport.History.LastAttackStep == spacing.drewAgainst)
            {
                Decline("already_feinted", "本次交锋已试探");
                return;
            }
            if (row.spacingOf > 0 && !SpacingCurrent(row, player, demon, turn.CombatTime))
            {
                Decline("spacing_changed", "收招后的走位已变化");
                return;
            }

            // Reject an impossible arrival before it can replace a still
            // useful answer. Threats remain the perception layer's decision.
            if (choice.tactic == DuelApproach.Blink &&
                (player.Phase == FighterPhase.Guard || !demon.CanBlinkAt(player)))
            {
                Decline("entry_blink", player.Phase == FighterPhase.Guard ? "对方已架防" : "已错过闪身距离或冷却未结束");
                return;
            }
            if (choice.tactic == DuelApproach.Blink && !demon.CanIntercept(player))
            {
                Decline("entry_escaping", "按当前速度，闪身后够不到");
                return;
            }
            if (DuelApproach.Locomotion(choice.tactic) && choice.goal == MoveGoal &&
                (player.IsAirborne || demon.IsAirborne || !DuelApproach.Fits(choice.tactic, windows.Distance)))
            {
                Decline("entry_changed", "走位条件已变化");
                return;
            }

            int revision = sample.afterMiss?.revision ?? -1;
            if (!BranchMoves.TryGetValue(choice.tactic, out var move) ||
                choice.goal == "read_style" && !StillValid(sample.lesson) ||
                IsProbeLabel(choice.label) && (row.openingNumber != moveReport.History.Openers ||
                    row.openingNumber == lastProbeOpener) ||
                !FreshReply(choice.goal, revision) ||
                choice.tactic == SequenceEcho && !Mirror.Sequences.Current(sample.sequence, step, Mirror.Air) ||
                choice.tactic == PairEcho && !sample.groundPair.Current(style.GroundPair, step) ||
                choice.tactic is GuardEcho or BeatStep && sample.style.beatRevision != Mirror.Cadence.Revision ||
                !PremiseHolds(choice.goal, default, player, windows.Distance, windows.Threat))
            {
                Decline("Strategy premise changed", "局势变化");
                return;
            }

            var candidate = new Strategy {
                Id = row.id, Window = sample.number, Goal = choice.goal, Names = names,
                Branches = returnAfterStep ? new[] { move, BranchMoves[RecoveryBranch] } : new[] { move },
                Lesson = sample.lesson, GroundPair = sample.groundPair, Sequence = sample.sequence,
                BeatRevision = sample.style?.beatRevision ?? 0, AirExample = sample.style?.airExample ?? 0,
                ReplyRevision = revision, Requested = turn.At, Expires = turn.CombatTime + WindowSeconds,
                LiveMove = true, Origin = row.step
            };
            // A reply to our own swing can advise the next action. It cannot cut
            // an executed string short or restart the same forecast.
            var rhythm = Mirror.Cadence;
            bool reserved = plan != null && (plan.SequenceReserved || rhythm.Committed ||
                OwnsReturn && choice.tactic is not (CoverString or LeaveString) ||
                plan.Names[0] == GuardEcho && rhythm.Recent?.reserved == plan.Id &&
                (rhythm.Preparing || rhythm.AnswerReady) ||
                !row.player && plan.Goal == "read_style" && plan.StartedActions.Count == 0);
            if (plan != null && !reserved && !ReserveForDefense(candidate, row, step))
                EndPlan(step, "New move read");
            DiscardQueued(step, "Newer move read");
            Log(plan == null ? "accepted" : "queued", step, row.id, sample.number, goal: candidate.Goal,
                branches: names, latency: latency, dispatch: delay, evidence: evidence);
            if (plan == null) Activate(candidate, step);
            else queuedPlan = candidate;
        }
    }
}
