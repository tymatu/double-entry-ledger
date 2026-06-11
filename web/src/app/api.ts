import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';

// The reverse proxy injects the API key, so the SPA never holds it; the SPA supplies an Idempotency-Key per intent.

export type AccountType = 'User' | 'Treasury';
export interface Account { id: string; currency: string; name: string; type: AccountType; }
export interface Balance { accountId: string; currency: string; balanceMinor: number; }
export interface Entry { transactionId: string; amountMinor: number; currency: string; createdAt: string; }
export interface Movement { transactionId: string; status: string; replayed: boolean; }
export interface TransferStatus {
  transactionId: string; status: string; amountMinor: number; currency: string;
  createdAt: string; postedAt?: string; failureReason?: string;
}
export interface CurrencyBalance { currency: string; entrySumMinor: number; }
export interface NegativeAccount { accountId: string; currency: string; balanceMinor: number; }
export interface ReconcileReport {
  runAt: string; currencyBalances: CurrencyBalance[]; negativeUserAccounts: NegativeAccount[]; isBalanced: boolean;
}

@Injectable({ providedIn: 'root' })
export class Api {
  private http = inject(HttpClient);
  private readonly base = '/api';

  listAccounts() { return this.http.get<Account[]>(`${this.base}/accounts`); }

  createAccount(currency: string, name: string) {
    return this.http.post<Account>(`${this.base}/accounts`, { currency, name });
  }

  account(id: string) { return this.http.get<Account>(`${this.base}/accounts/${id}`); }

  balance(id: string) { return this.http.get<Balance>(`${this.base}/accounts/${id}/balance`); }

  entries(id: string) { return this.http.get<Entry[]>(`${this.base}/accounts/${id}/entries`); }

  transferStatus(id: string) { return this.http.get<TransferStatus>(`${this.base}/transfers/${id}`); }

  transfer(
    body: { sourceAccountId: string; destinationAccountId: string; amountMinor: number; currency: string },
    idempotencyKey: string) {
    return this.http.post<Movement>(`${this.base}/transfers`, body, { headers: { 'Idempotency-Key': idempotencyKey } });
  }

  fund(body: { destinationAccountId: string; amountMinor: number; currency: string }, idempotencyKey: string) {
    return this.http.post<Movement>(`${this.base}/admin/fund`, body, { headers: { 'Idempotency-Key': idempotencyKey } });
  }

  reconcile() { return this.http.post<ReconcileReport>(`${this.base}/admin/reconcile`, {}); }
}
