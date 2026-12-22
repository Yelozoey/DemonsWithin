using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using Option = DemonsWithin.DuelMoveReport.Option;

namespace DemonsWithin
{
    public sealed partial class LlmTacticsPlanner
    {
        internal const string SequenceEcho = "echo_sequence";
        internal const string CoverString = "cover_string", LeaveString = "leave_string";
        private const string MoveGoal = "exchange";
        // Examples live in the fixed prefix. The per-turn options constrain
        // decoding, but no sorted menu is printed into the user's evidence.
        internal const string MoveInstruction =
            "你是格斗游戏的心魔。依据战况和对手习惯下判断并应对，只答一句。战例：在挨连续拳→连段压制，架防。防线快崩" +
            "还在被打→连段压制，侧闪。多次挑空接空连或下砸→挑空追击，空连回敬。对手习惯左移停顿再进攻→停步进攻，步" +
            "法复刻。每回接相同第二招→固定两招，连招复刻。对手重复挑空→惯用挑空，模仿。重复使用同一起手→重复起手，" +
            "模仿。频率很有规律→节奏固定，预判侧闪。上次被骗→节奏变了，诱攻试探。对手反复趁我打空抢攻→落空抢攻，截" +
            "拳。他后退→后撤拉开，跟进。一直绕步→绕步找位，横移。他长期防御→持续架防，延迟击。他还没攻击→尚未出手" +
            "，观察。";

        internal static string MoveReply(string label) => label switch
        {
            "连击架防" => "连段压制，架防",
            "连击侧闪" => "连段压制，侧闪",
            "挑空模仿" => "惯用挑空，模仿",
            "空连回敬" => "挑空追击，空连回敬",
            "连招复刻" => "固定两招，连招复刻",
            "步法复刻" => "停步进攻，步法复刻",
            "起手模仿" => "重复起手，模仿",
            "收招反击" => "反复出手，收招反击",
            "诱攻试探" => "节奏变了，诱攻试探",
            ChangeProbe => "可能换招，退步试探",
            ChangeReturn => "可能换招，退步反击",
            "节奏侧闪" => "节奏固定，预判侧闪",
            "抢攻截拳" => "落空抢攻，截拳",
            "近身试探" => "近身交锋，试探",
            "侧移观察" => "观察距离，绕步",
            "后撤跟进" => "后撤拉开，跟进",
            "远距靠近" => "距离较远，靠近",
            "闪身截步" => "后撤拉开，闪身截击",
            "闪身突袭" => "中距空当，闪身突袭",
            "斜向切入" => "距离较远，斜向切入",
            "斜切绕步" => "横移追击，斜向切入",
            "观察架防" => "持续架防，绕步",
            "试探架防" => "防守等我，进退试探",
            "进退试探" => "引诱出手，进退试探",
            "择机连招" => "近身交锋，择机连招",
            "横移绕步" => "绕步找位，横移",
            "防守变速" => "持续架防，延迟击",
            "等待试探" => "尚未出手，观察",
            "远观守势" => "尚未出手，保持距离",
            _ => throw new ArgumentException("Unknown move option")
        };

        private Option[] MoveChoices(Window w, DuelMoveHistory.Look look, DuelMoveHistory.Start start,
            DuelMoveReport.ImpactHistory impacts, out string observation, out int pairBreak, out int priorBreak,
            out int counterProof)
        {
            var facts = new StringBuilder(120);
            var history = moveReport.History;
            string pose = w.demonPhase switch {
                "Stagger" => "受击", "Broken" => "破防", "Recovery" => "收招",
                "Guard" => "防守", "Windup" or "Active" => "出招", "Ready" => "自由",
                "Dodge" => "闪避", "Down" => "倒下", "Landing" => "落地", _ => "应对中"
            };
            int cm = Mathf.RoundToInt(w.endMetres * 100);
            facts.Append(start.Player ? "对手" : "我").Append(start.Action).Append("。相距").Append(cm)
                .Append("厘米。我").Append(pose).Append("。");
            if (look.Starts > 0)
                facts.Append("近3秒对手出招").Append(look.Starts).Append("，我挨打").Append(look.Hits)
                    .Append("，挡住").Append(look.Blocks).Append("。");
            if (look.GroundLinks > 0) facts.Append("出现地面连击。");
            if (look.Hurt > 0) facts.Append("我命中").Append(look.Hurt).Append("次。");
            bool spacingRead = start.SpacingOf > 0;
            bool backing = spacingRead ? start.Motion == DuelFootwork.Motion.Out : look.Back * Time.fixedDeltaTime >= .24f;
            bool circling = spacingRead ? start.Motion is DuelFootwork.Motion.Left or DuelFootwork.Motion.Right :
                look.Sidesteps * Time.fixedDeltaTime >= .32f;
            bool guarded = spacingRead ? start.Motion == DuelFootwork.Motion.Guard : look.Guard * Time.fixedDeltaTime >= .28f;
            var list = new List<Option>(7);
            if (spacingRead)
            {
                pairBreak = priorBreak = counterProof = 0;
                facts.Append("已持续").Append(start.ObservedMs).Append("毫秒。");
                if (guarded && history.AfterGuard > 0)
                    facts.Append("对手防守").Append(history.AfterGuard).Append("次后反击，命中我")
                        .Append(history.AfterGuardHits).Append("次。");
                if (guarded && Mirror.Cadence.RecentFailure) facts.Append("上次被骗。");
                AddRoutes(w.approaches, false);
                observation = facts.Append("答案：").ToString();
                return list.ToArray();
            }
            if (backing) facts.Append("对手后撤。");
            if (circling && w.sequence == null) facts.Append("对手绕步。");
            if (guarded) facts.Append("对手架防。");
            if (look.Dodges > 0) facts.Append("对手闪避").Append(look.Dodges).Append("次。");
            bool switches = history.SwitchExamples > 0 && Mirror.Engaged;
            int linkPosition = 0;
            if (history.Openers >= 2)
            {
                facts.Append("本局对手起手").Append(history.Openers).Append("次。");
                if (history.RangeChange != 0)
                    facts.Append(history.RangeChange > 0 ? "起手从近身转到远处。" : "起手从远处改成近身。");
                if (history.GroundChances > 0)
                    facts.Append("地面命中可接").Append(history.GroundChances).Append("次，实接")
                        .Append(history.GroundFollows).Append("次。");
                linkPosition = facts.Length;
                if (history.LiftChances > 0)
                    facts.Append("挑空可追").Append(history.LiftChances).Append("次，实追")
                        .Append(history.AirStrings).Append("次，下砸").Append(history.Dives).Append("次。");
                if (!switches && history.LastSwitch > 0 && start.Step - history.LastSwitch < 240 && history.LastForm >= 0)
                    facts.Append("最近改用").Append(history.Form).Append("连续").Append(history.FormStreak).Append("次。");
            }
            if (switches)
                facts.Append(history.SwitchFact).Append("当前流式已连续起手").Append(history.FormStreak).Append("次。")
                    .Append(history.SwitchComparison);
            bool repeats = w.lesson is { Matches: >= 2, FromRound: 0 } && w.lesson.Asset != null;
            bool styleOffer = Array.Exists(w.goals, x => x.goal == "read_style");
            bool air = repeats && w.lesson.Asset.Space == ActionSpace.GroundLaunch;
            string form = history.Form;
            bool guardRead = w.style?.beatRevision > 0 && w.style.lastReleaseMs > 0;
            bool guardBeat = repeats && guardRead && w.playerPhase == nameof(FighterPhase.Guard);
            string releaseFact = null;
            if (repeats)
            {
                if (guardBeat)
                {
                    string opener = w.lesson.Asset.Action switch
                    {
                        DuelAction.Delayed => "延迟击", DuelAction.Thrust => "突刺",
                        DuelAction.BlinkStrike => "闪身拳", DuelAction.AirOpener => "挑空",
                        _ => form + "起手"
                    };
                    releaseFact = $"上两次松防到{opener}用时{w.style.firstReleaseMs}、{w.style.lastReleaseMs}毫秒";
                    facts.Append(releaseFact).Append(Mathf.Abs(w.style.firstReleaseMs - w.style.lastReleaseMs) <= 20 ?
                        "。节奏很稳定。" : "。");
                }
                else facts.Append(form).Append(air ? "挑空" : "起手").Append("重复").Append(w.lesson.Matches).Append("次。");
                if (air && w.style.airHits > 1) facts.Append(w.style.dive ? "空连后下砸。" : "接空连。");
                if (w.groundPair.Learned && w.sequence == null) facts.Append("常接同样第二招。");
            }
            if (!guardRead && w.style?.beatRevision > 0) facts.Append("出手节奏可预测。");
            priorBreak = counterProof = 0;
            pairBreak = repeats && styleOffer && w.groundPair.Learned && w.groundPair.From == w.lesson.Asset
                ? moveReport.InterruptedPair(start.Step, Math.Max(history.LastSwitch, w.groundPair.FirstExample),
                    Mathf.RoundToInt(14f / Time.fixedDeltaTime), w.groundPair.From.name, w.groundPair.To.name,
                    out priorBreak, out counterProof) : 0;
            var copies = priorBreak > 0 ? "在相似距离模仿这套，最近两次都被对手第二招打断。" :
                pairBreak > 0 ? "在相似距离模仿这套，最近一次没打中。对手用第二招打断了我。" :
                repeats && styleOffer ? moveReport.RecentCopies(start.Step, history.LastSwitch,
                    Mathf.RoundToInt(10f / Time.fixedDeltaTime)) : null;
            if (copies != null) facts.Append(copies);
            if (counterProof > 0) facts.Append("改等收招反击后打中了。");
            bool fooled = Mirror.Cadence.RecentFailure || Mirror.Sequences.Cautious(start.Step);
            if (fooled) facts.Append("上次被骗。");
            if (w.sequence != null)
            {
                var lead = w.sequence.Lead;
                int pause = Mathf.RoundToInt(lead.Pause * Time.fixedDeltaTime * 1000);
                facts.Append("对手习惯").Append(Direction(lead)).Append(pause >= 100 ? "停顿再进攻。" : "后马上进攻。")
                    .Append("上次停").Append(pause).Append("毫秒，打出")
                    .Append(w.sequence.Length).Append("段。");
            }
            string contact = $"近 3 秒你出招 {look.Starts} 次，命中 {look.Hits} 次";
            string repetition = $"{form}{(air ? "挑空" : "起手")}连续 {w.lesson.Matches} 次";
            if (!Mirror.Engaged)
            {
                string cue = history.Openers == 0 ? "对手从未进攻" : "对手已经收手";
                facts.Append(cue).Append("。");
                string reason = history.Openers == 0 ? "本局你还没有出招" : "你已停止出招";
                Add("等待试探", "观察动向", reason, "等你先动", "observe_only");
                Add("远观守势", "相互试探", reason, "保持距离", "keep_space");
                observation = facts.Append("答案：").ToString();
                return list.ToArray();
            }
            bool pressure = start.Player && start.Ground && start.Segment > 1 &&
                (look.Hits > 0 || look.Blocks > 0) && history.LastIncomingStep > 0 &&
                (start.Step - history.LastIncomingStep) * Time.fixedDeltaTime <= .75f &&
                w.demonPhase is "Stagger" or "Broken" or "Guard" or "Ready" or "Recovery";
            bool doubleHit = impacts.Learned && start.Segment == 1 && start.Ground &&
                w.demonPhase is "Ready" or "Guard" or "Recovery" or "Stagger" or "Broken";
            if (pressure || doubleHit)
            {
                if (doubleHit) facts.Append(impacts.Description);
                // Public self state only, sampled on the move that requested
                // the decision. The motor re-checks both constraints at use.
                int spent = Mathf.Clamp(Mathf.RoundToInt(history.GuardRisk * 100), 0, 100);
                string meter = spent >= 50 ? "架势已耗过半" : "架势未耗过半";
                string stepTime = history.StepCooldownMs > 0 ? $"闪避冷却还剩{history.StepCooldownMs}毫秒" : "闪避冷却已结束";
                facts.Append(meter).Append('，').Append(spent).Append("%。").Append(stepTime).Append('。');
                string pressureCue = $"近 3 秒挡了 {look.Blocks} 次，架势已耗 {spent}%，{stepTime}";
                if (history.GuardRisk >= .72f) facts.Append(doubleHit ? "架势接近破防。" : "防线快崩还在被打。");
                else if (!doubleHit) facts.Append("对手地面连续攻击，我刚受到压制。");
                if (doubleHit) pressureCue = impacts.Description + pressureCue;
                string focus = doubleHit ? "同招两次接触" : "地面连续压制";
                Add("连击架防", focus, pressureCue, "看清后架防", CoverString);
                Add("连击侧闪", focus, pressureCue, "尝试侧闪脱身", LeaveString);
                if (pressure && w.demonPhase is "Stagger" or "Broken")
                {
                    observation = facts.Append("答案：").ToString();
                    return list.ToArray();
                }
            }
            if (Array.Exists(w.goals, x => x.goal == ReplyGoal))
            {
                facts.Append("我打空后对手重复抢攻。");
                Add("抢攻截拳", "落空后抢攻", "上次落空后你很快出手", "接两拳拦住你", ReplyBranch, ReplyGoal);
            }
            if (fooled && styleOffer && w.style.baitRestMs <= 0)
                Add("诱攻试探", "你改变了节奏", "上次预判落空或被反打", "先退一步试探", "bait_step", "read_style");
            else if (switches && styleOffer && repeats && !air && w.style.baitRestMs <= 0)
            {
                // Same menu before and at the learned count. The model judges
                // whether the next opener warrants giving up a closer answer.
                Add(ChangeProbe, "你有换招规律", history.SwitchRead,
                    "退半步看你换不换招", "bait_step", "read_style");
                if (history.GroundChances >= 3)
                {
                    // Keep the same two choices on each side of the comparison.
                    // These are confirmed, actionable opportunities only.
                    string ratio = history.GroundFollows * 3 >= history.GroundChances * 2
                        ? "续招至少占三分之二。" : "续招不到三分之二。";
                    facts.Insert(linkPosition, ratio);
                    Add(ChangeReturn, "你有换招规律", history.SwitchRead,
                        "退开后等你收招再反击", "bait_step", "read_style", RecoveryBranch);
                }
            }
            if (w.sequence != null && styleOffer)
                Add("步法复刻", Direction(w.sequence.Lead) + "后起手", $"同样的步法接招 {w.sequence.Examples} 次",
                    "照着你的停顿回敬", SequenceEcho, "read_style");
            if (repeats && styleOffer)
            {
                if (w.groundPair.Learned)
                    Add("连招复刻", "常用两招", repetition, "照原间隔接第二招", PairEcho, "read_style");
                if (w.style.beatRevision > 0)
                {
                    if (air && w.style.airExample > 0)
                        Add("空连回敬", "挑空后追击", repetition, "挡住后照着打", GuardEcho, "read_style");
                    if (!guardRead || guardBeat)
                        Add("节奏侧闪", guardBeat ? "松开架防后反击" : "重复的出手时机",
                            releaseFact ?? repetition, "预判下一拍侧闪", BeatStep, "read_style");
                }
                if (!w.groundPair.Learned)
                    Add(air ? "挑空模仿" : "起手模仿", air ? "常用挑空" : "偏好" + form,
                        repetition, "学你的起手", "mirror_opener", "read_style");
                Add("收招反击", pairBreak > 0 ? "回敬被你打断" : "反复出手", copies ?? repetition,
                    "等你收招时反击", "punish_recovery", "read_style");
            }
            // The move worker receives actual alternatives, not one button for
            // every kind of approach. Never advertise an anticipated cooldown.
            var routes = pressure || doubleHit ? DuelApproaches.None : w.approaches;
            AddRoutes(routes, fooled);
            if (list.Count < 2 || doubleHit && list.Count == 2 || !repeats && look.GroundLinks == 0)
            {
                if (cm <= 255 || list.Count < 2)
                    Add("近身试探", "观察起手", contact, "近身后先试一拳", "quick_safe");
                if ((routes & DuelApproaches.Orbit) != 0)
                    Add("侧移观察", "观察间距", $"决策时相距 {cm} 厘米", "从侧面观察", DuelApproach.Orbit);
                if (list.Count < 2)
                    Add("择机连招", "近身交锋", contact, "有机会再接连招", "ground_safe");
            }
            observation = facts.Append("答案：").ToString();
            return list.ToArray();

            void AddRoutes(DuelApproaches available, bool tricked)
            {
                bool Offers(DuelApproaches option) => (available & option) != 0;
                string range = $"决策时相距 {cm} 厘米";
                if (Offers(DuelApproaches.Close))
                    Add(backing ? "后撤跟进" : "远距靠近", backing ? "后撤拉开" : "距离较远", range,
                        "跑步缩短距离", DuelApproach.Close);
                if (Offers(DuelApproaches.Blink))
                {
                    facts.Append("闪身拳已就绪且在范围内。");
                    Add(backing ? "闪身截步" : "闪身突袭", backing ? "后撤拉开" : "中距离交锋",
                        range + "，闪身拳可用", backing ? "闪身截住退路" : "闪身近身出拳", DuelApproach.Blink);
                }
                if (Offers(DuelApproaches.Cut))
                    Add(circling ? "斜切绕步" : "斜向切入", circling ? "绕步找角度" : "斜侧有空间",
                        circling ? "近 3 秒出现横向移动" : range, "斜着切进出拳距离", DuelApproach.Cut);
                if (Offers(DuelApproaches.Orbit) && (circling || spacingRead))
                    Add(circling ? "横移绕步" : spacingRead && guarded ? "观察架防" : "侧移观察",
                        circling ? "绕步找角度" : "观察间距",
                        circling ? "近 3 秒出现横向移动" : range, circling ? "跟着你的绕步" : "从侧面观察", DuelApproach.Orbit);
                if (guarded)
                    Add("防守变速", "你曾架防", "观察到持续防守", "延迟出手试探", "delay_guard");
                if (Offers(DuelApproaches.Draw) && history.LastAttackStep != spacing.drewAgainst &&
                    !list.Exists(o => o.tactic == "bait_step") &&
                    (guarded || tricked || !spacingRead && (look.Dodges > 0 || look.Blocks > 0)))
                    Add(guarded && spacingRead ? "试探架防" : "进退试探", "引诱出手",
                        guarded ? "你曾持续架防" : tricked ? "上次预判落空" :
                        look.Dodges > 0 ? "你刚用过闪避" : "刚挡过你的攻击", "虚晃上步再拉开", DuelApproach.Draw);
            }

            void Add(string label, string focus, string evidence, string intent, string tactic, string goal = MoveGoal,
                string follow = null)
            {
                if (list.Exists(x => x.tactic == tactic && x.follow == follow)) return;
                string reply = MoveReply(label);
                if (history.Openers > 0 && !Mirror.Engaged) reply = reply.Replace("尚未出手", "已收手");
                list.Add(new Option { label = label, reply = reply, focus = focus, evidence = evidence, intent = intent,
                    tactic = tactic, goal = goal, follow = follow });
            }
        }

        internal static string Direction(DuelFootwork.Lead lead) => lead.Direction switch
        {
            DuelFootwork.Motion.Left => "左移", DuelFootwork.Motion.Right => "右移",
            DuelFootwork.Motion.In => "上步", _ => "退步"
        };
    }
}
