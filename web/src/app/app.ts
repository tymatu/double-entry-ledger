import { Component, inject } from '@angular/core';
import { RouterOutlet, RouterLink, RouterLinkActive } from '@angular/router';
import { MatToolbarModule } from '@angular/material/toolbar';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatSnackBar } from '@angular/material/snack-bar';
import { Api } from './api';

@Component({
  selector: 'app-root',
  imports: [RouterOutlet, RouterLink, RouterLinkActive, MatToolbarModule, MatButtonModule, MatIconModule],
  templateUrl: './app.html',
  styleUrl: './app.scss'
})
export class App {
  private api = inject(Api);
  private snack = inject(MatSnackBar);

  reconcile() {
    this.api.reconcile().subscribe({
      next: r => this.snack.open(
        r.isBalanced ? 'Ledger is balanced ✓' : 'Ledger is OUT OF BALANCE ✗',
        'OK', { duration: 4000 }),
      error: () => this.snack.open('Reconcile failed', 'OK', { duration: 4000 }),
    });
  }
}
