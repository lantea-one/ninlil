import type { Mock } from 'vitest';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import { ZonesService, ZoneTypeEnum } from '../../../api-client';
import { NotificationService } from '../../../shared/notification/notification.service';
import { ZoneListComponent } from './zone-list.component';
import { AuthService } from '../../../core/auth/auth.service';

function flushMicrotasks(): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, 0));
}

/**
 * These tests cover the zone list: loading a page, the enable/disable toggle, the confirmed delete
 * and which actions a user without `zones:write` sees. They use TestBed with spy-backed
 * `ZonesService` and `NotificationService` and a stubbed `AuthService.hasPermission`.
 */
describe('ZoneListComponent', () => {
  // The permissions the signed-in test user lacks; it holds every other one, so each test sees
  // the page as an administrator would unless it denies something first.
  let deniedPermissions: string[] = [];
  beforeEach(() => (deniedPermissions = []));

  let zonesApiSpy: {
    apiZonesGet: Mock;
    apiZonesIdPatch: Mock;
    apiZonesIdDelete: Mock;
  };
  let notificationSpy: { success: Mock; error: Mock };

  /** This helper creates the list with one zone, whose fields the caller can override. */
  async function createComponent(zoneOverrides: Record<string, unknown> = {}, restricted = false) {
    zonesApiSpy = { apiZonesGet: vi.fn(), apiZonesIdPatch: vi.fn(), apiZonesIdDelete: vi.fn() };
    notificationSpy = { success: vi.fn(), error: vi.fn() };

    zonesApiSpy.apiZonesGet.mockReturnValue(
      of({
        items: [
          {
            id: 'zone-1',
            name: 'example.com',
            type: ZoneTypeEnum.Primary,
            isDnssecSigned: false,
            isDisabled: false,
            ...zoneOverrides,
          },
        ],
        skip: 0,
        take: 25,
        totalCount: 1,
      }),
    );

    await TestBed.configureTestingModule({
      imports: [ZoneListComponent],
      providers: [
        // The template's RouterLink needs a Router and ActivatedRoute.
        provideRouter([]),
        { provide: ZonesService, useValue: zonesApiSpy },
        { provide: NotificationService, useValue: notificationSpy },
      ],
    }).compileComponents();

    vi.spyOn(TestBed.inject(AuthService), 'hasPermission').mockImplementation(
      (permission: string) => !deniedPermissions.includes(permission),
    );
    if (restricted) {
      TestBed.inject(AuthService).applySsoAccessToken(
        `x.${btoa(JSON.stringify({ 'https://ninlil.one/claims/zones-restricted': 'true' }))}.x`,
      );
    }
    const fixture = TestBed.createComponent(ZoneListComponent);
    fixture.detectChanges();
    await flushMicrotasks();
    fixture.detectChanges();
    return fixture;
  }

  it('hides create from file without zone write permission', async () => {
    deniedPermissions = ['zones:write'];
    const fixture = await createComponent();
    expect(fixture.nativeElement.querySelector('#zone-create-from-file')).toBeNull();
  });

  it('offers new, edit and delete, and an enabled status toggle, to a user with zones:write', async () => {
    const fixture = await createComponent();
    const element: HTMLElement = fixture.nativeElement;

    expect(element.querySelector('a[href="/zones/new"]')).not.toBeNull();
    expect(element.querySelector('a[href="/zones/zone-1/edit"]')).not.toBeNull();
    expect(element.querySelector('[aria-label="Delete zone"]')).not.toBeNull();
    expect(element.querySelector<HTMLButtonElement>('td button')?.disabled).toBe(false);
  });

  it('scrolls the table sideways inside its card on a narrow screen', async () => {
    const fixture = await createComponent();
    const element: HTMLElement = fixture.nativeElement;

    // CoreUI adds this wrapper only when `[responsive]="true"` reaches the table.
    expect(element.querySelector('.table-responsive > table')).not.toBeNull();
  });

  it('shows the signed lock for a signed zone that is served signed', async () => {
    const fixture = await createComponent({ isDnssecSigned: true, dnssecServedUnsigned: false });

    // The icon registry is empty in tests, so the lock variants are told apart by class.
    expect(
      (fixture.nativeElement as HTMLElement).querySelector('.dnssec-cell .dnssec-signed'),
    ).not.toBeNull();
    expect(
      (fixture.nativeElement as HTMLElement).querySelector('.dnssec-unsigned-warning'),
    ).toBeNull();
  });

  it('shows a warning icon for a zone marked signed but currently served unsigned', async () => {
    const fixture = await createComponent({ isDnssecSigned: true, dnssecServedUnsigned: true });
    const element: HTMLElement = fixture.nativeElement;

    const icon = element.querySelector('.dnssec-unsigned-warning');
    expect(icon).not.toBeNull();
    expect(icon?.getAttribute('name')).toBe('cilWarning');
  });

  it('shows the unlocked icon, not a warning, for a zone that is not signed', async () => {
    const fixture = await createComponent({ isDnssecSigned: false, dnssecServedUnsigned: false });
    const element: HTMLElement = fixture.nativeElement;

    expect(element.querySelector('.dnssec-cell .dnssec-not-signed')).not.toBeNull();
    expect(element.querySelector('.dnssec-unsigned-warning')).toBeNull();
  });

  it('hides new, edit and delete, and disables the status toggle, without zones:write', async () => {
    deniedPermissions = ['zones:write'];
    const fixture = await createComponent();
    const element: HTMLElement = fixture.nativeElement;

    expect(element.querySelector('a[href="/zones/new"]')).toBeNull();
    expect(element.querySelector('a[href="/zones/zone-1/edit"]')).toBeNull();
    expect(element.querySelector('[aria-label="Delete zone"]')).toBeNull();
    // The status stays visible: it is also the zone's only enabled/disabled indicator.
    expect(element.querySelector<HTMLButtonElement>('td button')?.textContent).toContain('Enabled');
    expect(element.querySelector<HTMLButtonElement>('td button')?.disabled).toBe(true);
    // Read-only navigation to the zone's records is still offered.
    expect(element.querySelector('a[href="/zones/zone-1/records"]')).not.toBeNull();
  });

  it('loads the first page of zones on init', async () => {
    const fixture = await createComponent();

    expect(zonesApiSpy.apiZonesGet).toHaveBeenCalledWith({ skip: 0, take: 25 });
    expect(fixture.componentInstance.zones().length).toBe(1);
    expect(fixture.componentInstance.totalCount()).toBe(1);
    expect(fixture.componentInstance.loading()).toBe(false);
  });

  it('onPageChange() requests the correctly offset skip/take, per the chosen page size', async () => {
    const fixture = await createComponent();

    await fixture.componentInstance.onPageChange({ pageIndex: 2, pageSize: 10 });

    expect(zonesApiSpy.apiZonesGet).toHaveBeenCalledWith({ skip: 20, take: 10 });
  });

  it('toggleDisabled() sends a single-field merge patch, then reloads the page', async () => {
    const fixture = await createComponent();
    zonesApiSpy.apiZonesIdPatch.mockReturnValue(of(undefined));

    await fixture.componentInstance.toggleDisabled(fixture.componentInstance.zones()[0]);

    expect(zonesApiSpy.apiZonesIdPatch).toHaveBeenCalledWith({
      id: 'zone-1',
      body: { isDisabled: true },
    });
    expect(zonesApiSpy.apiZonesGet).toHaveBeenCalledTimes(2);
    expect(notificationSpy.success).toHaveBeenCalled();
  });

  it('deleteZone() does nothing when the confirmation dialog is dismissed', async () => {
    const fixture = await createComponent();

    const deletePromise = fixture.componentInstance.deleteZone(
      fixture.componentInstance.zones()[0],
    );
    expect(fixture.componentInstance.confirmDialogVisible()).toBe(true);
    fixture.componentInstance.onConfirmDialogResolved(false);
    await deletePromise;

    expect(fixture.componentInstance.confirmDialogVisible()).toBe(false);
    expect(zonesApiSpy.apiZonesIdDelete).not.toHaveBeenCalled();
  });

  it('deleteZone() deletes and reloads the page once the confirmation dialog is accepted', async () => {
    const fixture = await createComponent();
    zonesApiSpy.apiZonesIdDelete.mockReturnValue(of(undefined));

    const deletePromise = fixture.componentInstance.deleteZone(
      fixture.componentInstance.zones()[0],
    );
    fixture.componentInstance.onConfirmDialogResolved(true);
    await deletePromise;

    expect(zonesApiSpy.apiZonesIdDelete).toHaveBeenCalledWith({ id: 'zone-1' });
    expect(notificationSpy.success).toHaveBeenCalled();
    expect(zonesApiSpy.apiZonesGet).toHaveBeenCalledTimes(2);
  });

  it('shows an error notification, without navigating away, when delete fails', async () => {
    const { HttpErrorResponse } = await import('@angular/common/http');
    const fixture = await createComponent();
    zonesApiSpy.apiZonesIdDelete.mockReturnValue(
      throwError(() => new HttpErrorResponse({ status: 409, error: 'in use' })),
    );

    const deletePromise = fixture.componentInstance.deleteZone(
      fixture.componentInstance.zones()[0],
    );
    fixture.componentInstance.onConfirmDialogResolved(true);
    await deletePromise;

    expect(notificationSpy.error).toHaveBeenCalledWith('in use');
  });

  it('hides all creation actions for a zone-restricted editor and keeps the edit links', async () => {
    const fixture = await createComponent({}, true);
    const element: HTMLElement = fixture.nativeElement;

    expect(element.querySelector('a[href="/zones/new"]')).toBeNull();
    expect(element.querySelector('a[href="/zones/new-active-directory"]')).toBeNull();
    expect(element.querySelector('#zone-create-from-file')).toBeNull();
    expect(element.querySelector('a[href="/zones/zone-1/edit"]')).not.toBeNull();
  });
  it.each([ZoneTypeEnum.Catalog, ZoneTypeEnum.SecondaryCatalog])(
    'keeps %s zone rows read-only for restricted editors',
    async (type) => {
      const fixture = await createComponent({ type }, true);
      const root: HTMLElement = fixture.nativeElement;

      expect(root.querySelector('[aria-label="Manage records"]')).not.toBeNull();
      expect(root.querySelector('[aria-label="Manage DNSSEC keys"]')).not.toBeNull();
      expect(root.querySelector('[aria-label="Edit zone"]')).toBeNull();
      expect(root.querySelector('[aria-label="Delete zone"]')).toBeNull();
      expect(root.querySelector<HTMLButtonElement>('td button')?.disabled).toBe(true);
    },
  );
});
