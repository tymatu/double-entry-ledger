import { Routes } from '@angular/router';
import { Accounts } from './pages/accounts';
import { AccountDetail } from './pages/account-detail';
import { Transfer } from './pages/transfer';

export const routes: Routes = [
  { path: '', pathMatch: 'full', redirectTo: 'accounts' },
  { path: 'accounts', component: Accounts },
  { path: 'accounts/:id', component: AccountDetail },
  { path: 'transfer', component: Transfer },
  { path: '**', redirectTo: 'accounts' },
];
