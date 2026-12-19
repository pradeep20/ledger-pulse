import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { HubConnection, HubConnectionBuilder } from '@microsoft/signalr';
import { afterEach, expect, it, vi } from 'vitest';
import { App } from './app';
import { ledgerOrigin } from './core/services/ledger-api.service';
import { LedgerSignalRService } from './core/services/ledger-signalr.service';

afterEach(() => vi.restoreAllMocks());

it('loads the ledger, runs simulator controls, caps live feeds and resolves alerts', async () => {
  const handlers: Record<string, (event: unknown) => void> = {};
  const hub = {
    start: vi.fn().mockResolvedValue(undefined), stop: vi.fn(),
    on: (name: string, handler: (event: unknown) => void) => handlers[name] = handler,
    onreconnecting: vi.fn(), onreconnected: vi.fn(), onclose: vi.fn(),
  };
  vi.spyOn(HubConnectionBuilder.prototype, 'build').mockReturnValue(hub as unknown as HubConnection);
  TestBed.configureTestingModule({ imports: [App], providers: [provideHttpClient(), provideHttpClientTesting()] });
  const fixture = TestBed.createComponent(App);
  const http = TestBed.inject(HttpTestingController);
  const store = TestBed.inject(LedgerSignalRService);
  const root: HTMLElement = fixture.nativeElement;
  const request = (path: string, method = 'GET') => http.expectOne({ url: ledgerOrigin + '/api/' + path, method });
  const click = (text: string) => Array.from(root.querySelectorAll('button'))
    .find(button => button.textContent?.trim() === text)!.click();
  const render = async () => { await Promise.resolve(); fixture.detectChanges(); };
  await render();
  request('accounts').flush([{ id: 'a', name: 'Treasury Clearing', balance: 1200 }]);
  request('alerts').flush([]);
  request('transfers').flush([]);
  request('simulator/status').flush({ isRunning: false });
  await render();
  expect(root.textContent).toContain('Connected');
  expect(root.textContent).toContain('$1,200.00');
  click('Start Traffic');
  request('simulator/start', 'POST').flush({ isRunning: true });
  await render();
  click('Stop');
  request('simulator/stop', 'POST').flush({ isRunning: false });
  await render();
  click('Trigger Chaos');
  request('simulator/chaos', 'POST').flush({ replayDeduplicated: true, successfulDebits: 1, blockedDebits: 3 });
  for (let i = 0; i <= 50; i++) {
    const event = { id: String(i), createdAt: new Date(1000 * i).toISOString() };
    handlers['ReceiveTransaction']({ ...event, amount: 20, idempotencyKey: 'key-' + i, debitAccountId: 'a' });
    handlers['ReceiveAlert']({ ...event, type: 'AmountMismatch', message: 'Test mismatch' });
  }
  handlers['ReceiveMetrics']({ transactionsPerSecond: 10, totalVolume: 1020, totalTransactions: 51, openDiscrepancyCount: 51 });
  await render();
  expect(root.textContent).toContain('Replay deduplicated');
  expect(root.textContent).toContain('$1,020.00');
  expect(root.querySelectorAll('tbody tr')).toHaveLength(50);
  expect(store.activeAlerts()).toHaveLength(50);
  expect(store.transactions()[0].id).toBe('50');
  click('Resolve');
  request('alerts/50/resolve', 'PATCH').flush({ ...store.alerts()[0], resolvedAt: new Date().toISOString() });
  await render();
  expect(store.activeAlerts()).toHaveLength(49);
  await new Promise(resolve => setTimeout(resolve, 220));
  request('accounts').flush([{ id: 'a', name: 'Treasury Clearing', balance: 180 }]);
  await render();
  expect(root.textContent).toContain('$180.00');
  hub.onreconnecting.mock.calls[0][0]();
  await render();
  expect(root.textContent).toContain('Reconnecting');
  http.verify();
}, 30000);
