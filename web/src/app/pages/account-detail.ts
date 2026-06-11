import { Component, DestroyRef, OnInit, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { timer } from 'rxjs';
import { DatePipe } from '@angular/common';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { FormsModule } from '@angular/forms';
import { MatCardModule } from '@angular/material/card';
import { MatTableModule } from '@angular/material/table';
import { MatButtonModule } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSnackBar } from '@angular/material/snack-bar';
import { Api, Account, Balance, Entry } from '../api';

@Component({
  selector: 'app-account-detail',
  imports: [
    RouterLink, DatePipe, FormsModule, MatCardModule, MatTableModule, MatButtonModule,
    MatFormFieldModule, MatInputModule,
  ],
  template: `
    <a mat-button routerLink="/accounts">← Accounts</a>

    <mat-card>
      <mat-card-header>
        <mat-card-title>{{ account()?.name ?? 'Account' }}</mat-card-title>
        @if (account(); as a) { <mat-card-subtitle>{{ a.type }} · {{ a.currency }}</mat-card-subtitle> }
      </mat-card-header>
      <mat-card-content>
        @if (balance(); as b) {
          <p class="balance">{{ money(b.balanceMinor) }} {{ b.currency }}</p>
          <p class="muted">{{ b.accountId }}</p>
        } @else { <p class="muted">Loading…</p> }
        <button mat-stroked-button (click)="reload()">Refresh</button>
      </mat-card-content>
    </mat-card>

    @if (canFund()) {
      <mat-card class="block">
        <mat-card-header><mat-card-title>Fund (Treasury → this account)</mat-card-title></mat-card-header>
        <mat-card-content class="form">
          <mat-form-field appearance="outline">
            <mat-label>Amount (minor units)</mat-label>
            <input matInput type="number" [(ngModel)]="fundAmount" min="1" (ngModelChange)="fundKey = null">
          </mat-form-field>
          <button mat-flat-button color="primary" (click)="fund()" [disabled]="fundAmount <= 0">Fund</button>
        </mat-card-content>
      </mat-card>
    }

    <mat-card class="block">
      <mat-card-header><mat-card-title>Entries</mat-card-title></mat-card-header>
      <mat-card-content>
        <table mat-table [dataSource]="entries()">
          <ng-container matColumnDef="createdAt">
            <th mat-header-cell *matHeaderCellDef>When</th>
            <td mat-cell *matCellDef="let e">{{ e.createdAt | date:'short' }}</td>
          </ng-container>
          <ng-container matColumnDef="amount">
            <th mat-header-cell *matHeaderCellDef>Amount</th>
            <td mat-cell *matCellDef="let e" [class.debit]="e.amountMinor < 0" [class.credit]="e.amountMinor > 0">
              {{ money(e.amountMinor) }} {{ e.currency }}
            </td>
          </ng-container>
          <ng-container matColumnDef="transactionId">
            <th mat-header-cell *matHeaderCellDef>Transaction</th>
            <td mat-cell *matCellDef="let e">{{ e.transactionId }}</td>
          </ng-container>
          <tr mat-header-row *matHeaderRowDef="columns"></tr>
          <tr mat-row *matRowDef="let row; columns: columns;"></tr>
        </table>
        @if (entries().length === 0) { <p class="muted">No entries yet.</p> }
      </mat-card-content>
    </mat-card>
  `,
  styles: [`
    .balance { font-size: 28px; font-weight: 600; margin: 4px 0; }
    .muted { color: rgba(0,0,0,.55); }
    .block { margin-top: 20px; }
    .form { display: flex; gap: 16px; align-items: baseline; }
    table { width: 100%; }
    .debit { color: #b00020; }
    .credit { color: #1b5e20; }
  `],
})
export class AccountDetail implements OnInit {
  private api = inject(Api);
  private route = inject(ActivatedRoute);
  private snack = inject(MatSnackBar);
  private destroyRef = inject(DestroyRef);

  id = '';
  account = signal<Account | null>(null);
  balance = signal<Balance | null>(null);
  entries = signal<Entry[]>([]);
  fundAmount = 1000;
  fundKey: string | null = null;
  readonly columns = ['createdAt', 'amount', 'transactionId'];

  ngOnInit() {
    this.id = this.route.snapshot.paramMap.get('id') ?? '';
    this.reload();
  }

  reload() {
    this.api.account(this.id).pipe(takeUntilDestroyed(this.destroyRef)).subscribe(a => this.account.set(a));
    this.api.balance(this.id).pipe(takeUntilDestroyed(this.destroyRef)).subscribe(b => this.balance.set(b));
    this.api.entries(this.id).pipe(takeUntilDestroyed(this.destroyRef)).subscribe(e => this.entries.set(e));
  }

  // Only user accounts can be funded; Treasury is the source of funding, never a destination.
  canFund() { return this.account()?.type === 'User'; }

  money(minor: number) { return (minor / 100).toFixed(2); }

  fund() {
    const currency = this.account()?.currency;
    if (this.fundAmount <= 0 || !currency) return;
    // One key per intent: a retry of the same amount replays rather than double-funds.
    this.fundKey ??= crypto.randomUUID();
    this.api.fund({ destinationAccountId: this.id, amountMinor: this.fundAmount, currency }, this.fundKey)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => {
          this.fundKey = null;
          this.snack.open('Funding requested — posts shortly', 'OK', { duration: 3000 });
          // Give the async posting a moment, then refresh (cancelled if the view is gone).
          timer(1500).pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => this.reload());
        },
        error: () => this.snack.open('Funding failed', 'OK', { duration: 3000 }),
      });
  }
}
