import { computed, DestroyRef, inject, Injectable, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { HubConnectionBuilder } from '@microsoft/signalr';
import { firstValueFrom, forkJoin, Subject, auditTime } from 'rxjs';
import { AccountDto, ReconciliationAlertDto, SystemMetricsDto, TransactionDto } from '../models/ledger';
import { LedgerApiService, ledgerOrigin } from './ledger-api.service';

function latest<T extends { id: string; createdAt: string }>(rows: T[]): T[] {
  return [...new Map(rows.map(row => [row.id, row])).values()]
    .sort((a, b) => Date.parse(b.createdAt) - Date.parse(a.createdAt)).slice(0, 50);
}

@Injectable({ providedIn: 'root' })
export class LedgerSignalRService {
  private readonly api = inject(LedgerApiService);
  private readonly destroy = inject(DestroyRef);
  private readonly hub = new HubConnectionBuilder()
    .withUrl(ledgerOrigin + '/hubs/ledger')
    .withAutomaticReconnect([0, 1500, 3000, 5000])
    .build();

  readonly connected = signal(false);
  readonly accounts = signal<AccountDto[]>([]);
  readonly transactions = signal<TransactionDto[]>([]);
  readonly alerts = signal<ReconciliationAlertDto[]>([]);
  readonly activeAlerts = computed(() => this.alerts().filter(alert => !alert.resolvedAt));
  readonly names = computed(() => new Map(this.accounts().map(a => [a.id, a.name])));
  readonly history = signal<SystemMetricsDto[]>([]);
  readonly metrics = computed(() => this.history().at(-1));
  readonly running = signal<boolean | null>(null);
  readonly syncError = signal(false);
  readonly balanceError = signal(false);
  private readonly refresh = new Subject<void>();
  private loadingBalances = false;
  private dirty = false;
  private retry?: ReturnType<typeof setTimeout>;
  private syncRetry?: ReturnType<typeof setTimeout>;
  private balanceRetry?: ReturnType<typeof setTimeout>;

  constructor() {
    this.refresh.pipe(auditTime(200), takeUntilDestroyed()).subscribe(() => void this.loadBalances());
    this.hub.on('ReceiveTransaction', (tx: TransactionDto) => {
      this.transactions.update(rows => latest([tx, ...rows.filter(t => t.id !== tx.id)]));
      this.refresh.next();
    });
    this.hub.on('ReceiveAlert', (alert: ReconciliationAlertDto) => {
      this.alerts.update(rows => latest([alert, ...rows]));
    });
    this.hub.on('ReceiveMetrics', (metrics: SystemMetricsDto) => {
      this.history.update(rows => [...rows.slice(-59), metrics]);
    });
    this.hub.onreconnecting(() => this.connected.set(false));
    this.hub.onreconnected(() => this.online());
    this.hub.onclose(() => this.scheduleRetry());
    this.destroy.onDestroy(() => {
      clearTimeout(this.retry);
      clearTimeout(this.syncRetry);
      clearTimeout(this.balanceRetry);
      void this.hub.stop();
    });
    void this.connect();
  }

  private async connect() {
    try {
      await this.hub.start();
      this.online();
    } catch {
      if (this.running() === null && !this.destroy.destroyed) {
        void this.loadBalances();
        void this.sync();
      }
      this.scheduleRetry();
    }
  }

  private scheduleRetry() {
    this.connected.set(false);
    clearTimeout(this.retry);
    if (!this.destroy.destroyed) this.retry = setTimeout(() => void this.connect(), 3000);
  }

  private online() {
    this.connected.set(true);
    void this.loadBalances();
    void this.sync();
  }

  private async sync() {
    clearTimeout(this.syncRetry);
    const previous = this.alerts();
    try {
      const data = await firstValueFrom(forkJoin({
        transactions: this.api.transactions(), alerts: this.api.alerts(), status: this.api.status(),
      }));
      // Keep events and local resolutions that arrived while the snapshot was in flight.
      this.transactions.update(rows => latest([...rows, ...data.transactions]));
      this.alerts.update(rows => latest([...data.alerts.slice(0, 50), ...rows.filter(a => !previous.includes(a))]));
      this.running.set(data.status.isRunning);
      this.syncError.set(false);
    } catch {
      this.syncError.set(true);
      if (!this.destroy.destroyed) this.syncRetry = setTimeout(() => void this.sync(), 3000);
    }
  }

  // Serialize reads so a slow response cannot overwrite a newer balance.
  private async loadBalances() {
    if (this.loadingBalances) {
      this.dirty = true;
      return;
    }
    this.loadingBalances = true;
    clearTimeout(this.balanceRetry);
    try {
      this.accounts.set(await firstValueFrom(this.api.accounts()));
      this.balanceError.set(false);
    } catch {
      this.balanceError.set(true);
      this.dirty = false;
      if (!this.destroy.destroyed) this.balanceRetry = setTimeout(() => void this.loadBalances(), 3000);
    } finally {
      this.loadingBalances = false;
      if (this.dirty) {
        this.dirty = false;
        this.refresh.next();
      }
    }
  }

  async resolve(id: string) {
    const updated = await firstValueFrom(this.api.resolve(id));
    this.alerts.update(rows => rows.map(row => row.id === id ? updated : row));
  }
}
