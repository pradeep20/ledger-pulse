import { HttpClient } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { AccountDto, TransactionDto, ReconciliationAlertDto, SimulatorStatus, ChaosResult } from '../models/ledger';

export const ledgerOrigin = 'http://localhost:5215';

@Injectable({ providedIn: 'root' })
export class LedgerApiService {
  private readonly http = inject(HttpClient);
  private readonly base = ledgerOrigin + '/api';

  accounts() { return this.http.get<AccountDto[]>(this.base + '/accounts'); }
  transactions() { return this.http.get<TransactionDto[]>(this.base + '/transfers'); }
  alerts() { return this.http.get<ReconciliationAlertDto[]>(this.base + '/alerts'); }
  status() { return this.http.get<SimulatorStatus>(this.base + '/simulator/status'); }
  start() { return this.http.post<SimulatorStatus>(this.base + '/simulator/start', {}); }
  stop() { return this.http.post<SimulatorStatus>(this.base + '/simulator/stop', {}); }
  chaos() { return this.http.post<ChaosResult>(this.base + '/simulator/chaos', {}); }
  resolve(id: string) {
    return this.http.patch<ReconciliationAlertDto>(this.base + '/alerts/' + encodeURIComponent(id) + '/resolve', {});
  }
}
