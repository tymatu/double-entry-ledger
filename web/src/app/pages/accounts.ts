import { Component, OnInit, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { FormsModule } from '@angular/forms';
import { MatCardModule } from '@angular/material/card';
import { MatTableModule } from '@angular/material/table';
import { MatButtonModule } from '@angular/material/button';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { MatSnackBar } from '@angular/material/snack-bar';
import { Api, Account } from '../api';

@Component({
  selector: 'app-accounts',
  imports: [
    FormsModule, MatCardModule, MatTableModule, MatButtonModule,
    MatFormFieldModule, MatInputModule, MatSelectModule,
  ],
  template: `
    <mat-card>
      <mat-card-header><mat-card-title>New account</mat-card-title></mat-card-header>
      <mat-card-content class="form">
        <mat-form-field appearance="outline">
          <mat-label>Currency</mat-label>
          <mat-select [(ngModel)]="newCurrency">
            @for (c of currencies; track c) { <mat-option [value]="c">{{ c }}</mat-option> }
          </mat-select>
        </mat-form-field>
        <mat-form-field appearance="outline" class="grow">
          <mat-label>Name</mat-label>
          <input matInput [(ngModel)]="newName" placeholder="e.g. Alice">
        </mat-form-field>
        <button mat-flat-button color="primary" (click)="create()" [disabled]="!newName.trim()">Create</button>
      </mat-card-content>
    </mat-card>

    <mat-card class="list">
      <mat-card-header><mat-card-title>Accounts</mat-card-title></mat-card-header>
      <mat-card-content>
        <table mat-table [dataSource]="accounts()">
          <ng-container matColumnDef="name">
            <th mat-header-cell *matHeaderCellDef>Name</th>
            <td mat-cell *matCellDef="let a">{{ a.name }}</td>
          </ng-container>
          <ng-container matColumnDef="currency">
            <th mat-header-cell *matHeaderCellDef>Currency</th>
            <td mat-cell *matCellDef="let a">{{ a.currency }}</td>
          </ng-container>
          <ng-container matColumnDef="type">
            <th mat-header-cell *matHeaderCellDef>Type</th>
            <td mat-cell *matCellDef="let a">{{ a.type }}</td>
          </ng-container>
          <ng-container matColumnDef="actions">
            <th mat-header-cell *matHeaderCellDef></th>
            <td mat-cell *matCellDef="let a">
              <button mat-button color="primary" (click)="open(a)">Open</button>
            </td>
          </ng-container>
          <tr mat-header-row *matHeaderRowDef="columns"></tr>
          <tr mat-row *matRowDef="let row; columns: columns;"></tr>
        </table>
        @if (accounts().length === 0) { <p class="empty">No accounts yet.</p> }
      </mat-card-content>
    </mat-card>
  `,
  styles: [`
    .form { display: flex; gap: 16px; align-items: baseline; flex-wrap: wrap; }
    .grow { flex: 1 1 240px; }
    .list { margin-top: 24px; }
    table { width: 100%; }
    .empty { color: rgba(0,0,0,.55); padding: 12px 0; }
  `],
})
export class Accounts implements OnInit {
  private api = inject(Api);
  private router = inject(Router);
  private snack = inject(MatSnackBar);

  accounts = signal<Account[]>([]);
  readonly columns = ['name', 'currency', 'type', 'actions'];
  readonly currencies = ['CZK', 'EUR'];
  newCurrency = 'CZK';
  newName = '';

  ngOnInit() { this.reload(); }

  reload() { this.api.listAccounts().subscribe(a => this.accounts.set(a)); }

  open(a: Account) { this.router.navigate(['/accounts', a.id]); }

  create() {
    const name = this.newName.trim();
    if (!name) return;
    this.api.createAccount(this.newCurrency, name).subscribe({
      next: () => { this.newName = ''; this.snack.open('Account created', 'OK', { duration: 2500 }); this.reload(); },
      error: () => this.snack.open('Create failed', 'OK', { duration: 3000 }),
    });
  }
}
