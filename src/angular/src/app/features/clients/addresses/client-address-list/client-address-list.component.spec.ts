import type { Mock } from 'vitest';
import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import {
  ClientAddressDetail,
  ClientAddressesService,
  ClientsService,
  InternetProtocolVersionEnum,
} from '../../../../api-client';
import { AuthService } from '../../../../core/auth/auth.service';
import { NotificationService } from '../../../../shared/notification/notification.service';
import { ClientAddressListComponent } from './client-address-list.component';

function flushMicrotasks(): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, 0));
}

const IPV4_ADDRESS: ClientAddressDetail = {
  id: 'address-4',
  clientId: 'client-1',
  clientIdentifier: 'b8:27:eb:12:34:56',
  protocolVersion: InternetProtocolVersionEnum.IPv4,
  address: '192.0.2.42',
  firstSeenUtc: '2026-09-10T09:00:00Z',
  // The specs may run long after this file loads. Each read measures from the moment the test builds its component. The
  // component reads its clock right after this getter, so exactly two minutes sits on the rounding
  // boundary. The extra 30 seconds keep the result at "2 min ago" whichever read comes first, and
  // if the clock steps back between the two.
  get lastSeenUtc(): string {
    return new Date(Date.now() - 2 * 60_000 - 30_000).toISOString();
  },
  macAddress: 'b8:27:eb:12:34:56',
  vendor: 'Raspberry Pi Foundation',
};

const IPV6_ADDRESS: ClientAddressDetail = {
  id: 'address-6',
  clientId: 'client-1',
  clientIdentifier: '00:03:00:01:b8:27:eb:12:34:56',
  protocolVersion: InternetProtocolVersionEnum.IPv6,
  address: null,
  firstSeenUtc: '2026-09-11T09:00:00Z',
  lastSeenUtc: null,
  macAddress: 'b8:27:eb:12:34:56',
  vendor: 'Raspberry Pi Foundation',
};

/**
 * These tests cover a client's identifiers page: the rows, adding (trimmed) and removing with
 * confirmation, backend refusals, and hiding write controls without `clients:write`. TestBed with
 * spy-backed API services and a fake `AuthService`.
 */
describe('ClientAddressListComponent', () => {
  let addressesApiSpy: {
    apiClientsClientIdAddressesGet: Mock;
    apiClientsClientIdAddressesPost: Mock;
    apiClientsClientIdAddressesIdDelete: Mock;
  };
  let clientsApiSpy: { apiClientsIdGet: Mock };
  let notificationSpy: { success: Mock; error: Mock };

  async function createComponent(
    addresses: ClientAddressDetail[] = [IPV4_ADDRESS, IPV6_ADDRESS],
    canWrite = true,
  ) {
    addressesApiSpy = {
      apiClientsClientIdAddressesGet: vi.fn(),
      apiClientsClientIdAddressesPost: vi.fn(),
      apiClientsClientIdAddressesIdDelete: vi.fn(),
    };
    clientsApiSpy = { apiClientsIdGet: vi.fn() };
    notificationSpy = { success: vi.fn(), error: vi.fn() };
    const authServiceSpy = { hasPermission: vi.fn() };
    authServiceSpy.hasPermission.mockReturnValue(canWrite);

    addressesApiSpy.apiClientsClientIdAddressesGet.mockReturnValue(
      of({ items: addresses, skip: 0, take: 100, totalCount: addresses.length }),
    );
    clientsApiSpy.apiClientsIdGet.mockReturnValue(
      of({ id: 'client-1', displayName: 'Living Room TV', addresses }),
    );

    await TestBed.configureTestingModule({
      imports: [ClientAddressListComponent],
      providers: [
        provideRouter([]),
        {
          provide: ActivatedRoute,
          useValue: { snapshot: { paramMap: convertToParamMap({ clientId: 'client-1' }) } },
        },
        { provide: ClientAddressesService, useValue: addressesApiSpy },
        { provide: ClientsService, useValue: clientsApiSpy },
        { provide: AuthService, useValue: authServiceSpy },
        { provide: NotificationService, useValue: notificationSpy },
      ],
    }).compileComponents();

    const fixture = TestBed.createComponent(ClientAddressListComponent);
    fixture.detectChanges();
    await flushMicrotasks();
    fixture.detectChanges();
    return fixture;
  }

  it("lists every one of the device's identifiers with its vendor and sightings", async () => {
    const fixture = await createComponent();
    const text: string = fixture.nativeElement.textContent;

    expect(addressesApiSpy.apiClientsClientIdAddressesGet).toHaveBeenCalledWith({
      clientId: 'client-1',
      skip: 0,
      take: 100,
    });
    expect(fixture.componentInstance.clientLabel()).toBe('Living Room TV');
    expect(text).toContain('b8:27:eb:12:34:56');
    expect(text).toContain('00:03:00:01:b8:27:eb:12:34:56');
    expect(text).toContain('192.0.2.42');
    expect(text).toContain('Raspberry Pi Foundation');
    expect(text).toContain('Last 2 min ago');
    expect(text).toContain('Never seen');
  });

  it('adds an identifier with a trimmed value, then reloads and clears the form', async () => {
    const fixture = await createComponent();
    addressesApiSpy.apiClientsClientIdAddressesPost.mockReturnValue(of(IPV6_ADDRESS));
    const component = fixture.componentInstance;
    component.form.setValue({
      clientIdentifier: '  00:03:00:01:aa:bb:cc:dd:ee:ff  ',
      protocolVersion: InternetProtocolVersionEnum.IPv6,
    });

    await component.addAddress();

    expect(addressesApiSpy.apiClientsClientIdAddressesPost).toHaveBeenCalledWith({
      clientId: 'client-1',
      body: {
        clientIdentifier: '00:03:00:01:aa:bb:cc:dd:ee:ff',
        protocolVersion: 'IPv6',
      },
    });
    expect(notificationSpy.success).toHaveBeenCalled();
    expect(addressesApiSpy.apiClientsClientIdAddressesGet).toHaveBeenCalledTimes(2);
    expect(component.form.controls.clientIdentifier.value).toBe('');
  });

  it('does not submit an empty identifier', async () => {
    const fixture = await createComponent();

    await fixture.componentInstance.addAddress();

    expect(addressesApiSpy.apiClientsClientIdAddressesPost).not.toHaveBeenCalled();
  });

  it("shows the server's own refusal of a duplicate identifier", async () => {
    const fixture = await createComponent();
    addressesApiSpy.apiClientsClientIdAddressesPost.mockReturnValue(
      throwError(() => new HttpErrorResponse({ status: 409, error: 'already registered' })),
    );
    fixture.componentInstance.form.controls.clientIdentifier.setValue('b8:27:eb:12:34:56');

    await fixture.componentInstance.addAddress();

    expect(notificationSpy.error).toHaveBeenCalledWith('already registered');
  });

  it('removes an identifier once the confirmation is accepted', async () => {
    const fixture = await createComponent();
    addressesApiSpy.apiClientsClientIdAddressesIdDelete.mockReturnValue(of(undefined));

    const removal = fixture.componentInstance.removeAddress(IPV6_ADDRESS);
    fixture.componentInstance.onConfirmDialogResolved(true);
    await removal;

    expect(addressesApiSpy.apiClientsClientIdAddressesIdDelete).toHaveBeenCalledWith({
      clientId: 'client-1',
      id: 'address-6',
    });
  });

  it("disables removing a device's last identifier", async () => {
    const fixture = await createComponent([IPV4_ADDRESS]);
    const remove: HTMLButtonElement = fixture.nativeElement.querySelector(
      '[data-testid="remove-address"]',
    );

    expect(remove.disabled).toBe(true);
  });

  it('hides the add form and remove actions without clients:write', async () => {
    const fixture = await createComponent(undefined, false);

    expect(fixture.nativeElement.querySelector('form')).toBeNull();
    expect(fixture.nativeElement.querySelector('[data-testid="remove-address"]')).toBeNull();
  });

  it('does not submit an identifier in no accepted form, and accepts every accepted spelling', async () => {
    const fixture = await createComponent();
    const form = fixture.componentInstance.form;
    form.patchValue({ clientIdentifier: 'zz:bb' });

    expect(form.controls.clientIdentifier.hasError('clientIdentifier')).toBe(true);
    await fixture.componentInstance.addAddress();
    expect(addressesApiSpy.apiClientsClientIdAddressesPost).not.toHaveBeenCalled();

    for (const value of [
      'AA:BB:CC:DD:EE:FF',
      'aa-bb-cc-dd-ee-ff',
      'aabb.ccdd.eeff',
      'aabbccddeeff',
    ]) {
      form.patchValue({ clientIdentifier: value });
      expect(form.controls.clientIdentifier.valid, value).toBe(true);
    }
  });
});
