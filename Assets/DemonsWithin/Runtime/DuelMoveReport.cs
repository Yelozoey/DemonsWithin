using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;

namespace DemonsWithin
{
    // The record outlives its battle. Old tickets can finish and be inspected,
    // but their results never flow into the next battle's policy.
    [Serializable]
    internal sealed partial class DuelMoveReport
    {
        [Serializable]
        internal sealed class Option
        {
            public string label, reply, focus, evidence, intent, goal, tactic, follow;
        }

        [Serializable]
        internal sealed class Row
        {
            public int id, step, actorVersion, segment, fromStep, receivedAt, polledMs, appliedAt, usedAt, contactAt;
            public int spacingOf, observedMs, reviewedAt, reviewCm;
            public DuelFootwork.Motion motion;
            public bool attack, player;
            public bool recovered;
            public int distanceCm;
            public Travel travel;
            public string entryWait;
            public int openingNumber, voluntaryStops, interruptedBy, pairBreak, priorBreak, counterProof;
            public int pairWaitFrom, pairWaitLast, pairExampleStart, pairExampleEnd, pairPrevious;
            public int firstImpact, secondImpact, firstDamage, secondDamage, impacts;
            public string firstResult, secondResult;
            public int priorImpact, latestImpact, expectedGap, guardReadFrom, guardReadLast;
            public int repeatGuardSource, repeatGuardFrom, repeatGuardLast;
            public int coverLoss, coverPlan, coverStart, coverLast;
            public int defenseSeen, defenseDelayMs, defensePrior, defenseVersion;
            public string defenseBasis;
            public int prepareAt, prepareDelayMs;
            public bool wideDefense;
            public int baitSteps, baitLastStep;
            public int baitReplyStep, baitReplySegment, baitReplyContacts, baitReplyLoss;
            public string baitReplyLast;
            public int baitCounterAt, baitCounterVersion, baitDefenses, protectedProbe;
            public string baitCounterReason;
            public int baitWatchStep, baitWatchSegment, baitWatchVersion;
            public string baitWatchResult;
            [NonSerialized] internal DuelStyle WatchedStyle;
            public float baitMetres;
            public string baitBlock, baitOutcome;
            public bool baitWithDefense;
            public float postureAtDefense;
            public int originPlan, parentPlan, exampleStep, resolvedAt, damage, linkedAttacks, linkedDamage;
            public int followedTravel;
            public string strike;
            public string action, asset, observation, verdict, used, outcome, interruption;
            public Option[] options;
            public Option selection;
            public DuelSequenceMemory.Replay sequence;
            public DuelLocalInference.Answer answer;
            [NonSerialized] internal DuelLocalInference.Ticket Ticket;

            internal void Read()
            {
                if (answer != null) return;
                answer = Ticket.Completion.GetAwaiter().GetResult();
                if (!answer.complete) return;
                foreach (var option in options)
                    if (answer.text == "\"" + option.reply + "\"")
                    {
                        selection = option;
                        break;
                    }
            }

            internal string Status => answer == null ? "等待回答" : !answer.complete ? "请求未完成" :
                selection == null ? "格式不符" : recovered ? "重启后补答" :
                usedAt > 0 ? "已执行" : appliedAt > 0 ? "采纳未执行" : "未采纳";
            internal string Note
            {
                get
                {
                    if (travel is { planId: > 0 }) return travel.Note();
                    string text = usedAt > 0 ? Translate(outcome) : Translate(interruption ?? verdict);
                    if (coverStart > 0) return $"沿用第 {coverPlan} 条架防，上次反击被第 {coverLoss} 条打断 · {text}";
                    if (usedAt == 0 && !string.IsNullOrEmpty(entryWait)) return text + " · " + Translate(entryWait);
                    if (usedAt > 0 && used == "bait_step")
                    {
                        string timing = baitReplyStep == usedAt ? "双方同时起动，" :
                            baitReplySegment > 1 ? $"对方续到第 {baitReplySegment} 招，" :
                            baitReplySegment == 1 ? "对方另起一套，" : "";
                        string late = baitReplyContacts > 1 ?
                            $"，末次{(baitReplyLast == "Hit" ? "受击" : Translate(baitReplyLast))}" : "";
                        string lost = baitReplyLoss > 0 ? $"，承伤 {baitReplyLoss} 点" : "";
                        if (baitDefenses > 0) late += $"，途中应变防守 {baitDefenses} 次";
                        if (baitWatchSegment > baitReplySegment) late += $"，继续等到第 {baitWatchSegment} 招";
                        string counter = baitCounterAt > 0 ? $"，反击起手，后续共造成 {linkedDamage} 点伤害" :
                            !string.IsNullOrEmpty(baitCounterReason) ? $"，未反击（{Translate(baitCounterReason)}）" : "";
                        return $"后退 {Mathf.RoundToInt(baitMetres * 100f)} 厘米，{timing}{BaitResult()}{late}{lost}{counter}";
                    }
                    if (usedAt == 0 && !string.IsNullOrEmpty(baitBlock))
                        return text + " · " + Translate(baitBlock);
                    if (defenseSeen > 0 && usedAt == defenseSeen)
                        return (repeatGuardSource == 0 ? "" : $"记住第 {repeatGuardSource} 条漏防，继续架防 · ") +
                            (protectedProbe == 0 ? "" : $"承接第 {protectedProbe} 条退步判断 · ") +
                            (wideDefense ? "长侧闪 · " : "") + Contacts();
                    if (prepareAt > 0)
                        return $"本地预备架防 · {Contacts()}。{(usedAt > 0 ? "随后执行" : "未执行")} · {text}";
                    if (guardReadFrom > 0) return $"续防 · {Contacts()}。{text}";
                    return text;
                }
            }

            private string BaitResult() => baitOutcome switch {
                "Miss" => baitWithDefense ? "配合防守后对方打空" : "对方打空",
                "no_response" => "观察期内没有新的地面攻击",
                "interrupted" or "superseded" => "试探中断",
                "Hit" => "仍被打中", "Guarded" => "随后挡住", "Dodged" => "随后闪开",
                null or "" => "尚无后续结果", _ => Translate(baitOutcome)
            };

            private string Contacts()
            {
                string ContactText(string result, int loss)
                {
                    string effect = result == "Hit" ? "受击" : Translate(result);
                    return loss > 0 ? $"{effect}扣 {loss} 点" : effect;
                }
                if (impacts == 0) return "这招没有接触";
                string first = ContactText(firstResult, firstDamage);
                if (impacts == 1) return first;
                return first + " → " + ContactText(secondResult, secondDamage) +
                    (impacts > 2 ? $"，共 {impacts} 次接触" : "");
            }
            internal string Footwork
            {
                get
                {
                    var s = sequence;
                    if (s == null || s.begin <= 0) return null;
                    string direction = s.direction switch { "Left" => "左移", "Right" => "右移", "In" => "上步", _ => "退步" };
                    string pause = s.opener > s.rest && s.rest > 0 ? $"停步 {(s.opener - s.rest) * 20} 毫秒" :
                        s.opener == 0 ? "未起手" : "直接起手";
                    string result = s.result switch {
                        "ended" => "已结束", "round_ended" => "对局结束", "hit" => "被反打",
                        "interrupted" or "opportunity_closed" or "threat" => "中途被打断或需要防守",
                        "link_closed" or "different_branch" => "原连段中止，后续招式另计",
                        "quiet" => "对方已收手", "example_changed" or "changed_stride" => "原习惯或步法已变化",
                        "outside_window" or "answer_expired" or "target_lost" => "失去出手机会",
                        "stride_blocked" => "步法受阻", "attack_disabled" or "opener_rejected" => "起手未成功",
                        "air_ended" or "opener_lost" => "未完成原连段", _ => "记录截止"
                    };
                    return $"示范第 {s.previous}、{s.example} 步　·　{direction}指令 {s.travel * 20} 毫秒，" +
                        $"实际移动 {s.actualMovement * 20} 毫秒　·　{pause}　·　同一示范 {s.started}/{s.expected} 招　·　{result}";
                }
            }
            internal static string Translate(string reason) => reason switch {
                "style_changed" or "opener_changed" => "起手已变", "bait_rest" => "试探冷却",
                "cover_not_started" => "防守未启动", "cover_not_seen" => "防守与来招不匹配",
                "cover_expired" => "防守时原计划已过期", "Defense committed" => "已开始防守",
                "incoming_threat" => "攻击逼近", "previous_probe" => "仍在观察上次试探",
                "too_close" => "距离过近", "too_far" => "距离过远",
                "retreat_ended" => "退步已结束", "not_grounded_ready" => "对方在空中或架防",
                "wait_player" => "等对方收招", "fighter_committed" => "心魔还没收招",
                "ready" => "有机会但没有后退",
                "no_opening" => "未等到收招", "new_swing" => "对方已换招",
                "simultaneous" => "同时起手", "counter_interrupted" => "动作被打断",
                "off_ground" => "已离地", "outside_reach" => "够不到",
                "counter_expired" => "机会已过", "other_attack" => "已用其他招式",
                "counter_unsafe" => "仍有威胁",
                null or "" => "—", "Hit" => "命中", "Guarded" => "格挡", "Dodged" => "闪避",
                "Miss" => "落空", "Parried" => "弹反", "Mikiri" => "识破", "BusyAtTell" => "出招时对方已有动作",
                "Hit reaction" => "正在受击", "Posture broken" => "破防", "Emergency defense" => "临时防守",
                "New move read" or "Newer move read" => "新判断接替",
                "Queued strategy became stale" => "等待时局势已变",
                "entry_arrived" => "进入出招距离", "entry_drawn" => "进退试探结束", "entry_orbited" => "绕侧结束",
                "entry_blocked" => "路线受阻", "entry_occupied" => "正在执行连招", "entry_guard" => "对方已架防",
                "entry_mirror" => "等待回应时机", "entry_reacting" => "来招逼近，先应对", "entry_changed" => "距离已变化",
                "entry_observe" => "正在跟随防守", "entry_rest" => "出手间隔未到", "entry_blink" => "闪身拳当前不可用",
                "entry_timeout" => "移动时间用完", "entry_turn" => "正在改变方向", "entry_takeoff" => "闪身拳已起手",
                "entry_air" => "双方不在地面", "entry_missed" => "移动没有落地",
                "entry_escaping" => "按当前速度，闪身后够不到", "spacing_changed" => "收招后的走位已变化",
                "Strategy window ended" => "时机已过", "Strategy premise changed" => "局势变化",
                "Player disengaged" => "你已收手", "Duel finished" or "Quit" => "本局结束",
                "Rematch" => "重新开局", "Arena disabled" => "退出对局", "Mode changed" => "切换模式",
                "Player changed response" => "你改变了回应", "Probe countered" => "试探被反击",
                "Interrupted" or "interrupted_by_hit" => "被打断", _ => reason
            };
        }

        public string model, ended, profile, instruction;
        public string reportId;
        public int recovered;
        public DuelPlayerPortrait portrait;
        [NonSerialized] internal volatile bool Tallied;
        public int playerAttacks, demonAttacks, complete, inTime, valid, adopted, executed;
        public List<Row> moves = new(40);
        [NonSerialized] internal readonly DuelMoveHistory History = new();
        [NonSerialized] internal int Seen;
        [NonSerialized] internal Row Last;
        [NonSerialized] private Row playerStrike, demonStrike;
        [NonSerialized] private int playerHitStep, playerHitMove;
        [NonSerialized] private bool closed;
        private static Task writes = Task.CompletedTask;
        private static readonly object SaveLock = new();
        internal static bool Saving { get { lock (SaveLock) return !writes.IsCompleted; } }
        internal bool Pending => Seen < moves.Count;
        internal int Age => Pending ? moves[Seen].Ticket.Age : 0;

        // Let the other fighter finish their demonstrated rhythm before
        // beginning the copy. This prediction deliberately cannot inspect
        // anything after the player's first contact, even a visible follow-up.
        internal bool WaitForPairBeat(int id, int opening, int previous, int exampleStart, int exampleEnd,
            int step, float dt)
        {
            if (id <= 0 || id > moves.Count || previous <= 0 || previous >= exampleStart ||
                exampleStart >= exampleEnd || exampleEnd >= opening || dt <= 0) return false;
            var row = moves[id-1];
            if (row.step != opening || !row.player || !row.attack || row.segment != 1 ||
                row.appliedAt <= 0 || row.appliedAt > step || row.usedAt != 0 ||
                row.strike is not ("Hit" or "Guarded") || row.resolvedAt < opening || row.resolvedAt >= step ||
                row.selection?.tactic != LlmTacticsPlanner.PairEcho) return false;
            float offset = (step - opening - (exampleEnd - exampleStart)) * dt;
            if (offset < -.1f || offset > .30f) return false;
            if (row.pairWaitFrom == 0)
            {
                row.pairWaitFrom = step;
                row.pairPrevious = previous;
                row.pairExampleStart = exampleStart;
                row.pairExampleEnd = exampleEnd;
            }
            row.pairWaitLast = step;
            return true;
        }

        internal void Add(Row row, DuelBehaviorExecution action)
        {
            ConnectTravel(row);
            row.openingNumber = History.Openers;
            row.voluntaryStops = History.GroundStops;
            if (!row.player && action.step == row.step)
            {
                row.originPlan = action.planId;
                row.parentPlan = action.parentPlanId;
                row.exampleStep = action.exampleStep;
            }
            if (row.attack)
            {
                int owner = row.parentPlan > 0 ? row.parentPlan : row.originPlan;
                if (owner > 0 && owner <= moves.Count) moves[owner - 1].linkedAttacks++;
                if (row.player) playerStrike = row;
                else demonStrike = row;
            }
            moves.Add(row);
        }

        // Count only attacks with an actual owner and a known contact result.
        // A three-hit copy is one try. Repeating a prediction or losing an
        // unstarted plan to a defensive interrupt contributes no evidence.
        internal string RecentCopies(int step, int since, int horizon)
        {
            int lastOwner = 0, attempts = 0;
            bool landed = false;
            for (int i = moves.Count - 1; i >= 0; --i)
            {
                var strike = moves[i];
                if (strike.step < since || step - strike.step > horizon) break;
                if (strike.player || !strike.attack || strike.step >= step) continue;
                int owner = strike.parentPlan > 0 ? strike.parentPlan : strike.originPlan;
                if (owner <= 0 || owner >= strike.id) break;
                var plan = moves[owner - 1];
                // A second strike can start after the player changed style.
                // Keep it with the original decision, including its outcome.
                if (plan.step < since || plan.usedAt <= 0 || plan.usedAt >= step ||
                    plan.used is not ("mirror_opener" or LlmTacticsPlanner.PairEcho or
                        LlmTacticsPlanner.GuardEcho or LlmTacticsPlanner.SequenceEcho)) break;
                if (strike.resolvedAt <= 0 || strike.resolvedAt >= step) return null;
                if (owner != lastOwner)
                {
                    if (attempts == 2) break;
                    lastOwner = owner;
                    attempts++;
                }
                if (attempts == 1 && strike.damage > 0) landed = true;
            }
            if (attempts == 0) return null;
            string count = attempts == 1 ? "我刚模仿一次" : "我已连续模仿至少两次";
            return count + (landed ? "，最近一次打中了。" : "，最近一次没打中。");
        }

        // An unrelated counter between two demonstrations does not repair a
        // failed imitation. Refer to the last *attempt* at this exact pair.
        // The opponent must actually have hit us with its second move.
        internal int InterruptedPair(int step, int since, int horizon, string first, string second,
            out int previous, out int proof)
        {
            proof = previous = 0;
            var gaps = History.OpeningCentimetres;
            if (gaps.Count == 0 || string.IsNullOrEmpty(first) || string.IsNullOrEmpty(second)) return 0;
            Row latest = null, counter = null;
            for (int i = moves.Count - 1; i >= 0; --i)
            {
                var attack = moves[i];
                if (attack.step < since || step - attack.step > 5 * horizon) break;
                if (attack.player || !attack.attack || attack.step >= step ||
                    attack.originPlan <= 0 || attack.originPlan >= attack.id) continue;
                var plan = moves[attack.originPlan - 1];
                // Repeating a decision cannot refresh evidence. Only the last
                // actual counter linked to both breaks can earn extra time.
                if (latest == null && counter == null && plan.used == "punish_recovery" &&
                    plan.priorBreak > 0 && plan.usedAt == attack.step && attack.parentPlan == 0)
                    counter = attack;
                if (attack.segment != 1 || attack.asset != first || plan.used != LlmTacticsPlanner.PairEcho) continue;
                if (plan.step < since || plan.usedAt != attack.step || attack.resolvedAt >= step ||
                    attack.resolvedAt < attack.step || attack.strike != "Interrupted" || attack.damage != 0 ||
                    attack.voluntaryStops != History.GroundStops ||
                    attack.interruptedBy <= 0 || attack.interruptedBy > moves.Count) break;
                var hit = moves[attack.interruptedBy - 1];
                if (!hit.player || !hit.attack || hit.asset != second || hit.segment != 2 ||
                    hit.step > attack.resolvedAt || hit.openingNumber != attack.openingNumber) break;
                int opening = attack.openingNumber;
                if (opening < 1 || opening > gaps.Count || gaps.Count - opening > 12) break;
                int end = opening;
                while (end < gaps.Count && Math.Abs(gaps[end] - gaps[opening - 1]) <= 55) ++end;
                if (end != gaps.Count) break;
                if (latest == null) latest = attack;
                else if (opening < latest.openingNumber)
                {
                    if (counter != null && counter.resolvedAt >= counter.step && counter.resolvedAt < step &&
                        counter.strike == "Hit" && counter.damage > 0 && step - counter.resolvedAt <= horizon &&
                        counter.openingNumber >= latest.openingNumber && gaps.Count - counter.openingNumber <= 3 &&
                        counter.voluntaryStops == History.GroundStops)
                    {
                        var changed = moves[counter.originPlan - 1];
                        if (changed.pairBreak == latest.id && changed.priorBreak == attack.id &&
                            changed.step > latest.resolvedAt) proof = counter.id;
                    }
                    if (proof == 0 && (gaps.Count - opening > 8 || step - attack.step > 3 * horizon)) break;
                    previous = attack.id;
                    break;
                }
            }
            // One failed experiment earns two chances to adapt. Only a second
            // distinct exchange extends it. Allow fresh probing after that.
            int opportunities = proof > 0 ? 8 : previous > 0 ? 5 : 2;
            int age = proof > 0 ? 3 : previous > 0 ? 2 : 1;
            if (latest != null && gaps.Count - latest.openingNumber <= opportunities &&
                step - latest.step <= age * horizon) return latest.id;
            proof = previous = 0;
            return 0;
        }

        [NonSerialized] private Row baitAnswer;
        [NonSerialized] private int baitAnswerVersion;

        internal void BaitReply(int id, int step, int segment, int version)
        {
            if (closed || id <= 0 || id > moves.Count || segment <= 0) return;
            var row = moves[id-1];
            if (row.usedAt <= 0 || row.usedAt > step || row.used != "bait_step" || row.baitReplyStep > 0) return;
            row.baitReplyStep = step;
            row.baitReplySegment = segment;
            baitAnswer = row;
            baitAnswerVersion = version;
        }

        internal void Contact(int step, bool player, int version, StrikeResult result, int lost, int after)
        {
            if (player && baitAnswer != null)
            {
                if (version == baitAnswerVersion && result != StrikeResult.None)
                {
                    ++baitAnswer.baitReplyContacts;
                    baitAnswer.baitReplyLast = result.ToString();
                    baitAnswer.baitReplyLoss += Math.Max(0, lost);
                }
                if (after != baitAnswerVersion) baitAnswer = null;
            }
            var r = player ? playerStrike : demonStrike;
            if (r == null) return;
            if (version == r.actorVersion && result != StrikeResult.None)
            {
                if (player && result is StrikeResult.Hit or StrikeResult.Guarded or StrikeResult.Dodged)
                {
                    if (r.impacts == 0)
                    {
                        r.firstImpact = step;
                        r.firstResult = result.ToString();
                        r.firstDamage = Math.Max(0, lost);
                    }
                    else if (r.impacts == 1)
                    {
                        r.secondImpact = step;
                        r.secondResult = result.ToString();
                        r.secondDamage = Math.Max(0, lost);
                    }
                    ++r.impacts;
                }
                if (player && result == StrikeResult.Hit && lost > 0)
                {
                    playerHitStep = step;
                    playerHitMove = r.id;
                }
                r.resolvedAt = step;
                if (r.strike != "Hit") r.strike = result.ToString();
                r.damage += Math.Max(0, lost);
                int owner = r.parentPlan > 0 ? r.parentPlan : r.originPlan;
                if (owner > 0 && owner < r.id) moves[owner - 1].linkedDamage += Math.Max(0, lost);
            }
            if (after != r.actorVersion)
            {
                if (r.resolvedAt == 0)
                {
                    r.resolvedAt = step;
                    r.strike = "Interrupted";
                    if (!player && playerHitStep == step) r.interruptedBy = playerHitMove;
                }
                if (player) playerStrike = null;
                else demonStrike = null;
            }
            if (r.followedTravel > 0 && r.resolvedAt == step) ResolveTravel(r);
        }

        internal void Update(int id, int step, string kind, string reason, string action, string basis = null)
        {
            if (closed || id <= 0 || id > moves.Count) return;
            var row = moves[id - 1];
            if (row.id != id) return;
            switch (kind)
            {
                case "action_window" when action == DuelApproach.Blink:
                    row.entryWait = reason;
                    break;
                case "action_window" when action == "bait_step":
                    row.baitBlock = reason;
                    break;
                case "bait_outcome":
                    row.baitOutcome = reason;
                    row.baitWithDefense = basis == "with_defense";
                    break;
                case "strategy_applied":
                    row.appliedAt = step;
                    break;
                case "interrupted":
                    row.interruption = reason;
                    break;
                case "resumed":
                    row.interruption = null;
                    break;
                case "used":
                case "branch_started":
                    if (row.usedAt == 0)
                    {
                        row.usedAt = step;
                        row.used = action;
                    }
                    break;
                case "outcome":
                    row.contactAt = step;
                    row.outcome = reason;
                    break;
                case "rejected":
                case "discarded":
                case "ended":
                    row.verdict ??= reason;
                    break;
            }
        }

        internal void Finish(string reason, LlmTacticsSettings settings)
        {
            if (closed || moves.Count == 0 && History.LastStep < 150) return;
            closed = true;
            foreach (var row in moves)
                if (row.Ticket != null && row.answer == null) row.Ticket.ForReport = true;
            ended = reason;
            profile = History.Description();
            playerAttacks = History.PlayerAttacks;
            demonAttacks = History.DemonAttacks;
            portrait = DuelPlayerPortrait.Capture(History, settings);
            reportId = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6);
            Schedule(ReportFolder(settings));
        }

        private async Task Write(string directory, string key)
        {
            try
            {
                Directory.CreateDirectory(directory);
                string file = Path.Combine(directory, key);
                // Make a self-contained checkpoint before waiting on the model.
                // The scene is free to disappear immediately after the round.
                Checkpoint(file);
                complete = valid = inTime = adopted = executed = recovered = 0;
                int completedSinceSave = 0;
                foreach (var row in moves)
                {
                    if (row.answer == null)
                    {
                        await row.Ticket.Completion.ConfigureAwait(false);
                        row.Read();
                        row.verdict = row.recovered ? "重启后补答，仅供复盘" : "本局已结束";
                        if (++completedSinceSave == 4)
                        {
                            Checkpoint(file);
                            completedSinceSave = 0;
                        }
                    }
                    if (row.receivedAt != 0 && row.appliedAt == 0 && row.verdict == null)
                        row.verdict = "本局已结束";
                    if (row.answer.complete) ++complete;
                    if (row.recovered) ++recovered;
                    if (row.selection != null)
                    {
                        ++valid;
                        if (!row.recovered && row.answer.elapsedMs <= DuelLocalInference.TargetMs) ++inTime;
                    }
                    if (row.appliedAt > 0) ++adopted;
                    if (row.usedAt > 0) ++executed;
                }
                if (portrait.Ticket != null)
                {
                    if (!portrait.Ticket.Completion.IsCompleted) Checkpoint(file);
                    await portrait.Ticket.Completion.ConfigureAwait(false);
                    portrait.Read();
                }
                Tallied = true;
                Publish(directory, file);
            }
            catch (Exception e)
            {
                if (!DuelLocalInference.Closing)
                    UnityEngine.Debug.LogWarning("Could not save local move report. " + e.GetType().Name);
            }
        }

        internal string WeightSummary()
        {
            var hashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string actual = null;
            int changed = 0, unknown = 0, retries = 0, boot = 0;
            string failure = null;
            foreach (var r in moves) Read(r.answer);
            if (portrait != null) Read(portrait.answer);
            if (hashes.Count == 0) return "本局没有可核实的本机权重记录。";
            string label = hashes.Count > 1 ? $"本局用了 {hashes.Count} 份权重" : actual == "base" ? "本局使用原权重" :
                "本局使用微调权重 " + actual.Substring(0, Math.Min(12, actual.Length));
            if (boot > 0) label += $"，预热 {boot} 毫秒";
            if (retries > 0) label += $"，启动重试 {retries} 次";
            if (changed > 0) label += $"，{changed} 条回答与选定权重不同";
            if (unknown > 0) label += $"，另有 {unknown} 条未核实";
            if (failure != null) label += $"（{failure}）";
            return label + "。";

            void Read(DuelLocalInference.Answer a)
            {
                if (string.IsNullOrEmpty(a?.weights))
                {
                    ++unknown;
                    return;
                }
                actual = a.weights;
                hashes.Add(actual);
                if (!string.IsNullOrEmpty(a.requestedWeights) &&
                    !string.Equals(actual, a.requestedWeights, StringComparison.OrdinalIgnoreCase)) ++changed;
                if (!string.IsNullOrEmpty(a.startupIssue)) failure ??= a.startupIssue;
                else if (!string.IsNullOrEmpty(a.failover)) failure ??= a.failover;
                retries = Math.Max(retries, a.startupAttempts - 1);
                boot = Math.Max(boot, a.startupMs);
            }
        }

        private string Explain()
        {
            var text = new StringBuilder("# 心魔 · 逐招复盘\n\n");
            if (portrait?.selected != null) text.AppendLine($"Qwen 局末画像　{portrait.selected}").AppendLine();
            text.AppendLine(WeightSummary()).AppendLine();
            text.AppendLine(profile).AppendLine();
            if (recovered > 0 || portrait?.recovered == true)
                text.AppendLine($"重启后补答 {recovered} 条，画像补答 {(portrait.recovered ? "是" : "否")}。补答仅供复盘，不参与对战和实时达标统计。").AppendLine();
            int revisits = moves.FindAll(row => row.spacingOf > 0).Count;
            text.AppendLine($"你出招 {playerAttacks} 次，心魔出招 {demonAttacks} 次。另计主动防守、闪避、下砸起跳和 {revisits} 次走位复判。");
            text.AppendLine($"共 {moves.Count} 条，{model} 完整回答 {complete} 条，1.5 秒内有效回答 {inTime} 条，采纳 {adopted} 条，执行 {executed} 条。");
            text.AppendLine("复判只记录收招后的走位变化。移动时长只算实际走出的步子。随后出招的归属和命中单独记录。\n");
            text.AppendLine("|编号|战斗步|动作|模型原答|对局证据|毫秒|处理|执行步|结果|");
            text.AppendLine("|---:|---:|---|---|---|---:|---|---:|---|");
            foreach (var r in moves)
            {
                string who = r.spacingOf > 0 ? $"复判（接第 {r.spacingOf} 步）" : r.player ? "你" : "心魔";
                text.AppendLine($"|{r.id}|{r.step}|{who} · {r.action}|{r.selection?.reply ?? "—"}|{r.selection?.evidence ?? "—"}|{r.answer.elapsedMs}|{r.Status}|{(r.usedAt > 0 ? r.usedAt.ToString() : "—")}|{r.Note}|");
            }
            return text.ToString();
        }
    }
}
