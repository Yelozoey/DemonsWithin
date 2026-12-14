"use strict";

const get = id => document.getElementById(id);
const results = { win: "胜利", loss: "落败", draw: "平局", abandoned: "未完成" };
const exitReasons = { menu: "返回主菜单", quit: "关闭游戏", reset: "重开", page_closed: "关闭网页", web_timeout: "断线恢复记录" };
const inputNames = {
  Move: "移动", Quick: "攻击", Guard: "格挡", Sprint: "冲刺", Walk: "慢走",
  Dodge: "闪避", AirDive: "下踢", AirOpener: "腾空拳", Jump: "跳跃", BlinkStrike: "闪身",
};
const phases = { Performed: "按下", Canceled: "松开", Buffered: "已缓冲", Consumed: "已执行", Expired: "缓冲到期" };
const decisionNames = {
  request: "请求策略", selected: "模型选中", accepted: "采纳", queued: "待执行",
  strategy_applied: "策略生效", used: "实际执行", rejected: "拒绝",
  interrupted: "打断", canceled: "取消", observed: "观察", ended: "结束",
  warmup_started: "预热开始", warmup_ready: "预热就绪",
  branch_setup_started: "支线起手", branch_started: "支线已接出",
  pattern_changed: "玩家变招", pattern_confirmed: "确认新习惯",
};
const responses = {
  Wait: "等待", EarlyParry: "提前弹反", Parry: "弹反", Mikiri: "识破", Dodge: "闪避",
  Guard: "格挡", Attack: "抢攻", Retreat: "后撤", Approach: "靠近", Strafe: "侧移",
};
const ranges = { Near: "近", Mid: "中", Far: "远" };
const decisionReasons = {
  Timeout: "超时", "Strategy premise changed": "交手条件已变", "Game paused": "游戏暂停",
  "Duel abandoned": "玩家离开对局",
};
const timeFormat = new Intl.DateTimeFormat("zh-CN", {
  month: "2-digit", day: "2-digit", hour: "2-digit", minute: "2-digit", second: "2-digit", hour12: false,
});

let refreshPending = false;
let lastRows = "";
let selectedId = "";
let readSequence = 0;

const platformName = match => match.platform ?? (match.version?.startsWith("web-") ? "Web" : "Windows");

function time(timestamp) {
  const value = new Date(timestamp);
  return Number.isNaN(value.getTime()) ? "—" : timeFormat.format(value);
}

async function read(path) {
  const response = await fetch(path, { cache: "no-store" });
  if (!response.ok) throw new Error("读取失败");
  return response.json();
}

function text(id, value) {
  get(id).textContent = value;
}

function renderRows(matches) {
  const matchIds = matches.map(match => [match.id, match.receivedAt, match.outcome, platformName(match)].join("|")).join();
  if (lastRows === matchIds) return;
  lastRows = matchIds;
  const rows = document.createDocumentFragment();
  for (const match of matches) {
    const row = rows.appendChild(document.createElement("tr"));
    const when = row.insertCell();
    const link = when.appendChild(document.createElement("button"));
    link.type = "button";
    link.className = "match-link";
    link.dataset.match = match.id;
    link.textContent = time(match.receivedAt);
    link.addEventListener("click", () => openDetails(match.id));
    if (match.validationRun) {
      const badge = when.appendChild(document.createElement("span"));
      badge.className = "qa";
      badge.textContent = "验证局";
    }
    row.insertCell().textContent = platformName(match);
    row.insertCell().textContent = match.mode === "LLM" ? "LLM" : "行为树";
    const result = row.insertCell();
    result.textContent = results[match.outcome] ?? "—";
    result.className = match.outcome;
    row.insertCell().textContent = match.seconds.toFixed(1) + " 秒";
    row.insertCell().textContent = match.inputCount;
    row.insertCell().textContent = match.llmCount;
  }
  get("matches").replaceChildren(rows);
  markSelection();
}

function markSelection() {
  for (const button of get("matches").querySelectorAll("button"))
    button.setAttribute("aria-current", String(button.dataset.match === selectedId));
}

async function refresh() {
  if (refreshPending) return;
  refreshPending = true;
  get("refresh").disabled = true;
  try {
    const data = await read("/api/overview");
    const receiver = get("receiver");
    receiver.textContent = data.receiverOnline === null ? "已连接数据库" :
      data.receiverOnline ? "接收服务在线" : "接收服务未连通";
    receiver.className = "status" + (data.receiverOnline === true ? " online" : data.receiverOnline === false ? " offline" : "");
    for (const key of ["received", "win", "loss", "draw", "abandoned"]) text(key, data.totals[key] ?? 0);
    text("updated", time(data.updatedAt));
    text("empty", "还没有已上传的对局");
    get("empty").hidden = data.matches.length !== 0;
    get("table-wrap").hidden = data.matches.length === 0;
    renderRows(data.matches);
  } catch {
    text("receiver", "面板读取失败");
    get("receiver").className = "status offline";
    text("empty", "暂时无法读取数据库");
    get("empty").hidden = false;
  } finally {
    refreshPending = false;
    get("refresh").disabled = false;
  }
}

function renderList(id, values, format) {
  const items = document.createDocumentFragment();
  for (const entry of [...values].reverse()) {
    const item = items.appendChild(document.createElement("li"));
    item.textContent = [`步 ${entry.step ?? "—"}`, ...format(entry).filter(Boolean)].join(" · ");
  }
  if (!values.length)
    items.appendChild(document.createElement("li")).textContent = "暂无记录";
  get(id).replaceChildren(items);
}

function renderResponses(match) {
  const { eligible, predictions, correct } = match.responseMetrics;
  const tail = match.droppedOpportunities ? ` · 较早有 ${match.droppedOpportunities} 条交手未保留` : "";
  text("response-metrics", `${eligible} 次有效交手 · ${predictions} 次预测 · 猜中 ${correct} 次${tail}`);
  const rows = document.createDocumentFragment();
  for (const exchange of match.responseReplay) {
    const row = rows.appendChild(document.createElement("tr"));
    const p = exchange.prediction;
    row.insertCell().textContent = `${exchange.seconds.toFixed(2)} 秒`;
    row.insertCell().textContent = exchange.clip || exchange.opener || "—";
    row.insertCell().textContent = Number.isFinite(exchange.metres) ?
      `${ranges[exchange.range] ?? ""} · ${exchange.metres.toFixed(2)} m` : ranges[exchange.range] ?? "—";
    const forecast = row.insertCell();
    if (p.basis === "rangeWindup") {
      const kind = p.state === "ready" ? "后撤预测" : "后撤线索（未计分）";
      forecast.textContent = kind + " · 同距证据步 " + p.evidence.join("、");
      if (p.state === "ready") forecast.className = p.response === exchange.actual ? "win" : "loss";
    } else if (p.state === "ready") {
      forecast.textContent = `${responses[p.response] ?? p.response} · ${Math.round(p.probability * 100)}% · ${p.samples} 次`;
      forecast.className = p.response === exchange.actual ? "win" : "loss";
    } else {
      forecast.textContent = `${p.state === "recheck" ? "变招后复查" : "继续观察"} · ${p.samples} 次`;
    }
    row.insertCell().textContent = responses[exchange.actual] ?? exchange.actual;
    row.insertCell().textContent = exchange.origin === "recorded" ? "局内记录" : "旧局回算";
  }
  get("responses").replaceChildren(rows);
  get("response-empty").hidden = eligible !== 0;
  get("response-table").hidden = eligible === 0;
  get("response-panel").hidden = false;
}

async function openDetails(id) {
  selectedId = id;
  markSelection();
  const sequence = ++readSequence;
  get("detail").hidden = false;
  get("records").hidden = true;
  get("response-panel").hidden = true;
  text("match-info", "正在读取对局");
  try {
    const match = await read("/api/matches/" + encodeURIComponent(id));
    if (sequence !== readSequence) return;
    const arena = match.arena === "OlympianSkyArenaDuskPolished" ? "血月对战场" : match.arena;
    text("match-info", [
      match.validationRun ? "验证局" : null, platformName(match), arena, results[match.outcome], exitReasons[match.exitReason],
      `版本 ${match.version}`, match.rulesVersion && `规则 ${match.rulesVersion}`,
      `玩家 ${match.playerHealth}/${match.playerMaxHealth}`, `心魔 ${match.demonHealth}/${match.demonMaxHealth}`,
      `模型选中 ${match.modelChoices} 次`, `模型执行 ${match.llmActions} 次`,
    ].filter(Boolean).join(" · "));
    renderList("input", match.input, event => [inputNames[event.action] ?? event.action, phases[event.phase] ?? event.phase]);
    renderList("decisions", match.decisions, event => [
      decisionNames[event.kind] ?? event.kind, event.goal, event.tactic,
      Array.isArray(event.branches) ? event.branches.join(" / ") : null,
      decisionReasons[event.reason] ?? event.reason, event.latencyMs > 0 ? `${event.latencyMs} ms` : null,
    ]);
    renderList("actions", match.actions, event => [
      event.source === "LLM" ? "LLM" : "行为树", event.style, event.clip || event.move,
    ]);
    renderResponses(match);
    get("records").hidden = false;
  } catch {
    if (sequence === readSequence) text("match-info", "暂时无法读取这局记录");
  }
}

get("refresh").addEventListener("click", refresh);
get("close-detail").addEventListener("click", () => {
  readSequence++;
  selectedId = "";
  markSelection();
  get("detail").hidden = true;
});
refresh();
window.setInterval(refresh, 5000);
