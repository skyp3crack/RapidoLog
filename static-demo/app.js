import * as E from './engine.js';

const $ = (s) => document.querySelector(s);
const el = (tag, props = {}, ...kids) => {
  const n = Object.assign(document.createElement(tag), props);
  kids.flat().forEach((k) => n.append(k?.nodeType ? k : document.createTextNode(k ?? '')));
  return n;
};

// ─── Server console ────────────────────────────────────────────────────────────
const logEl = $('#log');
const trace = (src, msg, kind = 'info') => {
  const t = new Date().toLocaleTimeString([], { hour12: false });
  const line = el('div', {}, el('span', { className: 't' }, `${t} `), el('span', { className: 'src' }, `[${src}] `), el('span', { className: kind }, msg));
  logEl.append(line);
  logEl.scrollTop = logEl.scrollHeight;
};
$('#clear-log').onclick = () => (logEl.textContent = '');

// ─── Guide checklist (persisted) ───────────────────────────────────────────────
const STEPS = [
  ['create', 'Create a shipment', 'Click a sample address, then “Create shipment”. Watch the AI clean it up and the Polly retries in the console.'],
  ['success', 'Pay it: send SUCCESS', 'Pick the new shipment in step 2 and press “Send SUCCESS” — it becomes ReadyForDispatch.'],
  ['live', 'See the live push', 'Keep “Live” ticked on a shipment: the SignalR panel shows the update instantly.'],
  ['failed', 'Fail one: send FAILED', 'Pick a PendingPayment shipment and press “Send FAILED” — the saga cancels it.'],
  ['repeat', 'Repeat a webhook', 'Send the same webhook again: idempotency check, no state change.'],
  ['burst', 'Trip the rate limiter', 'Press “Burst test” — calls 11–12 queue, 13–14 get 429.'],
];
const PROG_KEY = 'rapidolog-demo-progress';
let progress = (() => { try { return JSON.parse(localStorage.getItem(PROG_KEY)) || {}; } catch { return {}; } })();
const mark = (k) => { if (progress[k]) return; progress[k] = true; try { localStorage.setItem(PROG_KEY, JSON.stringify(progress)); } catch {} renderSteps(); };
function renderSteps() {
  const ol = $('#steps'); ol.textContent = '';
  STEPS.forEach(([k, title, text]) => ol.append(el('li', { className: progress[k] ? 'done' : '' }, el('span', { className: 'tick' }, '✓'), el('div', {}, el('b', {}, title), el('div', { className: 'muted small' }, text)))));
  $('#guide-progress').textContent = `${STEPS.filter(([k]) => progress[k]).length} / ${STEPS.length} done`;
}

// ─── Rate limiter gate (shared by both endpoints, like the real "FixedPolicy") ──
async function gate(label) {
  const r = await E.limiter.acquire();
  if (r === 'rejected') { trace('RateLimiter', `${label} → 429 Too Many Requests (window full, queue full)`, 'err'); return false; }
  if (r === 'queued') trace('RateLimiter', `${label} was queued and released in the next window`, 'warn');
  return r !== 'reset';
}
const renderGauge = (s = E.limiter.state()) => {
  $('#gauge-fill').style.width = `${(s.used / s.permits) * 100}%`;
  $('#gauge-text').textContent = `${s.used}/${s.permits} permits used · ${s.queued}/${s.queueLimit} queued · ` + (s.resetsInMs ? `window resets in ${Math.ceil(s.resetsInMs / 1000)}s` : 'window idle');
};
E.limiter.subscribe(renderGauge);
setInterval(renderGauge, 500);
renderGauge();

// ─── SignalR (in-browser) ──────────────────────────────────────────────────────
const live = (event, p) => {
  const ul = $('#events'); if (ul.firstChild?.classList?.contains('muted')) ul.textContent = '';
  const ship = E.getDb().shipments.find((s) => E.getDb().transactions.some((t) => t.payNetReference === p.reference && t.shipmentId === s.id));
  ul.prepend(el('li', { className: 'new' }, el('b', {}, event), ' · ', ship ? ship.trackingNumber : p.reference, el('br'), el('span', { className: 'muted' }, `status: ${p.status} → shipment is now `), el('span', { className: `badge s-${ship?.status}` }, ship?.status ?? '?'), el('div', { className: 'ref' }, `${p.reference} · ${p.timestamp}`)));
  mark('live');
};
const conn = E.hub.connect(live);
$('#conn').textContent = `SignalR · connected (${conn.connectionId})`; $('#conn').classList.add('on');
trace('SignalR', `[SignalR] Client connected: ${conn.connectionId}`, 'ok');
const tracked = new Set();
const setTrack = (ref, on) => { if (on) { E.hub.trackShipment(ref, live); tracked.add(ref); trace('SignalR', `Client ${conn.connectionId} now tracking shipment: ${ref}`, 'info'); } else { E.hub.untrack(ref, live); tracked.delete(ref); } };

// ─── Shipment table / webhook picker ───────────────────────────────────────────
let selectedRef = null;
function renderTable(flashRef) {
  const d = E.getDb(); const body = $('#ship-table tbody'); body.textContent = '';
  d.transactions.forEach((tx) => {
    const s = d.shipments.find((x) => x.id === tx.shipmentId); if (!s) return;
    const cb = el('input', { type: 'checkbox', checked: tracked.has(tx.payNetReference), ariaLabel: `Track ${s.trackingNumber} live`, style: 'width:auto;margin:0' });
    cb.onclick = (e) => { e.stopPropagation(); setTrack(tx.payNetReference, cb.checked); };
    const tr = el('tr', { className: `${selectedRef === tx.payNetReference ? 'sel' : ''} ${flashRef === tx.payNetReference ? 'flash' : ''}` },
      el('td', {}, el('b', {}, s.trackingNumber)),
      el('td', {}, `${s.origin} →`, el('div', { className: 'dest' }, s.destination)),
      el('td', {}, el('span', { className: `badge s-${s.status}` }, s.status)),
      el('td', {}, el('span', { className: `badge p-${tx.status}` }, tx.status), el('div', { className: 'dest' }, `RM ${tx.amount.toFixed(2)}`)),
      el('td', {}, el('span', { className: 'ref' }, tx.payNetReference)),
      el('td', {}, cb));
    tr.onclick = () => { selectedRef = tx.payNetReference; $('#ref-input').value = ''; renderTable(); renderPicker(); };
    body.append(tr);
  });
}
function renderPicker() {
  const d = E.getDb(); const sel = $('#ref-select'); sel.textContent = '';
  d.transactions.forEach((tx) => { const s = d.shipments.find((x) => x.id === tx.shipmentId); sel.append(el('option', { value: tx.payNetReference, selected: tx.payNetReference === selectedRef }, `${s?.trackingNumber} · ${s?.status} · …${tx.payNetReference.slice(-8)}`)); });
  if (selectedRef) sel.value = selectedRef; else selectedRef = sel.value;
}
$('#ref-select').onchange = (e) => { selectedRef = e.target.value; $('#ref-input').value = ''; renderTable(); };

// ─── Create shipment ───────────────────────────────────────────────────────────
const SAMPLES = [
  ['README example', 'hantar ke blok A-12-3 kondominium seri maya, jln pjs 10/32, 46150 petaling jaya selangor'],
  ['Slang + KL', 'tolong hantar dekat no 12 jalan ampang 50450 kl bro tq'],
  ['Johor Bahru', 'Lot 5, taman molek, 81100 johor bahru, johor'],
  ['Office tower', 'send to unit 3A-5 menara hap seng, jalan sultan ismail, 50250 kuala lumpur pls'],
];
const sampleBox = $('#samples');
SAMPLES.forEach(([label, text]) => sampleBox.append(el('button', { type: 'button', className: 'chip', onclick: () => { $('#destination').value = text; } }, label)));
$('#destination').value = SAMPLES[0][1];

const STAGES = ['API', 'Rate limiter', 'MediatR', 'AI extraction', 'PayNet (Polly)', 'EF Core save'];
$('#create-form').onsubmit = async (ev) => {
  ev.preventDefault();
  const btn = $('#create-btn'); btn.disabled = true; btn.textContent = 'Creating…';
  const pipe = $('#pipeline'); const res = $('#create-result'); res.hidden = true;
  const stages = STAGES.map((s) => el('span', { className: 'stage' }, s)); pipe.textContent = ''; pipe.append(...stages);
  const run = (i, cls) => { stages[i].className = `stage ${cls}`; };
  try {
    run(0, 'done'); trace('API', 'POST /api/shipments', 'info');
    run(1, 'run');
    if (!(await gate('POST /api/shipments'))) { run(1, 'retry'); res.className = 'result err'; res.hidden = false; res.replaceChildren(el('h3', {}, '429 Too Many Requests'), 'The fixed-window limiter rejected this call. Wait for the window to reset (see the rate limiter card).'); return; }
    run(1, 'done'); run(2, 'done');
    let phase = 3; run(3, 'run');
    const out = await E.createShipment({ origin: $('#origin').value.trim(), destination: $('#destination').value.trim(), tenantId: $('#tenant').value.trim() }, (src, msg, kind) => {
      trace(src, msg, kind);
      if (src === 'AI Service' && kind === 'ok') { run(3, 'done'); phase = 4; run(4, 'run'); }
      if (src === 'PayNet' && kind === 'warn') run(4, 'retry');
      if (src === 'PayNet' && kind === 'ok') { run(4, 'done'); run(5, 'run'); }
      if (src === 'EF Core') run(5, 'done');
    });
    const a = out.address;
    res.className = 'result good'; res.hidden = false;
    res.replaceChildren(
      el('h3', {}, '200 OK — shipment created, pending payment'),
      el('dl', { className: 'diff' }, el('dt', {}, 'Tracking'), el('dd', {}, out.shipment.trackingNumber), el('dt', {}, 'Raw input'), el('dd', {}, $('#destination').value), el('dt', {}, 'AI output'), el('dd', {}, `street: ${a.street} · postcode: ${a.postcode} · city: ${a.city} · state: ${a.state}`), el('dt', {}, 'Stored as'), el('dd', {}, out.shipment.destination)),
      el('pre', {}, JSON.stringify(out.body, null, 2)));
    selectedRef = out.transaction.payNetReference;
    setTrack(selectedRef, true);
    renderTable(selectedRef); renderPicker(); mark('create');
  } catch (e) {
    trace('API', `500 ${e.message}`, 'err'); res.className = 'result err'; res.hidden = false; res.textContent = e.message;
  } finally { btn.disabled = false; btn.textContent = 'Create shipment'; }
};

// ─── Webhook ───────────────────────────────────────────────────────────────────
const lastSent = new Set();
async function sendWebhook(status) {
  const ref = ($('#ref-input').value.trim() || $('#ref-select').value);
  const res = $('#webhook-result'); res.hidden = false;
  trace('API', `POST /api/webhooks/paynet  ${JSON.stringify({ payNetReference: ref, status })}`, 'info');
  if (!(await gate('POST /api/webhooks/paynet'))) { res.className = 'result err'; res.replaceChildren(el('h3', {}, '429 Too Many Requests'), 'Rate limit hit — wait for the window to reset.'); return; }
  const r = E.processWebhook({ payNetReference: ref, status }, trace);
  const key = `${ref}|${status}`;
  const repeat = lastSent.has(key); lastSent.add(key);
  res.className = r.ok ? (r.changed ? 'result good' : 'result warn') : 'result err';
  const note = !r.ok ? 'Unknown reference — the handler returns false → 400 Bad Request.'
    : r.changed ? `Saga applied: shipment ${r.from} → ${r.to}.`
    : `Idempotent: shipment was already ${r.to}, nothing changed (the endpoint still answers 200).`;
  res.replaceChildren(el('h3', {}, `${r.status} ${r.ok ? 'OK' : 'Bad Request'}`), note, el('pre', {}, JSON.stringify(r.body, null, 2)));
  if (r.ok && status === 'SUCCESS' && r.changed) mark('success');
  if (r.ok && status === 'FAILED' && r.changed) mark('failed');
  if (r.ok && !r.changed && repeat) mark('repeat');
  renderTable(ref); renderPicker();
}
$('#send-success').onclick = () => sendWebhook('SUCCESS');
$('#send-failed').onclick = () => sendWebhook('FAILED');

// ─── Burst test ────────────────────────────────────────────────────────────────
$('#burst').onclick = async () => {
  const box = $('#burst-result'); box.textContent = '';
  $('#burst').disabled = true;
  const chips = Array.from({ length: 14 }, (_, i) => { const c = el('span', { className: 'b q' }, `#${i + 1} …`); box.append(c); return c; });
  trace('RateLimiter', 'Burst: 14 simultaneous POST /api/webhooks/paynet calls', 'warn');
  chips.forEach(async (c, i) => {
    const r = await E.limiter.acquire();
    if (r === 'rejected') { c.className = 'b x'; c.textContent = `#${i + 1} 429`; mark('burst'); }
    else if (r === 'ok') { c.className = 'b pass'; c.textContent = `#${i + 1} ${E.processWebhook({ payNetReference: `PAYNET-BURST-${i}`, status: 'SUCCESS' }, () => {}).status}`; }
    else if (r === 'queued') { c.className = 'b q'; c.textContent = `#${i + 1} queued → ${E.processWebhook({ payNetReference: `PAYNET-BURST-${i}`, status: 'SUCCESS' }, () => {}).status}`; c.title = 'Waited in the queue until the next window opened'; }
  });
  setTimeout(() => { $('#burst').disabled = false; }, 400);
};
$('#limiter-reset').onclick = () => { E.limiter.reset(); trace('RateLimiter', 'Window reset (demo control)', 'info'); };

$('#reset').onclick = () => { E.resetDb(); try { localStorage.removeItem(PROG_KEY); } catch {} location.reload(); };

// ─── Boot ──────────────────────────────────────────────────────────────────────
E.getDb();
const firstPending = E.getDb().transactions.find((t) => E.getDb().shipments.find((s) => s.id === t.shipmentId)?.status === 'PendingPayment');
selectedRef = firstPending?.payNetReference ?? E.getDb().transactions[0]?.payNetReference;
if (firstPending) setTrack(firstPending.payNetReference, true);
renderSteps(); renderTable(); renderPicker();
trace('API', 'RapidoLog.Api started (demo) — rate limiter, MediatR, SignalR hub /hubs/shipment-tracking ready', 'ok');
