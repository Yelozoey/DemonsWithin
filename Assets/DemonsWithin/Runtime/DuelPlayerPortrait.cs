using System;
using System.Collections.Generic;
using UnityEngine;

namespace DemonsWithin
{
    // Model chooses which supported observation best describes the duel.
    // Independent opener counts, not repeated model votes, support each claim.
    [Serializable]
    internal sealed class DuelPlayerPortrait
    {
        public string instruction, observation, selected;
        public bool recovered;
        public int[] openingsByStyle;
        public int openers, twoOrMore, threeOrMore, longest, near, far, launches, pursuits, dives;
        public int liftChances, groundChances, groundStops, groundFollows, groundInterrupted;
        public int strideExamples, stridePauseMs, strideLength;
        public int firstStyle, firstStreak, lastChangeStep, strideStep;
        public int[] openingCentimetres;
        public int rangeChange, switchExamples, switchPeriod;
        public bool comparedSwitchCounts;
        public string strideDirection;
        public int switches, lastStyle, lastStreak, guardEntries, evades, leftMs, rightMs, retreatMs;
        public string[] statements;
        public DuelLocalInference.Answer answer;
        [NonSerialized] internal DuelLocalInference.Ticket Ticket;

        internal static DuelPlayerPortrait Capture(DuelMoveHistory h, LlmTacticsSettings settings)
        {
            var p = Describe(h);
            p.Ticket = DuelLocalInference.Send(settings, p.instruction, p.observation, p.statements, forReport: true);
            return p;
        }

        internal static DuelPlayerPortrait Describe(DuelMoveHistory h)
        {
            float ms = Time.fixedDeltaTime * 1000;
            var p = new DuelPlayerPortrait {
                instruction = "你是心魔，复盘本场玩家。用第二人称说一句最能概括他习惯的话。优先说反复出现的连段、起手或变招。证据少时谨慎。",
                observation = h.Description(),
                openers = h.Openers, openingsByStyle = (int[])h.Styles.Clone(),
                twoOrMore = h.Strings, threeOrMore = h.LongStrings, longest = h.Longest,
                near = h.NearOpeners, far = h.FarOpeners, launches = h.Launches,
                pursuits = h.AirStrings, dives = h.Dives, switches = h.Crossed,
                liftChances = h.LiftChances, groundChances = h.GroundChances,
                groundStops = h.GroundStops, groundFollows = h.GroundFollows, groundInterrupted = h.GroundInterrupted,
                strideExamples = h.StrideExamples, stridePauseMs = h.StridePauseMs,
                strideLength = h.StrideLength, strideDirection = h.StrideDirection,
                firstStyle = h.FirstForm, firstStreak = h.FirstStreak,
                lastChangeStep = h.LastSwitch, strideStep = h.StrideStep,
                openingCentimetres = h.OpeningCentimetres.ToArray(), rangeChange = h.RangeChange,
                lastStyle = h.LastForm, lastStreak = h.FormStreak,
                switchExamples = h.SwitchExamples, switchPeriod = h.SwitchPeriod, comparedSwitchCounts = true,
                guardEntries = h.HeldTimes, evades = h.Evades,
                leftMs = Mathf.RoundToInt(h.Left * ms), rightMs = Mathf.RoundToInt(h.Right * ms),
                retreatMs = Mathf.RoundToInt(h.Retreat * ms)
            };
            var facts = new List<string>(10);
            if (h.Openers == 0)
            {
                facts.Add(h.PlayerAttacks == 0 ? "你在观察，没有主动出招。" : "你这局没有地面起手。");
                facts.Add("还没看清你的起手习惯。");
            }
            else if (h.Openers < 3)
            {
                facts.Add($"你只起手了{h.Openers}次，还得再看。");
                facts.Add("交手太少，暂时看不出定式。");
            }
            else
            {
                if (p.rangeChange != 0)
                {
                    string first = p.rangeChange > 0 ? "近身" : "2.4米外";
                    string last = p.rangeChange > 0 ? "2.4米外" : "近身";
                    string count = Math.Abs(p.rangeChange) == 4 ? "最近4次都" : "最近4次有3次";
                    facts.Add($"你前三次都在{first}，{count}在{last}起手。");
                }
                if (h.StrideExamples >= 2 && !(h.OldFootwork && p.rangeChange != 0))
                {
                    string pause = h.StridePauseMs >= 100 ? $"停了{h.StridePauseMs}毫秒再" : "紧接着";
                    string when = h.EarlierStride ? "换招前，" : "";
                    facts.Add($"{when}你{h.StrideExamples}次{h.StrideDirection}后出招，最近一次{pause}打出{h.StrideLength}招。");
                }
                if (h.SwitchExamples > 0)
                    facts.Add(h.SwitchRead);
                else if (h.Crossed > 0 && h.LastForm >= 0 && h.FormStreak >= 2)
                {
                    string change = h.FirstStreak >= 2 && h.FirstForm != h.LastForm ?
                        $"开局{h.FirstStreak}次是{DuelMoveHistory.Style(h.FirstForm)}，最后{h.FormStreak}次是{h.Form}。" :
                        $"最后{h.FormStreak}次都用{h.Form}起手。";
                    facts.Add("你换了流式，" + change);
                }
                else if (h.Crossed >= 3 && 2 * h.Crossed >= h.Openers)
                    facts.Add($"你{h.Openers}次起手里换了{h.Crossed}次流式。");
                if (h.Dives >= 2 && h.Dives * 2 >= h.AirStrings)
                    facts.Add($"你的{h.AirStrings}套空连里，{h.Dives}套用下砸收尾。");
                if (h.AirStrings >= 2 && h.AirStrings * 2 >= h.LiftChances)
                    facts.Add(h.AirStrings == h.LiftChances ? $"挑空后能追的{h.LiftChances}次，你全接了空连。" :
                        $"挑空后有{h.LiftChances}次追击机会，你接了{h.AirStrings}次空连。");
                if (h.GroundStops >= 2 && h.GroundStops * 2 > h.GroundChances)
                    facts.Add($"地面首击命中能续招的{h.GroundChances}次里，你有{h.GroundStops}次停在第一招。");
                if (h.GroundFollows >= 2 && h.GroundFollows * 2 > h.GroundChances)
                    facts.Add($"地面首击命中能续招的{h.GroundChances}次里，你有{h.GroundFollows}次继续追打。");
                if (h.GroundInterrupted >= 2 && h.GroundInterrupted * 2 >= h.Openers)
                    facts.Add($"你有{h.GroundInterrupted}次地面首击命中后，第二招前被我反打。");
                if (h.LongStrings >= 2 && h.LongStrings * 2 > h.Openers)
                    facts.Add($"你常连着打，{h.LongStrings}套至少出了三招。");
                // Keep the model's choice between the most specific supported
                // habits. A failed or interrupted opener does not prove restraint.
                if (facts.Count < 2 && h.Dominant >= 0 && h.Styles[h.Dominant] * 2 > h.Openers)
                    facts.Add($"你偏爱{DuelMoveHistory.Style(h.Dominant)}，{h.Openers}次起手里用了{h.Styles[h.Dominant]}次。");
                if (facts.Count < 2 && h.NearOpeners * 2 > h.Openers)
                    facts.Add($"你多在近身起手，{h.NearOpeners}次不到1.65米。");
                if (facts.Count < 2 && h.FarOpeners * 2 > h.Openers)
                    facts.Add($"你有{h.FarOpeners}次在2.4米外起手。");
                if (facts.Count < 2) facts.Add($"你起手{h.Openers}次，有{h.Strings}次继续追打。");
                if (facts.Count < 2) facts.Add($"你最长的一套出了{h.Longest}招。");
            }
            if (h.StrideExamples == 0 && p.leftMs >= 1200 && p.leftMs > 2 * p.rightMs)
                facts.Add("你绕步时更爱往左走。");
            if (h.StrideExamples == 0 && p.rightMs >= 1200 && p.rightMs > 2 * p.leftMs)
                facts.Add("你绕步时更爱往右走。");
            if (facts.Count < 3 && p.evades >= 3 && p.evades > 2 * p.guardEntries)
                facts.Add($"你更常用闪避，闪了{p.evades}次，架防{p.guardEntries}次。");
            if (facts.Count < 3 && p.guardEntries >= 3 && p.guardEntries > 2 * p.evades)
                facts.Add($"你更常架防，这局架防{p.guardEntries}次，闪避{p.evades}次。");
            p.statements = facts.ToArray();
            return p;
        }

        internal void Read()
        {
            answer = Ticket.Completion.GetAwaiter().GetResult();
            if (!answer.complete) return;
            foreach (string line in statements)
                if (answer.text == "\"" + line + "\"") { selected = line; break; }
        }
    }
}
