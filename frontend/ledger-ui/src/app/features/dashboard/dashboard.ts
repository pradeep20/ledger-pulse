import { CurrencyPipe, DatePipe, DecimalPipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { LedgerSignalRService } from '../../core/services/ledger-signalr.service';
import { LedgerApiService } from '../../core/services/ledger-api.service';

@Component({
  selector: 'app-dashboard',
  standalone: true,
  imports: [DatePipe, CurrencyPipe, DecimalPipe],
  templateUrl: './dashboard.html',
  styleUrl: './dashboard.css',
})
export class Dashboard {
  readonly store = inject(LedgerSignalRService);
  private readonly api = inject(LedgerApiService);
  readonly pending = signal('');
  readonly notice = signal('');
  readonly error = signal('');
  readonly resolving = signal<string[]>([]);
  readonly labels = {
    AmountMismatch: 'Amount mismatch', MissingLedgerEntry: 'Missing ledger entry',
    DuplicateSettlement: 'Duplicate settlement', BlockedRaceCondition: 'Race condition blocked',
  };
  readonly icons: Record<string, string> = {
    'Treasury Clearing': 'M2 9h20L12 3 2 9Zm3 3v6m5-6v6m4-6v6m5-6v6M3 21h18',
    'Customer Escrow': 'M12 2 4 5v6q0 7 8 11 8-4 8-11V5Zm-4 10 3 3 5-6',
    'Fee Revenue': 'M5 2h14v20l-4-2-3 2-3-2-4 2ZM9 8h6m-6 5h4',
    'Merchant Settlement': 'M4 11v10h16V11M2 9l3-6h14l3 6q-2 4-5 1-3 3-5 0-3 3-5 0-3 3-5-1Zm7 12v-6h6v6',
    'FX Liquidity Pool': 'M3 7h17l-4-4m5 14H4l4 4',
    'Operating Reserve': 'M4 5h16v15H4ZM7 5V3h10v2m-7 7h4',
  };
  readonly cards = computed(() => {
    const history = this.store.history();
    return ([
      ['transactionsPerSecond', 'Live TPS', '#067d72', 'M2 12h5l3-9 4 18 3-9h5'],
      ['totalVolume', 'Total volume', '#3166da', 'M12 2v20m5-16H9a3 3 0 0 0 0 6h6a3 3 0 0 1 0 6H7'],
      ['totalTransactions', 'Total transactions', '#7853cd', 'M3 7h17l-4-4m5 14H4l4 4'],
      ['openDiscrepancyCount', 'Active discrepancies', '#cf5420', 'M12 3 2 21h20ZM12 9v5m0 3v.3'],
    ] as const).map(([key, label, color, icon]) => {
      const values = history.map(row => row[key]);
      const min = Math.min(...values);
      const span = Math.max(...values) - min;
      const points = values.map((v, i) =>
        (i * 100 / Math.max(1, values.length - 1)) + ',' + (span ? 26 - 22 * (v - min) / span : 22)
      ).join(' ');
      return { key, label, color, icon, points, value: values.at(-1) };
    });
  });

  async control(action: 'start' | 'stop' | 'chaos') {
    this.pending.set(action);
    this.notice.set('');
    this.error.set('');
    try {
      if (action === 'chaos') {
        const result = await firstValueFrom(this.api.chaos());
        const replay = result.replayDeduplicated ? 'Replay deduplicated' : 'Replay was not deduplicated';
        this.notice.set(replay + ' · ' + result.successfulDebits + ' successful · ' + result.blockedDebits + ' blocked');
      } else {
        this.store.running.set((await firstValueFrom(this.api[action]())).isRunning);
      }
    } catch {
      this.error.set('Could not confirm simulator action. Check the API connection.');
    } finally {
      this.pending.set('');
    }
  }

  async resolve(id: string) {
    this.resolving.update(ids => [...ids, id]);
    this.error.set('');
    try {
      await this.store.resolve(id);
    } catch {
      this.error.set('Could not resolve alert. Please retry.');
    } finally {
      this.resolving.update(ids => ids.filter(item => item !== id));
    }
  }
}
