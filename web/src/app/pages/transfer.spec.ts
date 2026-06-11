import { TestBed, fakeAsync, tick } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideNoopAnimations } from '@angular/platform-browser/animations';
import { MatSnackBar } from '@angular/material/snack-bar';
import { Transfer } from './transfer';
import { Account } from '../api';

describe('Transfer', () => {
  let http: HttpTestingController;
  let snack: jasmine.SpyObj<MatSnackBar>;

  const users: Account[] = [
    { id: 'a-czk', name: 'Alice', currency: 'CZK', type: 'User' },
    { id: 'b-czk', name: 'Bob', currency: 'CZK', type: 'User' },
    { id: 'c-eur', name: 'Carol', currency: 'EUR', type: 'User' },
  ];

  beforeEach(() => {
    snack = jasmine.createSpyObj('MatSnackBar', ['open']);
    TestBed.configureTestingModule({
      imports: [Transfer],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideNoopAnimations(),
        { provide: MatSnackBar, useValue: snack },
      ],
    });
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  // Build the component and satisfy the initial accounts load.
  function createAndLoad() {
    const fixture = TestBed.createComponent(Transfer);
    fixture.detectChanges();
    http.expectOne('/api/accounts').flush(users);
    return fixture;
  }

  it('offers only same-currency destinations and never the source itself', () => {
    const c = createAndLoad().componentInstance;
    c.sourceId = 'a-czk';
    expect(c.destinations().map(a => a.id)).toEqual(['b-czk']); // CZK only; EUR and self excluded
  });

  it('can only submit with distinct accounts and a positive amount', () => {
    const c = createAndLoad().componentInstance;
    expect(c.canSubmit()).toBeFalse();

    c.sourceId = 'a-czk';
    c.destId = 'b-czk';
    c.amount = 100;
    expect(c.canSubmit()).toBeTrue();

    c.amount = 0;
    expect(c.canSubmit()).toBeFalse();

    c.amount = 100;
    c.destId = 'a-czk'; // same as source
    expect(c.canSubmit()).toBeFalse();
  });

  it('reuses one idempotency key across retries and surfaces an error', () => {
    const c = createAndLoad().componentInstance;
    c.sourceId = 'a-czk';
    c.destId = 'b-czk';
    c.amount = 100;

    c.submit();
    const first = http.expectOne('/api/transfers');
    const key = first.request.headers.get('Idempotency-Key');
    expect(key).toBeTruthy();
    first.error(new ProgressEvent('error'), { status: 500 });
    expect(snack.open).toHaveBeenCalledWith('Transfer rejected', 'OK', jasmine.any(Object));

    c.submit(); // retry of the same intent
    const retry = http.expectOne('/api/transfers');
    expect(retry.request.headers.get('Idempotency-Key')).toBe(key); // same key — a retry, not a new transfer
    retry.error(new ProgressEvent('error'), { status: 500 });
  });

  it('mints a fresh key after the form changes', () => {
    const c = createAndLoad().componentInstance;
    c.sourceId = 'a-czk';
    c.destId = 'b-czk';
    c.amount = 100;

    c.submit();
    const first = http.expectOne('/api/transfers');
    const key = first.request.headers.get('Idempotency-Key');
    first.error(new ProgressEvent('error'), { status: 500 });

    c.amount = 250;
    c.onFormChange(); // new intent

    c.submit();
    const next = http.expectOne('/api/transfers');
    expect(next.request.headers.get('Idempotency-Key')).not.toBe(key);
    next.error(new ProgressEvent('error'), { status: 500 });
  });

  it('polls status until terminal, then stops', fakeAsync(() => {
    const c = createAndLoad().componentInstance;
    c.sourceId = 'a-czk';
    c.destId = 'b-czk';
    c.amount = 100;

    c.submit();
    http.expectOne('/api/transfers').flush({ transactionId: 't1', status: 'Pending', replayed: false });

    tick(0); // first poll tick
    http.expectOne('/api/transfers/t1').flush(
      { transactionId: 't1', status: 'Pending', amountMinor: 100, currency: 'CZK', createdAt: '' });
    expect(c.result()?.status).toBe('Pending');

    tick(750); // second poll tick -> terminal
    http.expectOne('/api/transfers/t1').flush(
      { transactionId: 't1', status: 'Posted', amountMinor: 100, currency: 'CZK', createdAt: '' });
    expect(c.result()?.status).toBe('Posted');
    expect(snack.open).toHaveBeenCalledWith('Transfer Posted', 'OK', jasmine.any(Object));

    tick(750); // polling must have stopped at the terminal status
    http.expectNone('/api/transfers/t1');
  }));
});
