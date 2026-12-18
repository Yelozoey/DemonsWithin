"""Build a self-contained local comparison from two free-decoding logs; no server required."""
from __future__ import annotations
import argparse
import collections
import csv
import html
import json
import math
from pathlib import Path
import statistics

from corpus import digest
from worker import load

CATEGORIES = dict(observed="实战观察", counterfactual="受控反例", portrait="局末画像",
                  reconstructed="回放重算",style_control="画像对照",switch_control="换招对照",
                  switch_replay="换招回放",return_control="退步反击对照", copy_control="模仿与收招对照",
                  risk_control="压制与换招对照")
TOPIC = dict(forecast_return="退步反击",forecast_swap="防换试探",cover="架防", escape="脱身", reassess="识破诱导", stride="步法",
             pursuit="空连", pair="惯用连段", delay="诱导出手", lift="挑空", opener="重复起手",
             orbit="绕步", portrait="画像", change="调整应对",cooldown="闪避冷却")


def comparison(split, before, after, adapter, reference=None):
    def parse(path):
        spec=json.loads(path.with_suffix(".json").read_text("utf8"))
        if spec["capture"] or spec["split"] != digest(split) or not spec["shuffled"]:
            raise ValueError("Unmatched evaluation")
        with path.open(encoding="utf-8-sig") as f:
            data=list(csv.DictReader(f))
        return spec,data
    a,first = parse(before)
    b,last = parse(after)
    for key in ("seed","rows","worker","split"):
        if a[key]!=b[key]:
            raise ValueError("non-identical setup "+key)
    if a.get("model") != b.get("model") or a["handshake"].split("\t")[:2] != b["handshake"].split("\t")[:2]:
        raise ValueError("different base model or inference backend")
    if a["adapter"]!=(digest(reference) if reference else None) or b["adapter"]!=digest(adapter):
        raise ValueError("wrong adapter")
    if a["adapter"]==b["adapter"]:
        raise ValueError("wrong adapter")
    expected=load(split)
    if a["rows"] != len(expected):
        raise ValueError("unexpected number of prompts")
    records=[]
    seen=set()
    for x,y in zip(first,last,strict=True):
        n=int(x["id"])
        if n in seen or not 1<=n<=len(expected):
            raise ValueError("mismatched id")
        seen.add(n)
        ex=expected[n-1]
        for r in (x,y):
            for k in ("id","target","kind","source","focus"):
                if r[k]!=str(ex[k]):
                    raise ValueError("task mismatch "+k)
            if (r["answer"] not in ex["choices"] or int(r["outputs"])<1 or
                not math.isfinite(float(r["ms"])) or float(r["ms"])<=0):
                raise ValueError("incomplete answer")
            if (r["answer"]==ex["target"]) != (r["match"]=="1"):
                raise ValueError("label mismatch")
        records.append(dict(**ex,base=x["answer"],candidate=y["answer"],before=float(x["ms"]),after=float(y["ms"])))
    if len(seen)!=len(expected):
        raise ValueError("partial run")
    return records


def panel(items):
    groups = collections.defaultdict(list)
    for r in items:
        groups[r["kind"]].append(r)
    boxes = []
    for k, rows in groups.items():
        count=lambda f: sum(r[f]==r["target"] for r in rows)
        boxes.append(f'<article>{CATEGORIES[k]} · {len(rows)} 条<b>{count("base")} <i>→</i> {count("candidate")}</b>与预先标注一致</article>')
    old,new=(statistics.median(r[k] for r in items) for k in ("before","after"))
    boxes.append(f'<article>单条推理 · 毫秒<b>{old:.2f} <i>→</i> {new:.2f}</b>全样本中位数</article>')
    return "".join(boxes)


def annotate_live(items, split, root, adapter):
    """Attach one trace from its original bout. Never attribute a replayed
    answer to a fighter who did not actually select and use it in that bout.
    """
    from battle import audit
    spec = json.loads(split.with_name("split.json").read_text("utf8"))["live"]
    trained = digest(adapter)
    if spec["adapter"] != trained:
        raise ValueError("recorded adapter differs")
    reports = {}
    for name, checksum in spec["files"].items():
        if not name or any(c not in "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-_" for c in name):
            raise ValueError("invalid local replay name")
        folder = root / name / "match"
        facts = audit(folder)
        if facts["raw"] != checksum or facts["weights"] not in ("base",trained):
            raise ValueError("recording changed")
        path, = (folder/"MoveReports").glob("*.json")
        reports[name] = (json.loads(path.read_text("utf-8-sig")), facts["weights"])
    for r in items:
        report, weights = reports[r["source"]]
        row = report["moves"][r["move"]-1] if r["move"] else report["portrait"]
        if row["observation"] != r["facts"] or row["answer"]["weights"] != weights:
            raise ValueError("unexpected live trace")
        who = "原版" if weights == "base" else "候选版"
        answer = row["answer"]
        lines = [f'这局使用{who}，{answer["elapsedMs"]} 毫秒收到 {json.loads(answer["text"])}。']
        tags = []
        if r["move"]:
            if row.get("pairBreak"):
                tags.append("break")
                for key in ("priorBreak","pairBreak"):
                    if row.get(key):
                        prior = report["moves"][row[key]-1]
                        lines.append(f'心魔的 #{prior["id"]} 曾被玩家的 #{prior["interruptedBy"]} 打断。')
            if row["usedAt"]:
                tags.append("acted")
                lines.append(f'第 {row["usedAt"]} 步执行了{row["selection"]["label"]}。')
                if row["linkedAttacks"]:
                    lines.append(f'关联出招 {row["linkedAttacks"]} 次，合计造成 {row["linkedDamage"]} 点伤害。')
                for act in report["moves"]:
                    if (act.get("parentPlan") or act.get("originPlan")) == r["move"] and act.get("interruptedBy"):
                        lines.append(f'这次出招 #{act["id"]} 被玩家 #{act["interruptedBy"]} 打断。')
            else:
                lines.append("采纳后没有执行。" if row["appliedAt"] else "没有采纳。")
                reason = row.get("interruption") or row.get("verdict")
                known = {"New move read":"被新判断替代", "Newer move read":"被新判断替代",
                         "Emergency defense":"紧急防守接替", "Posture broken":"架势被破",
                         "Duel finished":"本局结束", "Queued strategy became stale":"等待时局势改变",
                         "Strategy window ended":"时机已过", "Strategy premise changed":"局势已变",
                         "Player disengaged":"玩家已收手", "Hit reaction":"处于受击状态"}
                if reason:
                    lines.append(known.get(reason,reason))
        r.update(trace=" ".join(lines), tags=tags)


def publish(items, model, target):
    rows=[]
    for r in sorted(items,key=lambda x:(x["candidate"]==x["base"],x["kind"]!="observed",x["id"])):
        h=html.escape
        x, y = h(r["base"]), h(r["candidate"])
        p = r["kind"]
        style = "good" if r["candidate"]==r["target"] else "bad"
        tags = p + (" same" if x==y else " diff") + (" err" if style=="bad" else "")
        tags += " " + " ".join(r.get("tags",[]))
        trace = ("<em>原局实际发生</em><p>"+h(r["trace"])+"</p>") if r.get("trace") else ""
        text = r['facts'].removesuffix("答案：")
        category = CATEGORIES[p]
        opts = "　·　".join(h(s) for s in r["choices"])
        rows.append(f"""<details data-type="{tags}"><summary><div class="case"><em>{category} · {TOPIC[r["focus"]]}</em>
<span>{h(r["source"])}　#{r["move"]}</span></div>
<div>{x}<small>{r["before"]:.1f} ms</small></div><div class="{style}">{y}<small>{r["after"]:.1f} ms</small></div>
<div>{h(r["target"])}</div></summary>
<section>{trace}<em>送入模型的观察</em><p>{h(text)}</p><em>允许的回答</em><p>{opts}</p>
<em>固定指令</em><p>{h(r['instruction'])}</p></section></details>""")
    result = """<!doctype html><html lang="zh-CN"><meta charset="UTF-8"><meta name="viewport" content="width=device-width, initial-scale=1">
<title>心魔 · 权重对照</title><style>
*{box-sizing:border-box}body{margin:0;color:#f5eee6;background:#121317;font:15px/1.65 "Microsoft YaHei",sans-serif}
main{max-width:1170px;margin:0 auto;padding:36px 32px 70px}h1{margin:14px 0 4px;font:600 38px/1.25 "Microsoft YaHei",sans-serif}
.brand,em{font-style:normal;color:#f2c385}.brand{letter-spacing:3px;font-size:13px}p{margin:6px 0 13px;color:#c6c8cc}
.strip{display:grid;grid-template-columns:repeat(4,1fr);gap:10px;margin:28px 0 18px}article{padding:14px 17px;background:#1f2128;border-top:2px solid #b98954;color:#bfc0ca;font-size:13px}b{display:block;font-size:26px;color:#fbf4e8;font-variant-numeric:tabular-nums}i{font-weight:400;font-style:normal;color:#ba9160}.good{color:#97ddca}.bad{color:#ffad9a}
button{appearance:none;color:#c7cbd4;font:inherit;font-size:14px;border:1px solid #393a42;background:#202129;border-radius:4px;padding:6px 13px;cursor:pointer}
button.on{color:#181818;background:#f6c687;border-color:#f6c687}nav{display:flex;flex-wrap:wrap;gap:6px;align-items:center;padding:20px 0 14px}#total{color:#a0a7b7;margin-left:auto}small,span{display:block;font-size:12px;color:#9fa8b9}
summary,header{display:grid;grid-template-columns:1fr 1.3fr 1.3fr 1.25fr;gap:20px;padding:14px 12px;list-style:none;overflow-wrap:anywhere}
header{background:#25252c;font-size:13px;color:#e9c89d;position:sticky;top:0}details{border-bottom:1px solid #33363f}
summary{cursor:pointer}details[open],summary:hover{background:#1b1d24}section{padding:8px 18px 12px;font-size:14px;overflow-wrap:anywhere}
@media(max-width:790px){main{padding:22px 15px}.strip,summary,header{grid-template-columns:1fr 1fr;gap:10px}summary{font-size:14px}h1{font-size:28px}b{font-size:20px}header{position:static}article{padding:10px}}
</style><main><div class="brand">心魔　 /　 本地权重验证</div><h1>同一局面，心魔怎么选</h1>
<p>同一批观察、指令和候选顺序。左侧是原版 Qwen2.5 1.5B，右侧加载了末层 LoRA。点开任意一行即可查看模型收到的信息。</p>
<div class="strip">__PANEL__</div>
<p>取自 __N__ 场保留脚本对局。实战观察是从真实运行的游戏记录中抽取的决策题，反例在原观察上改变条件，画像每局至多一条。标注侧重可辨认的模仿、受压应对和识破诱导。指标只说明与标注的一致程度，无法推断真人胜率。</p>
<small>原版和候选版均使用约束解码，显示完整原答。统计本地进程往返耗时，包含生成，排除模型启动和预热。游戏内另外记录排队、采纳与实际动作。</small>
<small>候选权重 SHA-256　__HASH__</small>
<nav><button data-key="diff" class="on">答案有变化</button><button data-key="observed">实战观察</button><button data-key="counterfactual">受控反例</button><button data-key="portrait">局末画像</button><button data-key="err">候选偏差</button><button data-key="all">全部</button><div id="total"></div></nav>
<header><div>来源与题型</div><div>原版回答</div><div>候选回答</div><div>预期回答</div></header>
__ROWS__</main><script>
const buttons=[...document.querySelectorAll('button')], entries=[...document.querySelectorAll('details')];
function filter(button){let count=0;for(const r of entries){r.hidden=button.dataset.key!='all'&&!r.dataset.type.split(' ').includes(button.dataset.key);if(!r.hidden)count++;}
for(const b of buttons)b.classList.toggle('on',b===button);document.getElementById('total').textContent=count+' / '+entries.length+' 条';}
buttons.forEach(b=>b.addEventListener('click',()=>filter(b)));filter(buttons[0]);
</script></html>"""
    if any("trace" in x for x in items):
        controls = '<button data-key="acted">原局已执行</button>'
        if any("break" in x.get("tags",[]) for x in items):
            controls = '<button data-key="break">回敬曾被打断</button>' + controls
        result=result.replace('<button data-key="portrait">',controls+'<button data-key="portrait">').replace(
            "游戏内另外记录排队、采纳与实际动作。","展开可看原局用了哪版权重、实际回答和后续动作。表格中的两个回答来自交叉回放，只有原局记录可用来判断是否真正执行。")
    if not any(x["kind"]=="counterfactual" for x in items):
        result=result.replace("场保留脚本对局", "场实战脚本对局").replace(
            "反例在原观察上改变条件", "两组实际遇到的局面合并去重后交叉回放，排除已用于训练、调参和先前盲测的观察"
        ).replace('<button data-key="counterfactual">受控反例</button>',"")
    result=result.replace("__PANEL__",panel(items)).replace("__N__",str(len({r["source"] for r in items})))
    target.write_text(result.replace("__HASH__",digest(model)).replace("__ROWS__","".join(rows)),encoding="utf8")


if __name__=="__main__":
    parser=argparse.ArgumentParser()
    for key in ["data","original","alternative","adapter","html"]:
        parser.add_argument(key,type=Path)
    parser.add_argument("--bouts",type=Path,help="root of the original live matches in the split")
    args=parser.parse_args()
    runs=comparison(args.data,args.original,args.alternative,args.adapter)
    if args.bouts:
        annotate_live(runs,args.data,args.bouts,args.adapter)
    publish(runs,args.adapter,args.html)
    print(len(runs),"complete rows;",sum(x['base']!=x['candidate'] for x in runs),"changed")

