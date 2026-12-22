using System.Text;

namespace GitHubTrafficTray;

/// <summary>
/// Weboberfläche des Webservers (eine Seite, ohne externe Abhängigkeiten).
/// Rechnet wie <see cref="MainForm"/>: Zeiträume in UTC-Tagen, Referrer/Pfade: 14-Tage-Stände überlappungsfrei addiert.
/// </summary>
internal static class WebPage
{
    public static readonly byte[] Html = Encoding.UTF8.GetBytes("""
<!DOCTYPE html>
<html lang="de">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>GitHub Traffic</title>
<style>
  :root {
    --back: #0d1117; --panel: #161b22; --button: #21262d; --border: #30363d; --grid: #21262d;
    --text: #e6edf3; --muted: #8b949e; --accent: #2ea043; --danger: #ff7b72;
  }
  * { box-sizing: border-box; }
  html, body { margin: 0; background: var(--back); color: var(--text);
    font: 14px "Segoe UI", system-ui, -apple-system, sans-serif; }
  header { display: flex; flex-wrap: wrap; align-items: center; gap: 8px 16px; padding: 12px 16px;
    border-bottom: 1px solid var(--border); background: var(--panel); }
  header h1 { font-size: 16px; margin: 0 12px 0 0; }
  label { color: var(--text); display: flex; align-items: center; gap: 6px; }
  select { background: var(--button); color: var(--text); border: 1px solid var(--border); border-radius: 6px;
    padding: 5px 8px; font: inherit; max-width: 80vw; }
  button { background: var(--button); color: var(--text); border: 1px solid var(--border); border-radius: 6px;
    padding: 5px 12px; font: inherit; cursor: pointer; }
  button:disabled { color: var(--muted); cursor: default; }
  #fetchMsg { color: var(--muted); font-size: 12px; }
  #fetchMsg.error { color: var(--danger); }
  main { padding: 12px 16px 16px; }
  .charts { display: grid; grid-template-columns: 1fr 1fr; gap: 12px; }
  .chart { border: 1px solid var(--border); border-radius: 6px; padding: 10px 12px 4px; min-width: 0; }
  .chart h2 { font-size: 14px; margin: 0; }
  .chart .sub { color: var(--muted); font-size: 12px; margin: 4px 0 0; }
  .chart svg { display: block; width: 100%; height: 260px; }
  .tables { display: grid; grid-template-columns: 2fr 3fr; gap: 12px; margin-top: 12px; }
  .box { border: 1px solid var(--border); border-radius: 6px; padding: 10px 12px; min-width: 0; overflow-x: auto; }
  .box h2 { font-size: 13px; font-weight: 600; margin: 0 0 8px; }
  table { width: 100%; border-collapse: collapse; }
  th, td { padding: 5px 8px; border-bottom: 1px solid var(--border); text-align: left; word-break: break-word; }
  th { background: var(--panel); cursor: pointer; user-select: none; white-space: nowrap; }
  td.num, th.num { text-align: right; white-space: nowrap; }
  .empty { color: var(--muted); }
  footer { padding: 8px 16px; background: var(--panel); color: var(--muted); border-top: 1px solid var(--border); font-size: 12px; }
  footer.error { color: var(--danger); }
  @media (max-width: 900px) {
    .charts, .tables { grid-template-columns: 1fr; }
  }
</style>
</head>
<body>
<header>
  <h1 id="title">GitHub Traffic</h1>
  <label>Repo: <select id="repo"></select></label>
  <label>Zeitraum:
    <select id="range">
      <option value="14">Letzte 14 Tage</option>
      <option value="30">Letzte 30 Tage</option>
      <option value="90">Letzte 90 Tage</option>
      <option value="365">Letzte 365 Tage</option>
      <option value="all">Gesamter Zeitraum</option>
    </select>
  </label>
  <button id="fetchBtn" type="button" disabled>Jetzt abrufen</button>
  <span id="fetchMsg"></span>
</header>
<main>
  <section class="charts">
    <div class="chart" id="chClones"></div>
    <div class="chart" id="chCloners"></div>
    <div class="chart" id="chViews"></div>
    <div class="chart" id="chVisitors"></div>
  </section>
  <section class="tables">
    <div class="box"><h2 id="refTitle">Top-Referrer</h2><table id="refTable"></table></div>
    <div class="box"><h2 id="pathTitle">Beliebte Pfade</h2><table id="pathTable"></table></div>
  </section>
</main>
<footer id="status">Lade Daten …</footer>
<script>
"use strict";
const SVGNS = "http://www.w3.org/2000/svg";
const C = { grid: "#21262d", text: "#e6edf3", muted: "#8b949e", accent: "#2ea043" };
const nf = new Intl.NumberFormat("de-DE");
const fmt = n => nf.format(n);
let data = null;
let lastSeries = null;

const el = id => document.getElementById(id);

function keyToDate(key) { const [y, m, d] = key.split("-").map(Number); return Date.UTC(y, m - 1, d); }
function dateToKey(ms) { return new Date(ms).toISOString().slice(0, 10); }
function localDate(iso) {
  const d = new Date(iso);
  return `${String(d.getDate()).padStart(2, "0")}.${String(d.getMonth() + 1).padStart(2, "0")}.${d.getFullYear()}`;
}
const DAY = 86400000;

function repoList() {
  const repos = data && data.Data && data.Data.Repos ? data.Data.Repos : {};
  return Object.values(repos).filter(r => r);
}

function fillRepoSelect() {
  const sel = el("repo");
  const previous = sel.value;
  const repos = repoList().sort((a, b) => a.Name.localeCompare(b.Name, undefined, { sensitivity: "base" }));
  const listed = data.Data.LastCompleteRepoListUtc ? Date.parse(data.Data.LastCompleteRepoListUtc) : null;
  sel.textContent = "";
  const all = document.createElement("option");
  all.value = "";
  all.textContent = `Gesamt (alle ${repos.length} Repos)`;
  sel.appendChild(all);
  for (const r of repos) {
    const tags = [];
    if (r.IsPrivate) tags.push("privat");
    if (r.IsFork) tags.push("Fork");
    if (r.IsArchived) tags.push("archiviert");
    if (listed !== null && Date.parse(r.LastSeenUtc) < listed) tags.push("nicht mehr gefunden");
    const o = document.createElement("option");
    o.value = r.Name;
    o.textContent = tags.length ? `${r.Name}  (${tags.join(", ")})` : r.Name;
    sel.appendChild(o);
  }
  sel.value = repos.some(r => r.Name === previous) ? previous : "";
}

function selectedRepos() {
  const name = el("repo").value;
  const all = repoList();
  return name ? all.filter(r => r.Name === name) : all;
}

function buildSeries(repos, prop, field, from, to) {
  const sums = new Map();
  for (const r of repos) {
    const days = r[prop] || {};
    for (const k of Object.keys(days)) sums.set(k, (sums.get(k) || 0) + (days[k][field] || 0));
  }
  const list = [];
  for (let t = from; t <= to; t += DAY) list.push({ date: t, value: sums.get(dateToKey(t)) || 0 });
  return list;
}

function render() {
  if (!data) return;
  const name = el("repo").value;
  const rangeVal = el("range").value;
  const days = rangeVal === "all" ? null : Number(rangeVal);
  const repos = selectedRepos();

  const now = new Date();
  const to = Date.UTC(now.getUTCFullYear(), now.getUTCMonth(), now.getUTCDate());
  let from;
  if (days !== null) {
    from = to - (days - 1) * DAY;
  } else {
    const keys = repos.flatMap(r => Object.keys(r.Clones || {}).concat(Object.keys(r.Views || {})));
    from = keys.length === 0 ? to - 13 * DAY : keyToDate(keys.sort()[0]);
    if (from > to) from = to;
  }

  const rangeText = days !== null ? `letzte ${days} Tage` : "gesamter Zeitraum";
  const single = repos.length === 1 && name ? repos[0] : null;
  const useGitHub = single !== null && days === 14;
  const sum = s => s.reduce((a, p) => a + p.value, 0);
  const uniqueSub = (totals, series, label) => totals
    ? `${fmt(totals.Uniques)} ${label} (laut GitHub, Stand ${localDate(totals.FetchedUtc)})`
    : `${fmt(sum(series))} (Summe der täglichen Unique-Werte)`;

  const clones = buildSeries(repos, "Clones", "Count", from, to);
  const cloners = buildSeries(repos, "Clones", "Uniques", from, to);
  const views = buildSeries(repos, "Views", "Count", from, to);
  const visitors = buildSeries(repos, "Views", "Uniques", from, to);

  lastSeries = [
    ["chClones", `Clones – ${rangeText}`, `${fmt(sum(clones))} Clones`, "Clones", clones],
    ["chCloners", `Unique cloners – ${rangeText}`,
      uniqueSub(useGitHub ? single.LastClones14 : null, cloners, "Unique cloners"), "Cloners", cloners],
    ["chViews", `Views – ${rangeText}`, `${fmt(sum(views))} Views`, "Views", views],
    ["chVisitors", `Unique visitors – ${rangeText}`,
      uniqueSub(useGitHub ? single.LastViews14 : null, visitors, "Unique visitors"), "Visitors", visitors]
  ];
  drawCharts();
  // Referrer/Pfade: 14-Tage-Stände von GitHub überlappungsfrei addiert
  fillReferrers(repos, days, to, rangeText);
  fillPaths(repos, days, to, rangeText);
}

function drawCharts() {
  if (!lastSeries) return;
  for (const [id, title, sub, yLabel, points] of lastSeries) drawChart(el(id), title, sub, yLabel, points);
}

function niceScale(max) {
  if (max <= 0) return [1, 1];
  const raw = max / 4;
  const exp = Math.pow(10, Math.floor(Math.log10(raw)));
  const f = raw / exp;
  const nfac = f <= 1 ? 1 : f <= 2 ? 2 : f <= 5 ? 5 : 10;
  const step = Math.max(1, Math.round(nfac * exp));
  return [Math.ceil(max / step) * step, step];
}

const measureCtx = document.createElement("canvas").getContext("2d");
function textWidth(s, size, bold) {
  measureCtx.font = `${bold ? "bold " : ""}${size}px "Segoe UI", system-ui, sans-serif`;
  return measureCtx.measureText(s).width;
}

function svgEl(tag, attrs, text) {
  const e = document.createElementNS(SVGNS, tag);
  for (const k in attrs) e.setAttribute(k, attrs[k]);
  if (text !== undefined) e.textContent = text;
  return e;
}

function drawChart(box, title, sub, yLabel, points) {
  box.textContent = "";
  const h2 = document.createElement("h2"); h2.textContent = title; box.appendChild(h2);
  const p = document.createElement("p"); p.className = "sub"; p.textContent = sub; box.appendChild(p);

  const W = Math.max(200, box.clientWidth - 24);
  const H = 260;
  const svg = svgEl("svg", { viewBox: `0 0 ${W} ${H}`, preserveAspectRatio: "none" });
  box.appendChild(svg);

  const n = points.length;
  const max = n === 0 ? 0 : Math.max(...points.map(q => q.value));
  const [axisMax, step] = niceScale(max);
  let yLabelWidth = 0;
  for (let v = 0; v <= axisMax; v += step) yLabelWidth = Math.max(yLabelWidth, textWidth(fmt(v), 11));

  const top = 16, bottom = H - 26, left = 24 + yLabelWidth + 6, right = W - 20;
  if (right - left < 40 || bottom - top < 30) return;

  svg.appendChild(svgEl("text", { x: 10, y: (top + bottom) / 2, fill: C.muted, "font-size": 11,
    "text-anchor": "middle", transform: `rotate(-90 10 ${(top + bottom) / 2})` }, yLabel));

  const Y = v => bottom - v / axisMax * (bottom - top);
  for (let v = 0; v <= axisMax; v += step) {
    const y = Y(v);
    svg.appendChild(svgEl("line", { x1: left, y1: y, x2: right, y2: y, stroke: C.grid }));
    svg.appendChild(svgEl("text", { x: left - 6, y: y + 4, fill: C.muted, "font-size": 11, "text-anchor": "end" }, fmt(v)));
  }

  if (n === 0) {
    svg.appendChild(svgEl("text", { x: (left + right) / 2, y: (top + bottom) / 2, fill: C.muted,
      "font-size": 12, "text-anchor": "middle" }, "Keine Daten"));
    return;
  }

  const X = i => n === 1 ? (left + right) / 2 : left + i * (right - left) / (n - 1);
  const longSpan = (points[n - 1].date - points[0].date) / DAY > 365;
  const label = t => { const k = dateToKey(t); return longSpan ? `${k.slice(8, 10)}.${k.slice(5, 7)}.${k.slice(2, 4)}` : `${k.slice(8, 10)}.${k.slice(5, 7)}.`; };
  const labelW = textWidth(longSpan ? "28.12.00" : "28.12.", 11) + 10;
  const spacing = n > 1 ? (right - left) / (n - 1) : right - left;
  const every = Math.max(1, Math.ceil(labelW / Math.max(1, spacing)));
  for (let i = 0; i < n; i += every) {
    const x = X(i);
    svg.appendChild(svgEl("line", { x1: x, y1: top, x2: x, y2: bottom, stroke: C.grid }));
    svg.appendChild(svgEl("text", { x: x, y: bottom + 16, fill: C.muted, "font-size": 11, "text-anchor": "middle" }, label(points[i].date)));
  }

  const pts = points.map((q, i) => [X(i), Y(q.value)]);
  if (n >= 2) {
    svg.appendChild(svgEl("polyline", { points: pts.map(q => q.join(",")).join(" "), fill: "none",
      stroke: C.accent, "stroke-width": 2, "stroke-linejoin": "round" }));
  }
  if (n <= 60) {
    pts.forEach((q, i) => {
      const c = svgEl("circle", { cx: q[0], cy: q[1], r: 2.5, fill: C.accent });
      c.appendChild(svgEl("title", {}, `${label(points[i].date)}: ${fmt(points[i].value)}`));
      svg.appendChild(c);
    });
  }
  if (n <= 31 && spacing >= 14) {
    pts.forEach((q, i) => svg.appendChild(svgEl("text", { x: q[0], y: q[1] - 6, fill: C.text,
      "font-size": 10, "font-weight": "bold", "text-anchor": "middle" }, fmt(points[i].value))));
  }
}

// Wie SnapshotBlocks.Select in Models.cs: Stände im Abstand von 14 Tagen (überlappungsfrei),
// neuester zuerst; days === null: gesamter Zeitraum, sonst days / 14 Blöcke (mindestens 1).
const BLOCK = 14;
function selectBlocks(dict, days, today) {
  const dates = Object.keys(dict || {})
    .filter(k => /^\d{4}-\d{2}-\d{2}$/.test(k) && Array.isArray(dict[k]))
    .map(k => ({ date: keyToDate(k), list: dict[k] }))
    .filter(x => !isNaN(x.date) && x.date <= today)
    .sort((a, b) => b.date - a.date);
  const result = [];
  if (dates.length === 0) return result;
  const newest = dates[0].date, oldest = dates[dates.length - 1].date;
  const blocks = days === null ? Infinity : Math.max(1, Math.floor(days / BLOCK));
  let lastUsed = null;
  for (let k = 0; k < blocks; k++) {
    const slotEnd = newest - BLOCK * k * DAY;
    if (slotEnd < oldest) break;
    const slotStart = slotEnd - (BLOCK - 1) * DAY;
    let limit = slotEnd;
    if (lastUsed !== null && lastUsed - BLOCK * DAY < limit) limit = lastUsed - BLOCK * DAY;
    const x = dates.find(d => d.date <= limit);
    if (x && x.date >= slotStart) { result.push(x); lastUsed = x.date; }
  }
  return result;
}

function utcGerman(ms) {
  const d = new Date(ms);
  return `${String(d.getUTCDate()).padStart(2, "0")}.${String(d.getUTCMonth() + 1).padStart(2, "0")}.${d.getUTCFullYear()}`;
}
function coveredText(first, last) {
  return `gezählt ${utcGerman(first - (BLOCK - 1) * DAY)} – ${utcGerman(last)}`;
}

// Sammelt alle Referrer und addiert ihre Zahlen aus den gewählten 14-Tage-Ständen
function fillReferrers(repos, days, today, rangeText) {
  const agg = new Map();
  let first = null, last = null;
  for (const r of repos) {
    for (const b of selectBlocks(r.ReferrerSnapshots, days, today)) {
      if (first === null || b.date < first) first = b.date;
      if (last === null || b.date > last) last = b.date;
      for (const e of b.list) {
        if (!e || typeof e.Referrer !== "string") continue;
        const k = e.Referrer.toLowerCase();
        const cur = agg.get(k) || { name: e.Referrer, count: 0, uniques: 0 };
        cur.count += e.Count || 0; cur.uniques += e.Uniques || 0;
        agg.set(k, cur);
      }
    }
  }
  const rows = [...agg.values()].sort((a, b) => b.count - a.count || b.uniques - a.uniques)
    .map(x => [x.name, x.count, x.uniques]);
  el("refTitle").textContent = rows.length === 0 ? `Top-Referrer – ${rangeText}: keine Daten`
    : `Top-Referrer – ${rangeText} (${coveredText(first, last)})`;
  fillTable(el("refTable"), [["Referrer", false], ["Views", true], ["Unique", true]], rows);
}

function fillPaths(repos, days, today, rangeText) {
  const list = [];
  let first = null, last = null;
  for (const r of repos) {
    const agg = new Map(); // Pfad -> Summe; Titel aus dem neuesten Stand
    for (const b of selectBlocks(r.PathSnapshots, days, today)) {
      if (first === null || b.date < first) first = b.date;
      if (last === null || b.date > last) last = b.date;
      for (const p of b.list) {
        if (!p || typeof p.Path !== "string") continue;
        let cur = agg.get(p.Path);
        if (!cur) { cur = { Path: p.Path, Title: p.Title, Count: 0, Uniques: 0 }; agg.set(p.Path, cur); }
        cur.Count += p.Count || 0; cur.Uniques += p.Uniques || 0;
      }
    }
    list.push(...agg.values());
  }
  const rows = list.sort((a, b) => b.Count - a.Count || b.Uniques - a.Uniques)
    .map(p => [p.Path, p.Title, p.Count, p.Uniques]);
  el("pathTitle").textContent = rows.length === 0 ? `Beliebte Pfade – ${rangeText}: keine Daten`
    : `Beliebte Pfade – ${rangeText} (${coveredText(first, last)})`;
  fillTable(el("pathTable"), [["Pfad", false], ["Titel", false], ["Views", true], ["Unique", true]], rows);
}

function fillTable(table, columns, rows) {
  let sortCol = -1, asc = false;
  function draw() {
    table.textContent = "";
    const thead = table.createTHead().insertRow();
    columns.forEach(([name, numeric], i) => {
      const th = document.createElement("th");
      th.textContent = name + (i === sortCol ? (asc ? " ▲" : " ▼") : "");
      if (numeric) th.className = "num";
      th.addEventListener("click", () => {
        if (sortCol === i) asc = !asc; else { sortCol = i; asc = !numeric; }
        rows.sort((a, b) => {
          const r = numeric ? a[i] - b[i] : String(a[i]).localeCompare(String(b[i]), "de", { sensitivity: "base" });
          return asc ? r : -r;
        });
        draw();
      });
      thead.appendChild(th);
    });
    const tbody = table.createTBody();
    if (rows.length === 0) {
      const td = tbody.insertRow().insertCell();
      td.colSpan = columns.length; td.className = "empty"; td.textContent = "Keine Daten";
      return;
    }
    for (const row of rows) {
      const tr = tbody.insertRow();
      row.forEach((v, i) => {
        const td = tr.insertCell();
        if (columns[i][1]) { td.className = "num"; td.textContent = fmt(v); } else td.textContent = v;
      });
    }
  }
  draw();
}

function showStatus() {
  const s = data.Status || {};
  const f = el("status");
  let text = s.SwitchingAccount
    ? "Konto wird gewechselt …"
    : s.IsFetching
    ? `Abruf läuft: ${s.Progress || ""}`
    : `Repos: ${repoList().length}   ·   Letzter erfolgreicher Abruf: ${s.LastSuccess}   ·   ` +
      `Nächster Abruf: ${s.NextFetch}   ·   Rate-Limit: ${s.RateLimit}`;
  const errors = s.ErrorCount || 0;
  if (!s.IsFetching && errors > 0) text += `   ·   ${errors} Fehler (Details per Rechtsklick auf das Tray-Symbol)`;
  text += `   ·   Seite aktualisiert: ${new Date().toLocaleTimeString("de-DE")}`;
  f.textContent = text;
  f.className = !s.IsFetching && errors > 0 ? "error" : "";
}

async function load() {
  try {
    const resp = await fetch("api/data", { cache: "no-store" });
    if (!resp.ok) throw new Error(`HTTP ${resp.status}`);
    data = await resp.json();
    const owner = data.Status && data.Status.Owner ? data.Status.Owner : "";
    el("title").textContent = owner ? `GitHub Traffic – ${owner}` : "GitHub Traffic";
    document.title = el("title").textContent;
    fillRepoSelect();
    render();
    showStatus();
    updateFetchButton();
  } catch (e) {
    data = null;
    updateFetchButton();
    const f = el("status");
    f.textContent = `Keine Verbindung zu GitHub Traffic Tray (${e.message}). Neuer Versuch in 60 Sekunden.`;
    f.className = "error";
  }
  scheduleLoad();
}

// Während eines Abrufs alle 3 Sekunden aktualisieren, sonst jede Minute
let loadTimer = null;
function scheduleLoad() {
  clearTimeout(loadTimer);
  const s = data && data.Status ? data.Status : {};
  loadTimer = setTimeout(load, s.IsFetching || s.SwitchingAccount ? 3000 : 60000);
}

function updateFetchButton() {
  const btn = el("fetchBtn");
  const s = data && data.Status ? data.Status : null;
  if (!s) { btn.disabled = true; btn.textContent = "Jetzt abrufen"; return; }
  // Erfolgsmeldung nach Ende des Abrufs ausblenden (Fehlermeldungen bleiben stehen)
  const msg = el("fetchMsg");
  if (!s.IsFetching && msg.className === "" && msg.textContent === "Abruf gestartet.") msg.textContent = "";
  const until = s.FetchBlockedUntilUtc ? Date.parse(s.FetchBlockedUntilUtc) : 0;
  if (s.IsFetching) { btn.disabled = true; btn.textContent = "Abruf läuft …"; }
  else if (s.SwitchingAccount) { btn.disabled = true; btn.textContent = "Konto wird gewechselt …"; }
  else if (until > Date.now()) {
    btn.disabled = true;
    btn.textContent = `Gesperrt bis ${new Date(until).toLocaleTimeString("de-DE")}`;
  }
  else { btn.disabled = false; btn.textContent = "Jetzt abrufen"; }
}

async function startFetch() {
  const btn = el("fetchBtn"), msg = el("fetchMsg");
  btn.disabled = true;
  msg.className = "";
  msg.textContent = "Starte Abruf …";
  try {
    const resp = await fetch("api/fetch", { method: "POST", cache: "no-store", headers: { "X-GitHubTrafficTray": "1" } });
    let text = `HTTP ${resp.status}`;
    try { const j = await resp.json(); if (j && j.Message) text = j.Message; } catch (_) { }
    msg.textContent = text;
    msg.className = resp.status === 202 ? "" : "error";
  } catch (e) {
    msg.textContent = `Keine Verbindung zu GitHub Traffic Tray (${e.message}).`;
    msg.className = "error";
  }
  await load();
}

el("repo").addEventListener("change", render);
el("range").addEventListener("change", render);
el("fetchBtn").addEventListener("click", startFetch);
setInterval(updateFetchButton, 1000);
let resizeTimer = null;
window.addEventListener("resize", () => { clearTimeout(resizeTimer); resizeTimer = setTimeout(drawCharts, 150); });
load();
</script>
</body>
</html>
""");
}
