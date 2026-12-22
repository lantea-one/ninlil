import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import {
  DhcpLeaseDetail,
  DhcpLeasesService,
  DhcpScopesService,
  LeaseStateEnum,
} from '../../../../api-client';
import { AuthService } from '../../../../core/auth/auth.service';
import { NotificationService } from '../../../../shared/notification/notification.service';
import { DhcpLeaseListComponent } from './dhcp-lease-list.component';

function flushMicrotasks(): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, 0));
}

/**
 * These tests cover the DHCP Leases page: loading, the scope filter and paging, refresh, and
 * force-release with its permission check and confirmation. TestBed with spy-backed lease and
 * scope APIs, `AuthService` and `NotificationService`.
 */
describe('DhcpLeaseListComponent', () => {
  let leasesApiSpy: {
    apiDhcpLeasesGet: jasmine.Spy;
    apiDhcpLeasesIdReleasePost: jasmine.Spy;
    apiDhcpLeasesIdReservationPost: jasmine.Spy;
  };
  let scopesApiSpy: { apiDhcpScopesGet: jasmine.Spy };
  let authServiceSpy: { hasPermission: jasmine.Spy };
  let notificationSpy: { success: jasmine.Spy; error: jasmine.Spy };

  /** Creates the lease view with independent release and scope write permissions. */
  async function createComponent(
    canManage = true,
    canReserve = canManage,
    canReadScopes = canReserve,
  ) {
    leasesApiSpy = jasmine.createSpyObj('DhcpLeasesService', [
      'apiDhcpLeasesGet',
      'apiDhcpLeasesIdReleasePost',
      'apiDhcpLeasesIdReservationPost',
    ]);
    scopesApiSpy = jasmine.createSpyObj('DhcpScopesService', ['apiDhcpScopesGet']);
    authServiceSpy = jasmine.createSpyObj('AuthService', ['hasPermission']);
    authServiceSpy.hasPermission.and.callFake((permission: string) =>
      permission === 'dhcpleases:manage'
        ? canManage
        : permission === 'dhcpscopes:read'
          ? canReadScopes
          : canReserve,
    );
    notificationSpy = jasmine.createSpyObj('NotificationService', ['success', 'error']);

    scopesApiSpy.apiDhcpScopesGet.and.returnValue(
      of({ items: [{ id: 'scope-1', name: 'lan' }], skip: 0, take: 200, totalCount: 1 }),
    );
    leasesApiSpy.apiDhcpLeasesGet.and.returnValue(
      of({
        items: [
          {
            id: 'lease-1',
            protocolVersion: 'IPv4',
            scopeName: 'lan',
            clientIdentifier: 'aa:bb:cc:dd:ee:ff',
            ipAddress: '192.168.1.50',
            state: 'Active',
          },
        ],
        skip: 0,
        take: 25,
        totalCount: 1,
      }),
    );

    await TestBed.configureTestingModule({
      imports: [DhcpLeaseListComponent],
      providers: [
        provideRouter([]),
        { provide: DhcpLeasesService, useValue: leasesApiSpy },
        { provide: DhcpScopesService, useValue: scopesApiSpy },
        { provide: AuthService, useValue: authServiceSpy },
        { provide: NotificationService, useValue: notificationSpy },
      ],
    }).compileComponents();

    const fixture = TestBed.createComponent(DhcpLeaseListComponent);
    fixture.detectChanges();
    await flushMicrotasks();
    fixture.detectChanges();
    return fixture;
  }

  it('loads all-scopes leases on init with no scope filter', async () => {
    const fixture = await createComponent();

    expect(leasesApiSpy.apiDhcpLeasesGet).toHaveBeenCalledWith({
      scopeId: undefined,
      skip: 0,
      take: 25,
    });
    expect(fixture.componentInstance.leases().length).toBe(1);
  });

  it('search() re-issues the query with the current scope filter and resets to the first page', async () => {
    const fixture = await createComponent();
    fixture.componentInstance.pageIndex.set(2);
    fixture.componentInstance.filterForm.controls.scopeId.setValue('scope-1');

    await fixture.componentInstance.search();

    expect(leasesApiSpy.apiDhcpLeasesGet).toHaveBeenCalledWith({
      scopeId: 'scope-1',
      skip: 0,
      take: 25,
    });
    expect(fixture.componentInstance.pageIndex()).toBe(0);
  });

  it('refresh() reloads the current page without changing filters or position', async () => {
    const fixture = await createComponent();
    fixture.componentInstance.pageIndex.set(1);

    await fixture.componentInstance.refresh();

    expect(leasesApiSpy.apiDhcpLeasesGet).toHaveBeenCalledWith({
      scopeId: undefined,
      skip: 25,
      take: 25,
    });
  });

  it("shows the prefixLength column and carries a Prefix Delegation lease's own value through", async () => {
    leasesApiSpy = jasmine.createSpyObj('DhcpLeasesService', [
      'apiDhcpLeasesGet',
      'apiDhcpLeasesIdReleasePost',
      'apiDhcpLeasesIdReservationPost',
    ]);
    scopesApiSpy = jasmine.createSpyObj('DhcpScopesService', ['apiDhcpScopesGet']);
    authServiceSpy = jasmine.createSpyObj('AuthService', ['hasPermission']);
    authServiceSpy.hasPermission.and.returnValue(true);
    notificationSpy = jasmine.createSpyObj('NotificationService', ['success', 'error']);
    scopesApiSpy.apiDhcpScopesGet.and.returnValue(
      of({ items: [{ id: 'scope-1', name: 'prefixes' }], skip: 0, take: 200, totalCount: 1 }),
    );
    leasesApiSpy.apiDhcpLeasesGet.and.returnValue(
      of({
        items: [
          {
            id: 'lease-1',
            protocolVersion: 'IPv6',
            scopeName: 'prefixes',
            clientIdentifier: '00:01:00:01:aa:bb:cc:dd:ee:ff',
            ipAddress: '2001:db8:1234::',
            prefixLength: 60,
            state: 'Active',
          },
        ],
        skip: 0,
        take: 25,
        totalCount: 1,
      }),
    );

    await TestBed.configureTestingModule({
      imports: [DhcpLeaseListComponent],
      providers: [
        provideRouter([]),
        { provide: DhcpLeasesService, useValue: leasesApiSpy },
        { provide: DhcpScopesService, useValue: scopesApiSpy },
        { provide: AuthService, useValue: authServiceSpy },
        { provide: NotificationService, useValue: notificationSpy },
      ],
    }).compileComponents();

    const fixture = TestBed.createComponent(DhcpLeaseListComponent);
    fixture.detectChanges();
    await flushMicrotasks();
    fixture.detectChanges();

    expect(fixture.componentInstance.displayedColumns).toContain('prefixLength');
    expect(fixture.componentInstance.leases()[0].prefixLength).toBe(60);
  });

  it('hides the release button entirely for a session lacking dhcpleases:manage', async () => {
    const fixture = await createComponent(false);

    expect(fixture.componentInstance.canManage).toBe(false);
    const releaseButtons = fixture.nativeElement.querySelectorAll(
      'button[aria-label^="Release lease"]',
    );
    expect(releaseButtons.length).toBe(0);
  });

  it('reserves an active address after confirmation and links to the reservation', async () => {
    const fixture = await createComponent(false, true);
    const page: HTMLElement = fixture.nativeElement;
    expect(page.querySelector('button[aria-label^="Release "]')).toBeNull();
    leasesApiSpy.apiDhcpLeasesIdReservationPost.and.returnValue(
      of({ id: 'reservation-1', scopeId: 'scope-1' }),
    );
    const button = page.querySelector<HTMLButtonElement>('button[aria-label^="Reserve "]');

    expect(button).withContext('The active address can be reserved').not.toBeNull();
    if (!button) return;
    button.click();
    expect(leasesApiSpy.apiDhcpLeasesIdReservationPost).not.toHaveBeenCalled();
    expect(fixture.componentInstance.confirmDialogData()?.message).toContain('192.168.1.50');

    fixture.componentInstance.onConfirmDialogResolved(true);
    await flushMicrotasks();
    fixture.detectChanges();

    expect(leasesApiSpy.apiDhcpLeasesIdReservationPost).toHaveBeenCalledOnceWith({ id: 'lease-1' });
    expect(page.querySelector('a[href="/dhcp-scopes/scope-1/reservations/reservation-1/edit"]'))
      .withContext('The created reservation can be opened')
      .not.toBeNull();
  });

  it('offers Reserve without requesting a scope list when scope read is absent', async () => {
    const fixture = await createComponent(false, true, false);
    const page: HTMLElement = fixture.nativeElement;
    expect(scopesApiSpy.apiDhcpScopesGet).not.toHaveBeenCalled();
    expect(page.querySelector('#dhcp-lease-scope-filter')).toBeNull();
    expect(page.querySelector('button[aria-label^="Reserve "]')).not.toBeNull();
  });

  it('hides Reserve when the user only has lease management permission', async () => {
    const fixture = await createComponent(true, false);
    const page: HTMLElement = fixture.nativeElement;
    expect(page.querySelector('button[aria-label^="Reserve "]')).toBeNull();
  });

  it('hides Reserve for prefix delegation, declined and expired leases', async () => {
    const fixture = await createComponent();
    const component = fixture.componentInstance;
    const active = component.leases()[0];
    const unavailable: DhcpLeaseDetail[] = [
      { ...active, id: 'prefix', prefixLength: 60 },
      { ...active, id: 'decline', clientIdentifier: 'declined:192.168.1.50' },
      { ...active, id: 'stale', leaseExpiresAtUtc: '2000-01-01T00:00:00Z' },
    ];
    component.leases.set(unavailable);
    fixture.detectChanges();

    const page: HTMLElement = fixture.nativeElement;
    expect(page.querySelector('button[aria-label^="Reserve "]')).toBeNull();
  });

  it('leaves the lease unchanged when the operator cancels reservation', async () => {
    const fixture = await createComponent();
    const component = fixture.componentInstance;
    const pending = component.reserve(component.leases()[0]);
    component.onConfirmDialogResolved(false);
    await pending;

    expect(leasesApiSpy.apiDhcpLeasesIdReservationPost).not.toHaveBeenCalled();
    expect(component.createdReservations().size).toBe(0);
  });

  for (const status of [401, 403, 409]) {
    it(`reports status ${status} from the reservation endpoint and clears the pending action`, async () => {
      const fixture = await createComponent();
      const component = fixture.componentInstance;
      leasesApiSpy.apiDhcpLeasesIdReservationPost.and.returnValue(
        throwError(() => new HttpErrorResponse({ status })),
      );

      const pending = component.reserve(component.leases()[0]);
      component.onConfirmDialogResolved(true);
      await pending;

      expect(notificationSpy.error).toHaveBeenCalled();
      expect(component.reservingLeaseId()).toBeNull();
      expect(component.createdReservations().size).toBe(0);
    });
  }

  it('release() confirms first, then calls the release endpoint and replaces the lease row', async () => {
    const fixture = await createComponent();
    leasesApiSpy.apiDhcpLeasesIdReleasePost.and.returnValue(
      of({
        id: 'lease-1',
        protocolVersion: 'IPv4',
        scopeName: 'lan',
        clientIdentifier: 'aa:bb:cc:dd:ee:ff',
        ipAddress: '192.168.1.50',
        state: 'Released',
      }),
    );

    const releasePromise = fixture.componentInstance.release(fixture.componentInstance.leases()[0]);
    await flushMicrotasks();
    expect(leasesApiSpy.apiDhcpLeasesIdReleasePost).not.toHaveBeenCalled();
    expect(fixture.componentInstance.confirmDialogVisible()).toBe(true);

    fixture.componentInstance.onConfirmDialogResolved(true);
    await releasePromise;

    expect(leasesApiSpy.apiDhcpLeasesIdReleasePost).toHaveBeenCalledWith({ id: 'lease-1' });
    expect(fixture.componentInstance.leases()[0].state).toBe(LeaseStateEnum.Released);
    expect(notificationSpy.success).toHaveBeenCalled();
  });

  it('release() does nothing further when the operator dismisses the confirmation dialog', async () => {
    const fixture = await createComponent();

    const releasePromise = fixture.componentInstance.release(fixture.componentInstance.leases()[0]);
    await flushMicrotasks();
    fixture.componentInstance.onConfirmDialogResolved(false);
    await releasePromise;

    expect(leasesApiSpy.apiDhcpLeasesIdReleasePost).not.toHaveBeenCalled();
  });

  it('release() reports an error via the notification service when the endpoint fails', async () => {
    const fixture = await createComponent();
    leasesApiSpy.apiDhcpLeasesIdReleasePost.and.returnValue(throwError(() => new Error('boom')));

    const releasePromise = fixture.componentInstance.release(fixture.componentInstance.leases()[0]);
    await flushMicrotasks();
    fixture.componentInstance.onConfirmDialogResolved(true);
    await releasePromise;

    expect(notificationSpy.error).toHaveBeenCalled();
  });

  describe('a declined address', () => {
    const declinedLease = {
      id: 'lease-2',
      protocolVersion: 'IPv4',
      scopeName: 'lan',
      clientIdentifier: 'declined:192.168.1.77',
      ipAddress: '192.168.1.77',
      state: 'Expired',
      leaseExpiresAtUtc: '2030-01-02T03:04:05Z',
    };

    it('shows a "Declined address" badge and the quarantine end instead of the raw key', async () => {
      const fixture = await createComponent();
      fixture.componentInstance.leases.set([declinedLease as never]);
      fixture.detectChanges();

      const text = (fixture.nativeElement as HTMLElement).textContent;
      expect(text).toContain('Declined address');
      expect(text).toContain('Quarantine ends');
      expect(text).not.toContain('declined:192.168.1.77');
    });

    it('release() words the confirmation as ending the quarantine early', async () => {
      const fixture = await createComponent();

      const pending = fixture.componentInstance.release(declinedLease as never);
      const data = fixture.componentInstance.confirmDialogData();
      fixture.componentInstance.onConfirmDialogResolved(false);
      await pending;

      expect(data?.title).toBe('End this quarantine early?');
      expect(data?.message).toContain('192.168.1.77');
      expect(data?.message).not.toContain('declined:');
    });

    it('release() keeps the disconnect wording for an ordinary lease', async () => {
      const fixture = await createComponent();

      const pending = fixture.componentInstance.release(fixture.componentInstance.leases()[0]);
      const data = fixture.componentInstance.confirmDialogData();
      fixture.componentInstance.onConfirmDialogResolved(false);
      await pending;

      expect(data?.title).toBe('Force-release this lease?');
    });
  });
});
