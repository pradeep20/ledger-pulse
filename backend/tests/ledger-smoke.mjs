// Run against a fresh, disposable database only. This test posts real demo entries.
import assert from 'node:assert/strict';
import { once } from 'node:events';
import { setTimeout as delay } from 'node:timers/promises';

const base = process.argv[2];
if (!base || process.argv[3] !== '--disposable') throw Error('Pass a disposable API URL and --disposable');
async function api(path, body, expected = 200, method = body ? 'POST' : 'GET') {
  const response = await fetch(base + '/api/' + path, {
    method, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body)
  });
  const text = await response.text();
  assert.equal(response.status, expected, path + ' ' + text);
  return JSON.parse(text);
}

const accounts = await api('accounts');
assert.equal(accounts.length, 6);
assert.equal((await api('transfers')).length, 0);
assert.equal((await api('simulator/status')).isRunning, false);
const socket = new WebSocket(base.replace(/^http/, 'ws') + '/hubs/ledger');
const events = [];
socket.onmessage = ({ data }) => {
  for (const frame of data.split('\x1e').filter(Boolean)) events.push(JSON.parse(frame));
};
await once(socket, 'open');
socket.send('{"protocol":"json","version":1}\x1e');
await once(socket, 'message');
try {
  const request = {
    sourceAccountId: accounts[0].id, destinationAccountId: accounts[1].id,
    idempotencyKey: 'smoke', amount: 2.1234
  };
  await api('transfers', { ...request, amount: 0.00001 }, 400);
  const [tx, replay] = await Promise.all([api('transfers', request), api('transfers', request)]);
  assert.deepEqual(tx, replay);
  const balances = await api('accounts');
  assert.equal(balances[0].balance, accounts[0].balance - request.amount);
  assert.equal(balances[1].balance, accounts[1].balance + request.amount);
  const settlement = { transactionId: tx.id, externalReferenceId: tx.externalReferenceId, settledAmount: tx.amount };
  const results = await Promise.all([api('settlements', settlement), api('settlements', settlement)]);
  assert.deepEqual(results.map(x => x.status).sort(), ['Discrepant', 'Matched']);
  const blocked = await api('transfers', { ...request, amount: 9999999, idempotencyKey: 'blocked' }, 409);
  assert.equal(blocked.type, 'BlockedRaceCondition');
  assert.deepEqual(await api('accounts'), balances);
  assert.deepEqual(await api('simulator/chaos', {}), {
    replayDeduplicated: true, successfulDebits: 1, blockedDebits: 3
  });
  const alerts = await api('alerts');
  assert.equal(new Set(alerts.map(a => a.type)).size, 4);
  assert.ok((await api('alerts/' + blocked.id + '/resolve', undefined, 200, 'PATCH')).resolvedAt);
  assert.equal((await api('simulator/start', {})).isRunning, true);
  await delay(2200);
  assert.equal((await api('simulator/stop', {})).isRunning, false);
  const feed = await api('transfers');
  assert.ok(feed.length > 5 && feed.length <= 50);
  await delay(1500);
  assert.deepEqual(await api('transfers'), feed);
  assert.ok((await api('accounts')).every(a => a.balance >= 0));
  const messages = name => events.filter(e => e.target === name).map(e => e.arguments[0]);
  assert.equal(messages('ReceiveTransaction').filter(t => t.id === tx.id).length, 1);
  assert.equal(messages('ReceiveAlert').length, alerts.length);
  const metrics = messages('ReceiveMetrics');
  assert.ok(metrics.length >= 2);
  assert.equal(metrics.at(-1).openDiscrepancyCount, alerts.length - 1);
  assert.equal(metrics.at(-1).totalTransactions, feed.length);
  console.log('Passed ledger, settlement, concurrency, simulator and SignalR checks.');
} finally {
  socket.close();
}
