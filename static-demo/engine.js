// Browser re-implementation of the RapidoLog services so the demo behaves like the real stack:
//   Minimal API (rate limiter) -> MediatR commands -> AI address extraction -> PayNet simulator (Polly retry)
//   -> EF Core persistence -> webhook "saga" -> SignalR broadcast.
// Business rules mirror RapidoLog.Application / RapidoLog.Domain / RapidoLog.Infrastructure.

const DB_KEY = 'rapidolog-demo-db-v1';

export const ShipmentStatus = { PendingPayment: 'PendingPayment', Paid: 'Paid', ReadyForDispatch: 'ReadyForDispatch', Dispatched: 'Dispatched', Cancelled: 'Cancelled', Failed: 'Failed' };
export const PaymentStatus = { Pending: 'Pending', Success: 'Success', Failed: 'Failed' };

// ─── Persistence (stand-in for SQL Server + EF Core) ───────────────────────────
const safe = (fn, fb = null) => { try { return fn(); } catch { return fb; } };
const uuid = () => (crypto.randomUUID ? crypto.randomUUID() : 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, (c) => { const r = (Math.random() * 16) | 0; return (c === 'x' ? r : (r & 3) | 8).toString(16); }));
const ticks = () => (BigInt(Date.now()) * 10000n + 621355968000000000n).toString(); // .NET DateTime.UtcNow.Ticks

function seed() {
  const tenant = 'd3b07384-d9a0-4e9a-8f1a-1b0c5e8b9a7f';
  const mk = (tn, origin, dest, status, pay, ref, minsAgo) => {
    const id = uuid();
    return {
      shipment: { id, trackingNumber: tn, origin, destination: dest, tenantId: tenant, status, createdAt: Date.now() - minsAgo * 60000 },
      tx: { id: uuid(), shipmentId: id, amount: 15.0, payNetReference: ref, status: pay },
    };
  };
  const rows = [
    mk('MY-7F3A91BC', 'Kuala Lumpur', 'Jalan Ampang, 50450, Kuala Lumpur, Kuala Lumpur', ShipmentStatus.ReadyForDispatch, PaymentStatus.Success, `PAYNET-${(BigInt(Date.now() - 86400000) * 10000n + 621355968000000000n)}`, 1440),
    mk('MY-2C40D8E1', 'Penang', 'Lorong Bukit Jambul 5, 11900, Bayan Lepas, Pulau Pinang', ShipmentStatus.Cancelled, PaymentStatus.Failed, `PAYNET-${(BigInt(Date.now() - 7200000) * 10000n + 621355968000000000n)}`, 120),
    mk('MY-B90E5A27', 'Johor Bahru', 'Jalan Kenanga 3, 81200, Johor Bahru, Johor', ShipmentStatus.PendingPayment, PaymentStatus.Pending, `PAYNET-${(BigInt(Date.now() - 600000) * 10000n + 621355968000000000n)}`, 10),
  ];
  return { shipments: rows.map((r) => r.shipment), transactions: rows.map((r) => r.tx), payNetCounter: 0 };
}

let db;
export const getDb = () => {
  if (db) return db;
  db = safe(() => JSON.parse(localStorage.getItem(DB_KEY)));
  if (!db?.shipments) { db = seed(); save(); }
  return db;
};
const save = () => safe(() => localStorage.setItem(DB_KEY, JSON.stringify(db)));
export const resetDb = () => { db = undefined; safe(() => localStorage.removeItem(DB_KEY)); getDb(); };

// ─── AI address extraction (stand-in for FastAPI + Gemini 2.5 Flash) ──────────
const STATES = [
  ['Kuala Lumpur', ['kuala lumpur', 'wp kl', 'w.p. kuala lumpur', 'wilayah persekutuan kuala lumpur', 'kl']],
  ['Selangor', ['selangor', 'sel', 'slgr']],
  ['Johor', ['johor', 'jhr']],
  ['Pulau Pinang', ['pulau pinang', 'penang', 'pg']],
  ['Perak', ['perak']], ['Pahang', ['pahang']], ['Kedah', ['kedah']], ['Kelantan', ['kelantan']],
  ['Terengganu', ['terengganu']], ['Melaka', ['melaka', 'malacca']], ['Negeri Sembilan', ['negeri sembilan', 'n9', 'n. sembilan']],
  ['Perlis', ['perlis']], ['Sabah', ['sabah']], ['Sarawak', ['sarawak']],
  ['Putrajaya', ['putrajaya']], ['Labuan', ['labuan']],
];
const POSTCODE_CITY = {
  '46150': ['Petaling Jaya', 'Selangor'], '47810': ['Petaling Jaya', 'Selangor'], '50450': ['Kuala Lumpur', 'Kuala Lumpur'],
  '50088': ['Kuala Lumpur', 'Kuala Lumpur'], '40000': ['Shah Alam', 'Selangor'], '43000': ['Kajang', 'Selangor'],
  '81300': ['Skudai', 'Johor'], '80000': ['Johor Bahru', 'Johor'], '81200': ['Johor Bahru', 'Johor'], '10050': ['George Town', 'Pulau Pinang'],
  '11900': ['Bayan Lepas', 'Pulau Pinang'], '30000': ['Ipoh', 'Perak'], '88000': ['Kota Kinabalu', 'Sabah'], '93000': ['Kuching', 'Sarawak'],
  '62000': ['Putrajaya', 'Putrajaya'], '75000': ['Melaka', 'Melaka'], '63000': ['Cyberjaya', 'Selangor'], '47500': ['Subang Jaya', 'Selangor'],
};
const FILLER = [
  'hantar ke', 'hantarkan ke', 'tolong hantar ke', 'tolong hantar', 'tolong', 'dekat', 'kat', 'send to', 'deliver to', 'please deliver to',
  'please', 'pls', 'ek', 'bro', 'boss', 'abang', 'kak', 'tq', 'terima kasih', 'thanks', 'thank you', 'boleh', 'ya', 'je', 'lah', 'la',
  'alamat', 'address', 'ke', 'di',
];
const SHORT = { jln: 'Jalan', lrg: 'Lorong', tmn: 'Taman', bdr: 'Bandar', kg: 'Kampung', bt: 'Batu', blk: 'Blok', apt: 'Apartment' };
const UPPER = new Set(['pjs', 'ss', 'usj', 'bsd', 'pj', 'kl', 'ua', 'kb', 'mrt', 'lrt', 'a', 'b', 'c', 'd']);

const titleCase = (s) =>
  s.split(/\s+/).filter(Boolean).map((w) => {
    const bare = w.toLowerCase().replace(/[.,]/g, '');
    if (SHORT[bare]) return SHORT[bare];
    if (/^[a-z]?-?\d/i.test(w) || /\d/.test(w)) return w.toUpperCase().replace(/^([A-Z])-/, '$1-');
    if (UPPER.has(bare) && bare.length <= 3) return bare.toUpperCase();
    return w.charAt(0).toUpperCase() + w.slice(1).toLowerCase();
  }).join(' ');

const STREETISH = /\b(jalan|jln|lorong|lrg|taman|tmn|menara|blok|block|level|unit|lot|no|wisma|kampung|kg|persiaran|lebuh|apartment|apt|kondominium|condo|residensi)\b/i;
const PREFIX_CITY = { '10': 'George Town', '11': 'Bayan Lepas', '30': 'Ipoh', '40': 'Shah Alam', '41': 'Klang', '42': 'Klang', '43': 'Kajang', '46': 'Petaling Jaya', '47': 'Petaling Jaya', '50': 'Kuala Lumpur', '51': 'Kuala Lumpur', '52': 'Kuala Lumpur', '53': 'Kuala Lumpur', '54': 'Kuala Lumpur', '55': 'Kuala Lumpur', '56': 'Kuala Lumpur', '57': 'Kuala Lumpur', '58': 'Kuala Lumpur', '59': 'Kuala Lumpur', '60': 'Kuala Lumpur', '62': 'Putrajaya', '75': 'Melaka', '80': 'Johor Bahru', '81': 'Johor Bahru', '88': 'Kota Kinabalu', '93': 'Kuching' };
const esc = (a) => a.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
const cut = (str, [from, to]) => `${str.slice(0, from)} ${str.slice(to)}`;

export function extractAddress(raw) {
  let text = ` ${String(raw).replace(/[\n\r]+/g, ' ')} `;
  const spans = [];
  // 1) postcode
  const pc = text.match(/\b(\d{5})\b/);
  const postcode = pc ? pc[1] : '00000';
  if (pc) spans.push([pc.index, pc.index + 5]);
  // 2) state: the match that ends last (longest alias wins ties, so "wp kl" beats "kl")
  const lower = text.toLowerCase();
  let best = null;
  for (const [name, aliases] of STATES) {
    for (const a of aliases) {
      const re = new RegExp(`(^|[\\s,])(${esc(a)})(?=$|[\\s,.])`, 'gi');
      let m;
      while ((m = re.exec(lower))) {
        const start = m.index + m[1].length, end = start + a.length;
        if (!best || end > best.end || (end === best.end && a.length > best.len)) best = { name, start, end, len: a.length };
      }
    }
  }
  const hint = POSTCODE_CITY[postcode];
  const state = best ? best.name : hint ? hint[1] : 'Unknown';
  if (best) spans.push([best.start, best.end]);
  // 3) drop postcode/state tokens (right-to-left keeps offsets valid), then conversational filler
  let rest = spans.sort((x, y) => y[0] - x[0]).reduce(cut, text);
  for (const f of [...FILLER].sort((x, y) => y.length - x.length)) rest = rest.replace(new RegExp(`(^|[\\s,])${esc(f)}(?=$|[\\s,.!])`, 'gi'), ' ');
  const tidy = (v) => v.replace(/[!?]+/g, ' ').replace(/\s*,\s*/g, ', ').replace(/(,\s*){2,}/g, ', ').replace(/\s+/g, ' ').trim().replace(/^,\s*|,\s*$/g, '');
  rest = tidy(rest);
  // 4) city: from the postcode when known, else a trailing non-street chunk, else the postcode region
  let city = hint ? hint[0] : null;
  const chunks = rest.split(',').map((c) => c.trim()).filter(Boolean);
  if (city) {
    rest = tidy(rest.replace(new RegExp(`(^|[\\s,])${city.replace(/ /g, '\\s+')}(?=$|[\\s,.])`, 'i'), ' '));
  } else if (chunks.length > 1 && !STREETISH.test(chunks[chunks.length - 1])) {
    city = titleCase(chunks.pop());
    rest = chunks.join(', ');
  } else {
    city = PREFIX_CITY[postcode.slice(0, 2)] || (state !== 'Unknown' ? state : 'Unknown');
  }
  return { street: titleCase(rest) || 'Unknown', city, postcode, state };
}

// ─── PayNet / DuitNow simulator (Polly: 3 retries, 2s → 4s → 8s) ──────────────
// Faithful to PayNetSimulatorService: a static counter makes 2 of every 3 gateway calls time out.
export async function generatePaymentLink(amount, onRetry, sleep = (ms) => new Promise((r) => setTimeout(r, ms))) {
  const d = getDb();
  for (let attempt = 0; attempt <= 3; attempt++) {
    d.payNetCounter += 1;
    save();
    if (d.payNetCounter % 3 === 0) {
      const ref = `PAYNET-${ticks()}`;
      return { referenceId: ref, paymentUrl: `https://sandbox.duitnow.my/checkout?ref=${ref}&amt=${amount.toFixed(2).replace(/\.00$/, '.00')}`, attempts: attempt + 1 };
    }
    if (attempt === 3) throw new Error('PayNet gateway unavailable after 3 retries');
    const wait = Math.pow(2, attempt + 1);
    await onRetry?.({ retry: attempt + 1, waitSeconds: wait, message: 'Network Connection failed on routing switch rails.' });
    await sleep(900);
  }
}

// ─── SignalR hub (in-browser): clients join a group per PayNet reference ───────
const groups = new Map(); // reference -> Set(listener)
const listeners = new Set();
export const hub = {
  connect(listener) { listeners.add(listener); return { connectionId: uuid().slice(0, 8) }; },
  trackShipment(ref, listener) { if (!groups.has(ref)) groups.set(ref, new Set()); groups.get(ref).add(listener); },
  untrack(ref, listener) { groups.get(ref)?.delete(listener); },
  isTracking: (ref, listener) => !!groups.get(ref)?.has(listener),
  broadcast(ref, payload) { (groups.get(ref) || []).forEach((l) => l('ShipmentStatusUpdated', payload)); },
};

// ─── Fixed-window rate limiter (10 permits / 60 s, queue limit 2, oldest first) ─
export const limiter = (() => {
  const PERMITS = 10, WINDOW_MS = 60000, QUEUE = 2;
  let used = 0, windowEnd = 0, timer = null, queue = [];
  const sub = new Set();
  const notify = () => sub.forEach((f) => f(state()));
  const state = () => ({ permits: PERMITS, used, queued: queue.length, resetsInMs: windowEnd ? Math.max(0, windowEnd - Date.now()) : 0, windowMs: WINDOW_MS, queueLimit: QUEUE });
  const replenish = () => {
    used = 0; windowEnd = 0; timer = null;
    while (queue.length && used < PERMITS) { used += 1; queue.shift()(); }
    if (used > 0) { windowEnd = Date.now() + WINDOW_MS; timer = setTimeout(replenish, WINDOW_MS); }
    notify();
  };
  return {
    state, subscribe: (f) => { sub.add(f); return () => sub.delete(f); },
    reset() { clearTimeout(timer); used = 0; windowEnd = 0; queue.forEach((r) => r('reset')); queue = []; notify(); },
    /** Resolves 'ok' | 'queued' (after waiting for the next window) | 'rejected' */
    acquire() {
      if (!windowEnd || Date.now() >= windowEnd) { clearTimeout(timer); used = 0; windowEnd = Date.now() + WINDOW_MS; timer = setTimeout(replenish, WINDOW_MS); }
      if (used < PERMITS) { used += 1; notify(); return Promise.resolve('ok'); }
      if (queue.length < QUEUE) { notify(); return new Promise((res) => { queue.push(() => res('queued')); notify(); }); }
      return Promise.resolve('rejected');
    },
  };
})();

// ─── MediatR handlers ──────────────────────────────────────────────────────────
/** POST /api/shipments  →  CreateShipmentCommandHandler */
export async function createShipment({ origin, destination, tenantId }, trace) {
  trace('MediatR', 'CreateShipmentCommand dispatched', 'info');
  trace('AI Service', `POST /api/extract-address  { rawAddress: "${destination}" }`, 'info');
  await new Promise((r) => setTimeout(r, 650));
  const addr = extractAddress(destination);
  trace('AI Service', `200 OK  ${JSON.stringify(addr)}`, 'ok');
  const clean = `${addr.street}, ${addr.postcode}, ${addr.city}, ${addr.state}`;
  const trackingNumber = `MY-${uuid().slice(0, 8).toUpperCase()}`;
  const shipment = { id: uuid(), trackingNumber, origin, destination: clean, tenantId, status: ShipmentStatus.PendingPayment, createdAt: Date.now() };
  trace('Domain', `new Shipment(${trackingNumber}) — status ${shipment.status}`, 'info');
  trace('PayNet', 'GeneratePaymentLinkAsync(15.00) with Polly retry (3×, exponential backoff)', 'info');
  const link = await generatePaymentLink(15, ({ retry, waitSeconds, message }) =>
    trace('PayNet', `[RMiT Warning] PayNet Gateway time out. Retry #${retry} after ${waitSeconds}s. Error: ${message}`, 'warn'));
  trace('PayNet', `Gateway OK after ${link.attempts} attempt(s) → ${link.referenceId}`, 'ok');
  const tx = { id: uuid(), shipmentId: shipment.id, amount: 15.0, payNetReference: link.referenceId, status: PaymentStatus.Pending };
  const d = getDb();
  d.shipments.unshift(shipment);
  d.transactions.unshift(tx);
  save();
  trace('EF Core', 'SaveChangesAsync — Shipment + PaymentTransaction persisted', 'ok');
  return { shipment, transaction: tx, address: addr, body: { message: 'Shipment created successfully. Pending Payment.', payNetUrl: link.paymentUrl } };
}

/** POST /api/webhooks/paynet  →  ProcessPaymentWebHookCommandHandler (the saga) */
export function processWebhook({ payNetReference, status }, trace) {
  const d = getDb();
  trace('MediatR', `ProcessPaymentWebHookCommand { payNetReference: "${payNetReference}", status: "${status}" }`, 'info');
  const tx = d.transactions.find((t) => t.payNetReference === payNetReference);
  if (!tx) { trace('Saga', 'No PaymentTransaction with that reference → ignored (false)', 'err'); return { ok: false, status: 400, body: { error: 'Invalid transaction reference or shipment not found.' } }; }
  const shipment = d.shipments.find((s) => s.id === tx.shipmentId);
  if (!shipment) { trace('Saga', 'Shipment not found (false)', 'err'); return { ok: false, status: 400, body: { error: 'Invalid transaction reference or shipment not found.' } }; }
  const before = shipment.status;
  let changed = false;
  if (shipment.status !== ShipmentStatus.PendingPayment) {
    trace('Saga', `IDEMPOTENCY CHECK: shipment already ${shipment.status} → no state change (true)`, 'warn');
  } else if (String(status).toUpperCase() === 'SUCCESS') {
    tx.status = PaymentStatus.Success;
    shipment.status = ShipmentStatus.Paid;
    shipment.status = ShipmentStatus.ReadyForDispatch;
    changed = true;
    trace('Saga', 'SUCCESS → transaction.MarkAsSuccess(), shipment.MarkAsPaid(), shipment.MarkAsReadyForDispatch()', 'ok');
  } else {
    tx.status = PaymentStatus.Failed;
    shipment.status = ShipmentStatus.Cancelled;
    changed = true;
    trace('Saga', 'FAILED → transaction.MarkAsFailed(), shipment.CancelShipment() (compensation)', 'err');
  }
  save();
  const payload = { reference: payNetReference, status, timestamp: new Date().toISOString() };
  hub.broadcast(payNetReference, payload);
  trace('SignalR', `Clients.Group("${payNetReference}").SendAsync("ShipmentStatusUpdated")`, 'info');
  return { ok: true, status: 200, changed, from: before, to: shipment.status, shipment, body: { status: 'Webhook processed and Saga updated.' } };
}

export const shipmentFor = (tx) => getDb().shipments.find((s) => s.id === tx.shipmentId);
