"""Read-only inventory of the base and the distinct local FFN adapters.

Only SHA-256 identities count. An earlier adapter can be both selectable
and the parent of another one. Report it once, as selectable. Runs with no
export are separate. Nothing here changes the editor selection or a weight.
"""
import argparse
from collections import Counter, defaultdict
from datetime import datetime
import html
import json
from pathlib import Path

from corpus import digest
from fit import BASE_HASH
from gguf_weights import read_params

LABELS = {"editor":"可选", "active":"验证中", "parent":"训练中间版", "retired":"未入选"}


def classify(retained, pending, parents):
    keep = set(retained) | set(pending)
    if set(retained) & set(pending) or not keep <= set(parents):
        raise ValueError("unknown or duplicate selection")
    earlier = set()
    for start in keep:
        path = {start}
        parent = parents[start]
        while parent is not None:
            if parent in path or parent not in parents:
                raise ValueError("missing or circular training history")
            path.add(parent)
            earlier.add(parent)
            parent = parents[parent]
    return {key: "editor" if key in retained else "active" if key in pending else
            "parent" if key in earlier else "retired" for key in parents}


def read(file):
    return json.loads(file.read_text("utf-8-sig"))


def inventory(work, project, blob, candidates):
    if digest(blob) != BASE_HASH:
        raise ValueError("unexpected base")
    editor = project/"Training"/"DuelEcho"
    config = read(project/"UserSettings"/"DuelInference.json")
    seen, aliases, retained, precision = {}, defaultdict(list), {}, {}
    files = sorted(work.rglob("*.gguf"))+sorted(editor.glob("*.gguf"))
    for file in files:
        available = file.parent == editor
        metadata = file.with_suffix(".fit.json") if available else file.with_name("fit.json")
        identity = digest(file)
        alias = file.stem if available else file.parent.relative_to(work).as_posix()
        aliases[identity].append(alias)
        if available:
            retained[identity] = alias
        if not metadata.exists() and not available:
            continue  # an additional copy is allowed only with a verified twin
        details = read(metadata)
        if (details["base_sha256"].lower() != BASE_HASH or
                details["adapter_sha256"].lower() != identity):
            raise ValueError("identity mismatch "+alias)
        a,b = read_params(file)
        if details.get("parameters",a.size+b.size) != a.size+b.size:
            raise ValueError("parameter count mismatch "+alias)
        initial = details.get("initial_adapter")
        if initial:
            initial = initial.lower()
        if identity in seen and seen[identity] != initial:
            raise ValueError("unresolved lineage "+alias)
        seen[identity] = initial
        precision[identity] = dict(rank=a.shape[0], parameters=a.size+b.size, size=file.stat().st_size)
    if set(aliases) != set(seen):
        raise ValueError("adapter has no metadata")
    pending = {digest(p) for p in candidates}
    modes = classify(retained, pending, seen)
    default = config.get("adapterSha256","").lower()
    if default and (not default in retained or retained[default]!=config["choice"]):
        raise ValueError("unverified editor selection")
    records = []
    for key in seen:
        records.append(dict(sha=key, parent=seen[key], status=modes[key], **precision[key],
                            name=retained.get(key,aliases[key][0]), default=default==key,
                            copies=aliases[key]))
    records.sort(key=lambda r: (list(LABELS).index(r["status"]), r["name"]))
    excluded = [p.parent.relative_to(work).as_posix() for p in sorted(work.rglob("fit.json"))
                if not p.with_name("duel.gguf").exists() and not read(p).get("adapter_sha256")]
    return dict(stamp=datetime.now().astimezone().isoformat(timespec="seconds"),
                base=BASE_HASH, choice=config["choice"], distinct=len(records),
                on_disk=len(files), bytes=sum(r["size"] for r in records),
                counts=Counter(modes.values()), entries=records, no_export=excluded)


def page(record):
    e=html.escape
    names={r["sha"]:r["name"].replace("DuelEcho-","") for r in record["entries"]}
    names[None]="Qwen 原版"
    counts=record["counts"]
    body=[]
    for item in record["entries"]:
        name=e(names[item["sha"]])
        digits=f'{item["parameters"]:,}'
        active=" · 编辑器默认" if item["default"] else ""
        body.append(f'<tr class="{item["status"]}"><td>{name}{active}</td><td>{LABELS[item["status"]]}</td>'
                    f'<td>{e(names[item["parent"]])}</td><td>{item["rank"]}</td><td>{digits}</td>'
                    f'<td><details><summary><code>{item["sha"][:12]}</code></summary>'
                    f'<code>{item["sha"]}</code><br>{e(" / ".join(item["copies"]))}</details></td></tr>')
    tiles="".join(f'<section><strong>{counts.get(k,0)}</strong>{v}</section>' for k,v in LABELS.items())
    missing=e("、".join(record["no_export"])) or "无"
    return f"""<!doctype html><html lang="zh-CN"><meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>心魔 · 本机权重记录</title><style>
*{{box-sizing:border-box}}body{{color:#f1eee6;background:#111315;font:15px/1.55 'Microsoft YaHei',sans-serif;margin:0 auto;max-width:1180px;padding:3vw}}
header,aside{{color:#bcbfbe;font-size:14px}}header{{padding:8px 0 18px;border-bottom:1px solid #544934}}
h1{{font:700 clamp(25px,3.15vw,41px)/1.4 serif;margin:1em 0 .45em}}p,aside{{max-width:76em}}
b,.editor td:first-child,summary,strong{{color:#efbf78}}.active td:first-child{{color:#8ed5cc}}
article{{display:grid;grid-template-columns:repeat(auto-fit,minmax(128px,1fr));gap:12px;margin:28px 0}}
section{{border-top:2px solid #b29163;background:#1b1f22;padding:14px}}strong{{display:block;font-size:27px}}
div{{overflow:auto}}table{{border-collapse:collapse;width:100%;text-align:left;white-space:nowrap;font-variant-numeric:tabular-nums}}
td,th{{padding:10px 14px;border-bottom:1px solid #353a3c}}th{{color:#abbbba;background:#1d2225}}
summary{{cursor:pointer;white-space:nowrap}}details{{width:216px;white-space:normal;overflow-wrap:anywhere}}aside{{margin:1.5em 0}}
code{{overflow-wrap:anywhere}}a{{color:#efbf78}}</style>
<header>心魔　/　本机模型记录　　　{e(record["stamp"].replace("T"," "))}</header>
<h1>一份 Qwen 基座，{record["distinct"]} 份不同的微调权重</h1>
<p>编辑器当前选择 <b>{e(record["choice"])}</b>。同一份增量可以在训练目录和项目目录各存一次。
按 SHA-256 合并重复文件后，{record["on_disk"]} 个文件共对应 {record["distinct"]} 份增量，合计 {record["bytes"]/1048576:.2f} MiB。原始模型另计。</p>
<article>{tiles}</article>
<div><table><thead><tr><th>权重</th><th>进度</th><th>从哪份接着训练</th><th>秩</th><th>参数总数</th><th>文件指纹与别名</th></tr></thead>
<tbody>{"".join(body)}</tbody></table></div>
<aside>可选项按项目内的权重与训练清单核对。训练中间版保留在可选版或验证版的训练链上。未入选指不在这些路径上的候选，文件保留供复现。验证中表示仍在对战考核。训练方案没有导出文件的另记为 {missing}。</aside>
<aside>原始模型为 Qwen2.5-1.5B Instruct Q4_K_M<br><code>{record["base"]}</code></aside>
<a href="心魔-权重记录.json">查看完整机器记录</a></html>"""


if __name__=="__main__":
    cli=argparse.ArgumentParser()
    for name in ("work","project","base","directory"):
        cli.add_argument(name,type=Path)
    cli.add_argument("--pending",nargs="*",type=Path,default=[])
    args=cli.parse_args()
    data=inventory(args.work,args.project,args.base,args.pending)
    for ext,text in (("html",page(data)),("json",json.dumps(data,ensure_ascii=False,indent=2))):
        (args.directory/("心魔-权重记录."+ext)).write_text(text,encoding="utf8")
    print({k:v for k,v in data.items() if k not in ("entries","base")})
