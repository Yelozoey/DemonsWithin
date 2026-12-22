using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace DemonsWithin
{
    public sealed partial class DuelFighter
    {
        // A public link is a route that a new, unbuffered press could take on
        // this frame. No inspection of any queued input, branch or intent.
        internal bool ShowsGroundLink(DuelFighter target)
        {
            if (Move == null || Move.Space != ActionSpace.Ground || ComboLength != 1 ||
                ActiveAttackStyle == null || PrimaryCombo == null || strikeResult != StrikeResult.Hit ||
                IsAirborne || target.IsAirborne || target.Health <= 0 ||
                target.Phase is FighterPhase.Down or FighterPhase.Dodge or FighterPhase.Parry or FighterPhase.Mikiri ||
                Phase is not (FighterPhase.Active or FighterPhase.Recovery)) return false;
            int frame = Mathf.FloorToInt(ActionFrame);
            var link = PrimaryCombo.Resolve(Move, DuelAction.Quick, frame, frame, strikeResult, out _,
                roundRules.GroundComboWindowScale);
            return link != null && link.To.Space == ActionSpace.Ground && CanBeginInSpace(link.To) &&
                Planar(target.transform.position - transform.position).magnitude <= link.To.Reach;
        }
    }

    // This is the public record of a duel. Never pass a command, a pending
    // branch or the future strike clock into the model.
    internal sealed class DuelMoveHistory
    {
        internal readonly struct Start
        {
            internal readonly bool Player;
            internal readonly int Step, Version, Segment;
            internal readonly int SpacingOf, ObservedMs;
            internal readonly DuelFootwork.Motion Motion;
            internal readonly string Clip, Action;
            internal readonly bool Attack, Ground;
            internal Start(DuelFighter actor, bool player, int step)
            {
                this = default;
                Player = player;
                Step = step;
                Version = actor.ActionVersion;
                Segment = actor.Move == null ? 0 : actor.ComboLength;
                Clip = actor.CurrentAction?.name ?? actor.Phase.ToString();
                Action = Describe(actor);
                Attack = actor.Move != null;
                Ground = actor.Move?.Space == ActionSpace.Ground;
            }

            // An additional observation, never an attack, guard press or opener.
            internal Start(DuelFighter player, int step, int source, DuelFootwork.Motion motion, int ms)
            {
                this = default;
                Player = true;
                Step = step;
                Version = player.ActionVersion;
                SpacingOf = source;
                ObservedMs = ms;
                Motion = motion;
                Clip = "spacing";
                Action = motion switch {
                    DuelFootwork.Motion.Out => "收招后后撤",
                    DuelFootwork.Motion.Left => "收招后向左绕步",
                    DuelFootwork.Motion.Right => "收招后向右绕步",
                    _ => "收招后持续架防"
                };
            }
        }

        private struct Frame
        {
            internal int Step;
            internal bool Hit, Took, Block, Side, Run, Back, Guard, Air;
            internal bool Attack, Dodge, Consecutive;
        }

        private readonly Queue<Frame> recent = new(160);
        internal readonly List<Start> Pending = new(2);
        internal readonly int[] Styles = new int[4];
        internal int PlayerAttacks, DemonAttacks, Openers, Strings, LongStrings, Launches, Dives, Defenses;
        internal int Landed, Suffered, Longest, Left, Right, Retreat, Travel, Moving, Hands, Crossed;
        internal int LastAttackStep, LastDemonStep, LastIncomingStep, LastSwitch, FormStreak;
        internal int LastGroundStep;
        internal int AfterGuard, AfterGuardHits;
        private int lastGuard, guardReply;
        private float shieldTime;
        internal int LastStep, HeldTimes, Evades, AirStrings, NearOpeners, FarOpeners;
        internal int LiftChances, GroundStops, GroundFollows, GroundInterrupted;
        internal int GroundChances => GroundStops + GroundFollows;
        internal int StrideExamples, StridePauseMs, StrideLength;
        internal string StrideDirection;
        private int strideExample;
        internal bool EarlierStride => strideExample > 0 && LastSwitch > strideExample;
        internal int StrideStep => strideExample;
        internal int FirstForm = -1, FirstStreak;
        internal int LastForm => lastForm;
        private int switchPeriod, matchingChanges;
        // A run is confirmed by the first different opener. Follow-up hits
        // and the current unfinished run never count as further evidence.
        internal int SwitchExamples => matchingChanges >= 3 && FormStreak <= switchPeriod ? matchingChanges : 0;
        internal int SwitchPeriod => SwitchExamples == 0 ? 0 : switchPeriod;
        internal string SwitchFact => SwitchExamples == 0 ? null :
            $"最近{SwitchExamples}次换流式前，都连续用原流式起手{SwitchPeriod}次。";
        // This is a comparison of completed counts only. It neither selects
        // an answer nor claims the player will change on the next move.
        internal string SwitchComparison => SwitchExamples == 0 ? null :
            FormStreak == SwitchPeriod ? "这轮与之前一样长。" : $"这轮比之前少{SwitchPeriod - FormStreak}次。";
        internal string SwitchRead => SwitchExamples == 0 ? null :
            $"你最近{SwitchExamples}次换流式前，都用同一流式连续起手{SwitchPeriod}次。";

        internal void NoteForm(int form, int step)
        {
            if (Openers == 0) FirstForm = form;
            if (form >= 0 && form == FirstForm && FirstStreak == Openers) FirstStreak++;
            if (form < 0) switchPeriod = matchingChanges = 0;
            if (lastForm >= 0 && form >= 0 && lastForm != form)
            {
                matchingChanges = switchPeriod == FormStreak ? matchingChanges + 1 : 1;
                switchPeriod = FormStreak;
                Crossed++;
                LastSwitch = step;
            }
            FormStreak = lastForm == form ? FormStreak + 1 : 1;
            lastForm = form;
            if (form >= 0) Styles[form]++;
            Openers++;
        }
        internal float GuardRisk;
        internal int StepCooldownMs;
        // Only independent ground openers. No follow-ups, guard entries or votes.
        internal readonly List<int> OpeningCentimetres = new(24);
        private int fourthRecentStep;
        private readonly int[] latestOpeners = new int[4];
        internal bool OldFootwork => fourthRecentStep > 0 && strideExample < fourthRecentStep;

        internal void RecordRange(int step, float metres)
        {
            latestOpeners[OpeningCentimetres.Count % 4] = step;
            OpeningCentimetres.Add(Mathf.RoundToInt(metres * 100));
            if (OpeningCentimetres.Count >= 4)
                fourthRecentStep = latestOpeners[OpeningCentimetres.Count % 4];
        }

        // Two disjoint samples. The middle distance and a single missed or
        // unusually long opener cannot turn a close fighter into a ranged one.
        internal int RangeChange
        {
            get
            {
                int n = OpeningCentimetres.Count;
                if (n < 7) return 0;
                int begin = 0, end = 0;
                for (int i = 0; i < 3; ++i) begin += Band(OpeningCentimetres[i]);
                for (int i = n - 4; i < n; ++i)
                {
                    int band = Band(OpeningCentimetres[i]);
                    if (band * begin < 0) end += band;
                }
                return Math.Abs(begin) == 3 && Math.Abs(end) >= 3 ? end : 0;

                static int Band(int cm) => cm < 165 ? -1 : cm > 240 ? 1 : 0;
            }
        }
        private int segment, lastForm = -1;
        private bool guardLeft, guardRight, sawAir;
        private int groundVersion = -1, launchVersion = -1;
        private bool sawWindow, landedFirst, lifted;
        internal string Form => Style(lastForm);
        internal int Dominant
        {
            get
            {
                int best = -1;
                for (int n = 0; n < Styles.Length; ++n)
                    if (Styles[n] > 0 && (best < 0 || Styles[n] > Styles[best])) best = n;
                return best;
            }
        }

        internal static string Style(int id) => id switch
        {
            0 => "拳势", 1 => "弹踢", 2 => "旋踢", 3 => "扫踢", _ => "散招"
        };

        private static int FormIndex(DuelFighter actor)
        {
            for (int i = 0; i < Mathf.Min(4, actor.StyleCount); ++i)
                if (actor.ActiveAttackStyle != null && actor.Loadout.Styles[i] == actor.ActiveAttackStyle)
                    return i;
            return -1;
        }

        private static string Describe(DuelFighter actor)
        {
            var move = actor.Move;
            if (move == null)
            {
                if (actor.CurrentAction != null && actor.CurrentAction == actor.Loadout.Air?.Dive) return "下砸起跳";
                return actor.Phase switch
                {
                    FighterPhase.Dodge => actor.IsSliding ? "滑步" : "闪避",
                    FighterPhase.Parry => "弹反", FighterPhase.Mikiri => "识破", _ => "架防"
                };
            }
            if (move.Action == DuelAction.AirDive) return "下砸落点";
            if (move.Space == ActionSpace.GroundLaunch) return Style(FormIndex(actor)) + "挑空";
            if (move.Space == ActionSpace.Air) return "空连第" + actor.ComboLength + "段";
            if (move.IsThrust) return "突刺";
            if (move.Action == DuelAction.Delayed) return "延迟击";
            if (move.Action == DuelAction.BlinkStrike) return "闪身拳";
            return Style(FormIndex(actor)) + "第" + actor.ComboLength + "段";
        }

        private bool Record(DuelFighter actor, bool player, int version, int step, ref bool guarding)
        {
            bool entersGuard = !guarding && actor.Phase == FighterPhase.Guard;
            guarding = actor.Phase == FighterPhase.Guard;
            bool start = version != actor.ActionVersion;
            bool defense = start && actor.Phase is FighterPhase.Dodge or FighterPhase.Parry or FighterPhase.Mikiri;
            bool dive = start && actor.CurrentAction != null && actor.CurrentAction == actor.Loadout.Air?.Dive;
            bool attack = start && actor.Move != null;
            if (!attack && !defense && !entersGuard && !dive) return false;
            Pending.Add(new Start(actor, player, step));
            if (player && (defense || entersGuard))
            {
                Defenses++;
                if (entersGuard) HeldTimes++;
                if (actor.Phase == FighterPhase.Dodge) Evades++;
            }
            return attack;
        }

        internal void NoteSequence(DuelSequenceMemory.Sample example)
        {
            if (example == null || example.Step <= strideExample || example.Examples < 2) return;
            // A newer independently repeated pattern can supersede an older
            // long streak. Keep the old count attached to its actual example.
            if (example.Examples < StrideExamples && !EarlierStride &&
                LlmTacticsPlanner.Direction(example.Lead) == StrideDirection) return;
            strideExample = example.Step;
            StrideExamples = example.Examples;
            StridePauseMs = Mathf.RoundToInt(example.Lead.Pause * Time.fixedDeltaTime * 1000);
            StrideLength = example.Length;
            StrideDirection = LlmTacticsPlanner.Direction(example.Lead);
        }

        internal void NoteLift(int version)
        {
            if (version != launchVersion || lifted) return;
            LiftChances++;
            lifted = true;
        }

        private void ObserveGroundChoice(DuelFighter actor, DuelFighter target, bool start,
            StrikeResult attack, StrikeResult reply)
        {
            if (start && actor.IsGroundOpener)
            {
                groundVersion = actor.Move.Space == ActionSpace.Ground && actor.ActiveAttackStyle != null
                    ? actor.ActionVersion : -1;
                sawWindow = landedFirst = false;
            }
            if (groundVersion < 0) return;
            if (groundVersion != actor.ActionVersion)
            {
                // A buffered continuation may start before the first frame on
                // which an unbuffered link could be seen. The start is evidence.
                if (start && landedFirst && actor.ComboLength == 2 && actor.Move.Space == ActionSpace.Ground)
                    GroundFollows++;
                else if (sawWindow && actor.CanAct && !actor.IsAirborne && actor.Move == null &&
                    reply != StrikeResult.Hit && target.Health > 0) GroundStops++;
                else if (landedFirst && actor.Phase is FighterPhase.Stagger or FighterPhase.Broken or FighterPhase.Down)
                    GroundInterrupted++;
                groundVersion = -1;
                return;
            }
            if (reply == StrikeResult.Hit || attack is StrikeResult.Parried or StrikeResult.Mikiri)
            {
                if (reply == StrikeResult.Hit && (landedFirst || attack == StrikeResult.Hit)) GroundInterrupted++;
                groundVersion = -1;
                return;
            }
            if (attack == StrikeResult.Hit) landedFirst = true;
            if (landedFirst && !sawWindow) sawWindow = actor.ShowsGroundLink(target);
        }

        private void ObserveShield(DuelFighter player, bool attacking, StrikeResult impact, int step, float dt)
        {
            if (player.Phase == FighterPhase.Guard)
            {
                shieldTime += dt;
                if (shieldTime >= .24f) lastGuard = step;
            }
            else shieldTime = 0f;
            if (attacking)
            {
                guardReply = 0;
                if (player.IsGroundOpener && lastGuard > 0 && (step - lastGuard) * dt <= .52f)
                {
                    ++AfterGuard;
                    guardReply = player.ActionVersion;
                }
                lastGuard = 0;
            }
            if (player.Phase is FighterPhase.Dodge or FighterPhase.Down or FighterPhase.Stagger or FighterPhase.Broken ||
                player.IsAirborne) lastGuard = 0;
            if (guardReply > 0 && player.ActionVersion == guardReply && impact == StrikeResult.Hit)
            {
                ++AfterGuardHits;
                guardReply = 0;
            }
        }

        internal void Observe(int step, float delta, DuelFighter player, DuelFighter demon,
            int before, int otherBefore, StrikeResult fromPlayer, StrikeResult fromDemon)
        {
            Pending.Clear();
            LastStep = step;
            GuardRisk = demon.Posture / Mathf.Max(1f, demon.CurrentMaxPosture);
            bool attacking = Record(player, true, before, step, ref guardLeft);
            ObserveShield(player, attacking, fromPlayer, step, delta);
            ObserveGroundChoice(player, demon, attacking, fromPlayer, fromDemon);
            if (Record(demon, false, otherBefore, step, ref guardRight))
            {
                DemonAttacks++;
                LastDemonStep = step;
            }
            if (attacking)
            {
                PlayerAttacks++;
                LastAttackStep = step;
                if (player.Move.Space == ActionSpace.Ground) LastGroundStep = step;
                if (player.IsGroundOpener)
                {
                    NoteForm(FormIndex(player), step);
                    float distance = Vector3.ProjectOnPlane(player.transform.position - demon.transform.position, Vector3.up).magnitude;
                    RecordRange(step, distance);
                    if (distance < 1.65f) NearOpeners++;
                    if (distance > 2.4f) FarOpeners++;
                    launchVersion = player.Move.Space == ActionSpace.GroundLaunch ? player.ActionVersion : -1;
                    if (launchVersion >= 0) Launches++;
                    lifted = false;
                    segment = 1;
                    sawAir = false;
                }
                else if (segment > 0 && (player.ComboLength > 1 || player.Move.Action == DuelAction.AirDive))
                {
                    segment++;
                    if (segment == 2) Strings++;
                    if (segment == 3) LongStrings++;
                    if (lifted && !sawAir && player.Move.Space == ActionSpace.Air && player.Move.Action != DuelAction.AirDive)
                    {
                        AirStrings++;
                        sawAir = true;
                    }
                    if (player.Move.Action == DuelAction.AirDive && sawAir && lifted)
                    {
                        Dives++;
                        lifted = false;
                    }
                }
                Longest = Math.Max(Longest, segment);
            }
            if (fromPlayer == StrikeResult.Hit) Landed++;
            if (fromPlayer is StrikeResult.Hit or StrikeResult.Guarded) LastIncomingStep = step;
            if (fromDemon == StrikeResult.Hit) Suffered++;

            var direction = DuelFootwork.Measure(player, demon);
            if (direction == DuelFootwork.Motion.Left) Left++;
            if (direction == DuelFootwork.Motion.Right) Right++;
            if (direction == DuelFootwork.Motion.Out) Retreat++;
            bool moved = direction is not (DuelFootwork.Motion.Still or DuelFootwork.Motion.Guard);
            if (moved) Moving++;
            if (player.CanAct && !player.IsAirborne) Travel++;
            if (player.Phase == FighterPhase.Guard) Hands++;

            recent.Enqueue(new Frame {
                Step = step, Attack = attacking, Dodge = player.ActionVersion != before && player.Phase == FighterPhase.Dodge,
                Hit = fromPlayer == StrikeResult.Hit, Took = fromDemon == StrikeResult.Hit,
                Block = fromPlayer == StrikeResult.Guarded, Guard = player.Phase == FighterPhase.Guard,
                Air = player.IsAirborne, Side = direction is DuelFootwork.Motion.Left or DuelFootwork.Motion.Right,
                Run = moved && player.Running, Back = direction == DuelFootwork.Motion.Out,
                Consecutive = attacking && player.ComboLength > 1 && player.Move.Space == ActionSpace.Ground
            });
            int cutoff = step - Mathf.RoundToInt(LlmTacticsPlanner.WindowSeconds / delta);
            while (recent.Count > 0 && recent.Peek().Step <= cutoff) recent.Dequeue();
        }

        internal readonly struct Look
        {
            internal readonly int First, Starts, Steps, GroundLinks, Hits, Blocks, Hurt, Sidesteps, Back, Guard, Air, Run, Dodges;
            internal Look(DuelMoveHistory history)
            {
                this = default;
                First = history.recent.Peek().Step;
                Steps = history.recent.Count;
                foreach (var f in history.recent)
                {
                    if (f.Attack) Starts++;
                    if (f.Dodge) Dodges++;
                    if (f.Consecutive && !f.Air) GroundLinks++;
                    if (f.Hit) Hits++;
                    if (f.Block) Blocks++;
                    if (f.Took) Hurt++;
                    if (f.Guard) Guard++;
                    if (f.Air) Air++;
                    if (f.Side) Sidesteps++;
                    if (f.Back) Back++;
                    if (f.Run) Run++;
                }
            }
        }

        internal string Description()
        {
            var s = new StringBuilder();
            if (Openers == 0) s.Append(PlayerAttacks == 0 ? "没有主动出招。" : "没有地面起手。");
            if (Openers > 0)
            {
                s.Append("起手 ").Append(Openers).Append(" 次");
                if (Dominant >= 0) s.Append("，其中").Append(Style(Dominant)).Append(' ').Append(Styles[Dominant]).Append(" 次");
                s.Append("。接第二招 ").Append(Strings).Append(" 次，打到第三招 ").Append(LongStrings).Append(" 次。");
                s.Append("最长 ").Append(Longest).Append(" 招。起手低于 1.65 米 ").Append(NearOpeners)
                    .Append(" 次，超过 2.4 米 ").Append(FarOpeners).Append(" 次。");
                if (RangeChange != 0)
                    s.Append(RangeChange > 0 ? "最初三次都在近身，" : "最初三次都在2.4米外，")
                        .Append("最近四次有").Append(Math.Abs(RangeChange))
                        .Append(RangeChange > 0 ? "次在2.4米外起手。" : "次在近身起手。");
                if (GroundChances > 0) s.Append("地面首击命中且能续招的 ").Append(GroundChances)
                    .Append(" 次中，续招 ").Append(GroundFollows).Append(" 次，收手 ").Append(GroundStops).Append(" 次。");
                if (GroundInterrupted > 0) s.Append("另有 ").Append(GroundInterrupted)
                    .Append(" 次地面首击命中后被反打，未计入收手。");
                if (Launches > 0) s.Append("尝试挑空 ").Append(Launches).Append(" 次，能追击 ").Append(LiftChances)
                    .Append(" 次，接空连 ").Append(AirStrings)
                    .Append(" 次，空连后下砸 ").Append(Dives).Append(" 次。");
                if (Crossed > 0 && lastForm >= 0)
                {
                    if (FirstStreak >= 2)
                        s.Append("最初 ").Append(FirstStreak).Append(" 次用").Append(Style(FirstForm)).Append("。");
                    s.Append("更换起手流式 ").Append(Crossed).Append(" 次，最后连续 ").Append(FormStreak)
                        .Append(" 次用").Append(Form).Append("。");
                    s.Append(SwitchFact);
                }
            }
            if (StrideExamples >= 2)
                s.Append(EarlierStride ? "换招前，" : "").Append(StrideDirection).Append("后出招的相似节奏出现 ").Append(StrideExamples)
                    .Append(" 次，最近一次停顿 ").Append(StridePauseMs).Append(" 毫秒，再打出 ")
                    .Append(StrideLength).Append(" 招。");
            if (Defenses > 0) s.Append("进入架防 ").Append(HeldTimes).Append(" 次，闪避 ").Append(Evades).Append(" 次。");
            if (Left + Right > 0)
                s.Append("横移向左 ").Append((Left * Time.fixedDeltaTime).ToString("F1")).Append(" 秒，向右 ")
                    .Append((Right * Time.fixedDeltaTime).ToString("F1")).Append(" 秒。");
            if (Retreat > 0) s.Append("后撤 ").Append((Retreat * Time.fixedDeltaTime).ToString("F1")).Append(" 秒。");
            return s.ToString();
        }
    }
}
