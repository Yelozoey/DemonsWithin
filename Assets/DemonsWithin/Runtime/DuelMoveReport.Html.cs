using System;
using System.Collections.Generic;
using System.Net;
using System.Text;

namespace DemonsWithin
{
    internal sealed partial class DuelMoveReport
    {
        // Local standalone report. All model strings and file-derived values are
        // escaped; no external stylesheets, playback identifiers or network calls.
        private string Html(string key)
        {
            static string H(string value) => WebUtility.HtmlEncode(value ?? "—");
            static string When(int step) => step > 0 ? $"第 {step} 步" : "—";
            var html = new StringBuilder(16384);
            html.Append(@"<!doctype html><html lang='zh-CN'><meta charset='utf-8'>
<meta name='viewport' content='width=device-width, initial-scale=1'>
<meta http-equiv='Content-Security-Policy' content=""default-src 'none';style-src 'unsafe-inline'"">
<title>心魔 · 逐招复盘</title>
<style>
*{box-sizing:border-box}body{background:#11141a;color:#ede8da;font:15px/1.7 'Microsoft YaHei',system-ui,sans-serif;margin:0}
main{width:min(1060px,94vw);margin:34px auto 5rem}header,small,.split,section,.title{display:flex;align-items:baseline;gap:14px;flex-wrap:wrap}
header,.split{justify-content:space-between}header{padding-bottom:12px;border-bottom:1px solid #444549;color:#efd099;letter-spacing:2px;font-weight:700}
small,.dim,.key,aside{color:#abaeb5;font-size:13px;font-weight:400;letter-spacing:.03em}small{gap:9px}h1{font-size:clamp(23px,3.5vw,34px);line-height:1.42;margin:26px 0 8px}
p{margin:5px 0;max-width:66em}h2{font-size:18px;margin:28px 0 8px}b{color:#efca8b;font-weight:600}em{color:#89d8c9;font-style:normal}strong{font-weight:600}
section{margin:24px 0 10px;background:#1d2229;gap:0;border-block:1px solid #373c42}
section div{padding:13px 19px;flex:1;min-width:135px}section b{display:block;font-size:22px;font-variant-numeric:tabular-nums;color:#f6eddc}
section div:nth-child(2) b{color:#80d6c2}.slow{color:#ffa28d}aside{margin:14px 0}summary{cursor:pointer;list-style:none;padding:13px 10px}summary::-webkit-details-marker{display:none}
details{border-bottom:1px solid #30353e}details[open],summary:hover{background:#1b2028}
.line{display:grid;grid-template-columns:80px 1fr 1.3fr 120px 90px 13px;align-items:center;gap:10px}
.line>*{min-width:0;overflow-wrap:anywhere}.line:after{content:'＋';color:#d1b88c}details[open] .line:after{content:'−'}
.key{padding:10px;border-bottom:1px solid #69605a}.key:after{content:''}.key,.mono{font-variant-numeric:tabular-nums}.num{font-family:Consolas,monospace;font-size:16px}
.detail{margin:0 16px 16px;padding:9px 16px 12px;border-left:2px solid #756347;background:#171b22;overflow-wrap:anywhere}
.detail p{font-size:14px;color:#d1d2d5;margin:7px 0}.detail span{color:#a4a8af;margin-right:12px}
input{accent-color:#ebc27d}label{cursor:pointer;padding:4px 10px 5px 1px;color:#c7c9ce;font-size:14px}#used:checked~details:not(.done),#player:checked~details.self{display:none}
footer{font-size:13px;color:#9b9da4;margin:22px 0}.source{padding-top:14px}
@media(max-width:740px){.key{display:none}.line{grid-template-columns:54px 1fr 88px 18px;gap:3px 6px}.decision{grid-column:2;grid-row:2}.elapsed{grid-column:3;grid-row:2}.line:after{grid-column:4;grid-row:1}.detail{margin:0 4px 10px}.num{font-size:14px}section div{min-width:33%;padding:10px}section b{font-size:18px}}
</style><main>");
            html.Append($"<header>心魔　/　逐招复盘<small>{H(model)}　·　{H(key.Substring(0, 15))}</small></header>");
            html.Append("<h1>").Append(H(portrait?.selected ?? "本局动作记录")).Append("</h1>");
            if (portrait?.selected != null) html.Append("<small>Qwen 从本局有记录支持的描述中选出的画像</small>");
            html.Append("<p class='source'>").Append(H(profile)).Append("</p>");
            html.Append("<p><small>").Append(H(WeightSummary())).Append("</small></p>");
            var times = new List<int>();
            foreach (var row in moves)
                if (row.selection != null && !row.recovered) times.Add(row.answer.elapsedMs);
            times.Sort();
            string maximum = times.Count == 0 ? "—" : $"{times[^1]} ms";
            string median = times.Count == 0 ? "—" : $"{times[(times.Count - 1) / 2]} ms";
            html.Append("<section>");
            Metric("完整回答", $"{complete}/{moves.Count}");
            Metric("1.5 秒内有效", $"{inTime}");
            Metric("中位用时", median);
            Metric("最长用时", maximum);
            Metric("采纳", adopted.ToString());
            Metric("执行", executed.ToString());
            html.Append("</section>");
            html.Append($"<aside>你出招 {playerAttacks} 次，心魔出招 {demonAttacks} 次。另计进入架防、闪避、识破、弹反和下砸起跳。");
            html.Append("每个动作触发一次对后续交手的判断。采纳后仍可能被打断，执行也可能落空。局末画像单列。");
            if (recovered > 0 || portrait?.recovered == true)
                html.Append($"<br>重启后补答 {recovered} 条，画像补答 {(portrait.recovered ? "是" : "否")}。补答只供复盘，不参与对战或实时达标统计。");
            html.Append("</aside>");
            html.Append(@"<h2>逐招记录</h2><input type='checkbox' id='used'><label for='used'>只看已执行</label>
<input type='checkbox' id='player'><label for='player'>只看玩家触发</label>
<div class='key line'><span>编号</span><span>触发动作</span><span>模型原答</span><span>实际处理</span><span>用时</span></div>");
            foreach (var r in moves)
            {
                var a = r.answer;
                html.Append($"<details class='{(r.player ? "player" : "self")} {(r.usedAt > 0 ? "done" : "")}'>");
                html.Append($"<summary class='line'><span class='num dim'>#{r.id:D2}</span>");
                html.Append($"<span>{(r.player ? "你" : "心魔")} · {H(r.action)}</span>");
                html.Append($"<b class='decision'>{H(r.selection?.reply ?? a.error)}</b>");
                html.Append(r.usedAt > 0 ? "<em>已执行</em>" : $"<span class='dim'>{H(r.Status)}</span>");
                html.Append($"<span class='elapsed mono {(a.elapsedMs > DuelLocalInference.TargetMs ? "slow" : "dim")}'>{a.elapsedMs} ms</span></summary>");
                html.Append("<div class='detail'>");
                Info("战斗记录", $"第 {r.step} 步　·　{r.distanceCm} 厘米　·　观察第 {r.fromStep} 至 {r.step} 步");
                if (r.attack)
                {
                    int origin = r.parentPlan > 0 ? r.parentPlan : r.originPlan;
                    Info("触发招结果", Row.Translate(r.strike) + $"　·　伤害 {r.damage}" +
                        (origin > 0 ? $"　·　来自 #{origin:D2}" : "") + (r.exampleStep > 0 ? $"　·　示范第 {r.exampleStep} 步" : ""));
                }
                if (r.firstImpact > 0 && r.impacts > 1)
                    Info("同招接触", $"第 {r.firstImpact} 步{Row.Translate(r.firstResult)}，失血 {r.firstDamage}。" +
                        $"第 {r.secondImpact} 步{Row.Translate(r.secondResult)}，失血 {r.secondDamage}。合计 {r.impacts} 次接触。");
                if (r.repeatGuardSource > 0)
                    Info("挡住后续防", $"上次 #{r.repeatGuardSource:D2} 漏掉第二下。这次挡住头一下后，" +
                        $"第 {r.repeatGuardFrom} 至 {r.repeatGuardLast} 步继续架防。");
                if (r.expectedGap > 0)
                    Info("前两次节奏", $"来自 #{r.priorImpact:D2} 和 #{r.latestImpact:D2}，两下预计相隔 {r.expectedGap * 20} 毫秒。" +
                        (r.guardReadFrom > 0 ? $"第 {r.guardReadFrom} 至 {r.guardReadLast} 步保持架防。" : ""));
                if (r.defenseSeen > 0)
                    Info("来招识别", $"第 {r.step} 步起招，第 {r.defenseSeen} 步按当前来招尝试防守。" +
                        $"经过 {(r.defenseSeen-r.step)*20} 毫秒，识别门槛 {r.defenseDelayMs} 毫秒。");
                if (r.interruptedBy > 0)
                    Info("打断来源", $"你的 #{r.interruptedBy:D2} 在第 {r.resolvedAt} 步打断了这招");
                if (r.pairWaitFrom > 0)
                    Info("等你第二拍", $"前两次示范的第二招在第 {r.pairPrevious}、{r.pairExampleEnd} 步。" +
                        $"上次两招相隔 {(r.pairExampleEnd-r.pairExampleStart)*20} 毫秒。本次第 {r.pairWaitFrom} 至 {r.pairWaitLast} 步暂缓模仿。");
                if (r.pairBreak > 0 && r.pairBreak < r.id && r.pairBreak <= moves.Count)
                {
                    var previous = moves[r.pairBreak - 1];
                    Info("回敬记录", $"上次回敬 #{previous.id:D2} 被你的 #{previous.interruptedBy:D2} 打断" +
                        (r.priorBreak > 0 ? $"，更早的 #{r.priorBreak:D2} 也被打断" : ""));
                }
                if (r.counterProof > 0 && r.counterProof < r.id && r.counterProof <= moves.Count)
                {
                    var counter = moves[r.counterProof-1];
                    Info("调整效果", $"根据 #{counter.originPlan:D2} 改用收招反击，#{counter.id:D2} 实际命中，造成 {counter.damage} 点伤害");
                }
                Info("模型收到", r.observation);
                Info("合法回答", string.Join("　/　", Array.ConvertAll(r.options, o => o.reply)));
                Info("原始返回", $"{a.text}　·　{a.reason ?? a.error}　·　{a.backend}");
                if (!string.IsNullOrEmpty(a.weights)) Info("实际权重", a.weights == "base" ? "原权重" : a.weights);
                if (!string.IsNullOrEmpty(a.requestedWeights) && a.requestedWeights != a.weights)
                    Info("预期权重", a.requestedWeights);
                if (!string.IsNullOrEmpty(a.startupIssue)) Info("启动过程", a.startupIssue);
                if (!string.IsNullOrEmpty(a.failover)) Info("推理切换", a.failover);
                if (r.selection != null) Info("证据与意图", r.selection.evidence + "　·　" + r.selection.intent);
                Info("后续处理", $"采纳 {When(r.appliedAt)}　·　执行 {When(r.usedAt)}　·　{r.Note}");
                if (r.Footwork != null) Info("步法与连段", r.Footwork);
                if (r.linkedAttacks > 0) Info("后续出招", $"含所有后续连段共 {r.linkedAttacks} 招　·　累计伤害 {r.linkedDamage}");
                Info("答复耗时", $"排队 {a.waitingMs} ms　·　请求往返 {a.roundTripMs} ms　·　其中输入计算 {a.promptMs} ms、生成 {a.generateMs} ms");
                Info("词元", $"输入 {a.inputTokens}　·　复用 {a.cachedTokens}　·　生成 {a.outputTokens}　·　请求次数 {a.attempts}");
                html.Append("</div></details>");
            }
            html.Append("<footer>每步为 20 毫秒战斗时间。回答用时按现实时间测量，包含排队。每次触发只统计一次。<details><summary>查看固定提示与局末画像依据</summary>");
            Info("逐招提示", instruction);
            if (portrait != null)
            {
                Info("画像提示", portrait.instruction);
                Info("可核实描述", string.Join("　", portrait.statements));
                Info("画像原答", portrait.answer?.text);
                if (portrait.answer?.weights is string weights) Info("画像权重", weights == "base" ? "原权重" : weights);
            }
            return html.Append("</details></footer></main></html>").ToString();

            void Metric(string name, string value) => html.Append($"<div><small>{H(name)}</small><b>{H(value)}</b></div>");
            void Info(string name, string value) => html.Append($"<p><span>{H(name)}</span>{H(value)}</p>");
        }
    }
}
