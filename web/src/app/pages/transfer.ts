import { Component, DestroyRef, OnInit, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { timer, switchMap, take, takeWhile } from 'rxjs';
import { FormsModule } from '@angular/forms';
import { MatCardModule } from '@angular/material/card';
import { MatButtonModule } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { MatSnackBar } from '@angular/material/snack-bar';
import { Api, Account } from '../api';

@Component({
  selector: 'app-transfer',
  imports: [
    FormsModule, MatCardModule, MatButtonModule, MatFormFieldModule, MatInputModule, MatSelectModule,
  ],
  template: `
    <mat-card>
      <mat-card-header><mat-card-title>New transfer (User → User)</mat-card-title></mat-card-header>
      <mat-card-content class="form">
        <mat-form-field appearance="outline">
          <mat-label>From</mat-label>
          <mat-select [(ngModel)]="sourceId" (ngModelChange)="onFormChange()">
            @for (a of users(); track a.id) {
              <mat-option [value]="a.id">{{ a.name }} ({{ a.currency }})</mat-option>
            }
          </mat-select>
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>To</mat-label>
          <mat-select [(ngModel)]="destId" [disabled]="!sourceId" (ngModelChange)="onFormChange()">
            @for (a of destinations(); track a.id) {
              <mat-option [value]="a.id">{{ a.name }} ({{ a.currency }})</mat-option>
            }
          </mat-select>
          @if (sourceId) { <mat-hint>Same currency as source ({{ sourceCurrency() }})</mat-hint> }
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>Amount (minor units)</mat-label>
          <input matInput type="number" [(ngModel)]="amount" min="1" (ngModelChange)="onFormChange()">
        </mat-form-field>
        <button mat-flat-button color="primary" (click)="submit()" [disabled]="!canSubmit()">Send</button>
      </mat-card-content>
      @if (result(); as r) {
        <mat-card-content>
          <p>Transaction <code>{{ r.id }}</code> — status: <strong>{{ r.status }}</strong></p>
        </mat-card-content>
      }
    </mat-card>
  `,
  styles: [`
    .form { display: flex; gap: 16px; align-items: baseline; flex-wrap: wrap; }
    mat-form-field { flex: 1 1 200px; }
    code { word-break: break-all; }
  `],
})
export class Transfer implements OnInit {
  private api = inject(Api);
  private snack = inject(MatSnackBar);
  private destroyRef = inject(DestroyRef);

  users = signal<Account[]>([]);
  result = signal<{ id: string; status: string } | null>(null);
  sourceId = '';
  destId = '';
  amount = 100;
  idempotencyKey: string | null = null;

  ngOnInit() {
    this.api.listAccounts()
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe(a => this.users.set(a.filter(x => x.type === 'User')));
  }

  sourceCurrency() { return this.users().find(a => a.id === this.sourceId)?.currency ?? ''; }

  // Destination must share the source's currency (the API rejects mismatches; the UI prevents them).
  destinations() {
    const currency = this.sourceCurrency();
    return this.users().filter(a => a.id !== this.sourceId && a.currency === currency);
  }

  // Any change to the form is a new intent, so a new idempotency key will be minted on the next submit.
  onFormChange() {
    this.idempotencyKey = null;
    if (!this.destinations().some(a => a.id === this.destId)) this.destId = '';
  }

  canSubmit() {
    return !!this.sourceId && !!this.destId && this.sourceId !== this.destId && this.amount > 0;
  }

  submit() {
    if (!this.canSubmit()) return;
    // One key per intent: a retry of the same submission replays rather than making a second transfer.
    this.idempotencyKey ??= crypto.randomUUID();
    const currency = this.sourceCurrency();
    this.api.transfer(
      { sourceAccountId: this.sourceId, destinationAccountId: this.destId, amountMinor: this.amount, currency },
      this.idempotencyKey)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: m => {
          this.result.set({ id: m.transactionId, status: m.status });
          this.poll(m.transactionId);
        },
        error: () => this.snack.open('Transfer rejected', 'OK', { duration: 3000 }),
      });
  }

  // Poll status until terminal (or ~15s). The whole chain is torn down if the component is destroyed.
  private poll(id: string) {
    timer(0, 750)
      .pipe(
        take(21),
        switchMap(() => this.api.transferStatus(id)),
        takeWhile(s => s.status === 'Pending', true),
        takeUntilDestroyed(this.destroyRef),
      )
      .subscribe(s => {
        this.result.set({ id, status: s.status });
        if (s.status !== 'Pending') {
          this.idempotencyKey = null; // terminal: the next submission is a new intent
          this.snack.open(`Transfer ${s.status}`, 'OK', { duration: 3000 });
        }
      });
  }
}
