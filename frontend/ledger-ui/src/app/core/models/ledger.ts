export interface TransactionDto {
  id: string;
  idempotencyKey: string;
  externalReferenceId: string;
  debitAccountId: string;
  creditAccountId: string;
  amount: number;
  createdAt: string;
}

export interface ReconciliationAlertDto {
  id: string;
  type: 'AmountMismatch' | 'MissingLedgerEntry' | 'DuplicateSettlement' | 'BlockedRaceCondition';
  transactionId: string | null;
  expectedAmount: number | null;
  settledAmount: number | null;
  message: string;
  createdAt: string;
  resolvedAt: string | null;
}

export interface SystemMetricsDto {
  transactionsPerSecond: number;
  totalVolume: number;
  totalTransactions: number;
  openDiscrepancyCount: number;
}

export interface AccountDto {
  id: string;
  name: string;
  balance: number;
  allowOverdraft: boolean;
}

export interface SimulatorStatus { isRunning: boolean; }

export interface ChaosResult {
  replayDeduplicated: boolean;
  successfulDebits: number;
  blockedDebits: number;
}
