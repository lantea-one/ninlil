import type { Mock } from 'vitest';
import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import {
  SmtpSettingsService as SmtpSettingsApiService,
  TransportSettingsService as TransportSettingsApiService,
  UsersService as UsersApiService,
  ZonesService as ZonesApiService,
} from '../../../api-client';
import { AuthService } from '../../../core/auth/auth.service';
import { GettingStartedChecklistService } from './getting-started-checklist.service';

/**
 * These tests cover each checklist row's completion rule, leaving out rows without permission,
 * and a failed check marking only its row incomplete. TestBed with spy-backed API services and a
 * fake `AuthService`.
 */
describe('GettingStartedChecklistService', () => {
  let service: GettingStartedChecklistService;
  let authServiceSpy: { hasPermission: Mock };
  let zonesApiSpy: { apiZonesGet: Mock };
  let usersApiSpy: { apiUsersGet: Mock };
  let transportSettingsApiSpy: {
    apiTransportSettingsDnsOverTlsGet: Mock;
    apiTransportSettingsDnsOverHttpsGet: Mock;
    apiTransportSettingsDnsOverQuicGet: Mock;
    apiTransportSettingsDnscryptGet: Mock;
  };
  let smtpSettingsApiSpy: { apiSmtpSettingsGet: Mock };

  /** Grants all four of the checklist's permissions unless a test overrides it. */
  function allowAllPermissions(): void {
    authServiceSpy.hasPermission.mockReturnValue(true);
  }

  /** Makes every transport GET report `enable: false` unless a test overrides one. */
  function stubAllTransportsDisabled(): void {
    transportSettingsApiSpy.apiTransportSettingsDnsOverTlsGet.mockReturnValue(
      of({ enable: false }),
    );
    transportSettingsApiSpy.apiTransportSettingsDnsOverHttpsGet.mockReturnValue(
      of({ enable: false }),
    );
    transportSettingsApiSpy.apiTransportSettingsDnsOverQuicGet.mockReturnValue(
      of({ enable: false }),
    );
    transportSettingsApiSpy.apiTransportSettingsDnscryptGet.mockReturnValue(of({ enable: false }));
  }

  beforeEach(() => {
    authServiceSpy = { hasPermission: vi.fn() };
    zonesApiSpy = { apiZonesGet: vi.fn() };
    usersApiSpy = { apiUsersGet: vi.fn() };
    transportSettingsApiSpy = {
      apiTransportSettingsDnsOverTlsGet: vi.fn(),
      apiTransportSettingsDnsOverHttpsGet: vi.fn(),
      apiTransportSettingsDnsOverQuicGet: vi.fn(),
      apiTransportSettingsDnscryptGet: vi.fn(),
    };
    smtpSettingsApiSpy = { apiSmtpSettingsGet: vi.fn() };

    TestBed.configureTestingModule({
      providers: [
        GettingStartedChecklistService,
        { provide: AuthService, useValue: authServiceSpy },
        { provide: ZonesApiService, useValue: zonesApiSpy },
        { provide: UsersApiService, useValue: usersApiSpy },
        { provide: TransportSettingsApiService, useValue: transportSettingsApiSpy },
        { provide: SmtpSettingsApiService, useValue: smtpSettingsApiSpy },
      ],
    });

    service = TestBed.inject(GettingStartedChecklistService);
  });

  it('omits a row entirely when the session lacks its underlying permission', async () => {
    authServiceSpy.hasPermission.mockReturnValue(false);

    const items = await service.fetchItems();

    expect(items).toEqual([]);
    expect(zonesApiSpy.apiZonesGet).not.toHaveBeenCalled();
  });

  it('marks "Add your first zone" complete once the zone count is above 0, linking to /zones', async () => {
    allowAllPermissions();
    zonesApiSpy.apiZonesGet.mockReturnValue(of({ totalCount: 1 }));
    usersApiSpy.apiUsersGet.mockReturnValue(of({ totalCount: 1 }));
    stubAllTransportsDisabled();
    smtpSettingsApiSpy.apiSmtpSettingsGet.mockReturnValue(of({ smtpHost: null }));

    const items = await service.fetchItems();

    const zoneItem = items.find((item) => item.id === 'add-zone');
    expect(zoneItem).toEqual({
      id: 'add-zone',
      label: 'Add your first zone',
      complete: true,
      routerLink: '/zones',
    });
    expect(zonesApiSpy.apiZonesGet).toHaveBeenCalledWith({ skip: 0, take: 1 });
  });

  it('leaves "Add your first zone" incomplete when the zone count is 0', async () => {
    allowAllPermissions();
    zonesApiSpy.apiZonesGet.mockReturnValue(of({ totalCount: 0 }));
    usersApiSpy.apiUsersGet.mockReturnValue(of({ totalCount: 1 }));
    stubAllTransportsDisabled();
    smtpSettingsApiSpy.apiSmtpSettingsGet.mockReturnValue(of({ smtpHost: null }));

    const items = await service.fetchItems();

    expect(items.find((item) => item.id === 'add-zone')?.complete).toBe(false);
  });

  it('requires more than 1 user (not just the bootstrap admin) for "Create a non-admin user"', async () => {
    allowAllPermissions();
    zonesApiSpy.apiZonesGet.mockReturnValue(of({ totalCount: 0 }));
    stubAllTransportsDisabled();
    smtpSettingsApiSpy.apiSmtpSettingsGet.mockReturnValue(of({ smtpHost: null }));

    usersApiSpy.apiUsersGet.mockReturnValue(of({ totalCount: 1 }));
    let items = await service.fetchItems();
    expect(items.find((item) => item.id === 'create-user')?.complete).toBe(false);

    usersApiSpy.apiUsersGet.mockReturnValue(of({ totalCount: 2 }));
    items = await service.fetchItems();
    expect(items.find((item) => item.id === 'create-user')?.complete).toBe(true);
  });

  it('marks "Enable a DNS transport beyond Plain DNS" complete when any one of DoT/DoH/DoQ/DNSCrypt is enabled', async () => {
    allowAllPermissions();
    zonesApiSpy.apiZonesGet.mockReturnValue(of({ totalCount: 0 }));
    usersApiSpy.apiUsersGet.mockReturnValue(of({ totalCount: 1 }));
    smtpSettingsApiSpy.apiSmtpSettingsGet.mockReturnValue(of({ smtpHost: null }));

    stubAllTransportsDisabled();
    transportSettingsApiSpy.apiTransportSettingsDnsOverHttpsGet.mockReturnValue(
      of({ enable: true }),
    );

    const items = await service.fetchItems();

    const transportItem = items.find((item) => item.id === 'enable-transport');
    expect(transportItem?.complete).toBe(true);
    expect(transportItem?.routerLink).toBe('/settings/transports');
  });

  it('leaves "Enable a DNS transport beyond Plain DNS" incomplete when every transport is disabled', async () => {
    allowAllPermissions();
    zonesApiSpy.apiZonesGet.mockReturnValue(of({ totalCount: 0 }));
    usersApiSpy.apiUsersGet.mockReturnValue(of({ totalCount: 1 }));
    smtpSettingsApiSpy.apiSmtpSettingsGet.mockReturnValue(of({ smtpHost: null }));
    stubAllTransportsDisabled();

    const items = await service.fetchItems();

    expect(items.find((item) => item.id === 'enable-transport')?.complete).toBe(false);
  });

  it('marks "Configure SMTP for password-reset e-mails" complete once smtpHost is a non-blank value', async () => {
    allowAllPermissions();
    zonesApiSpy.apiZonesGet.mockReturnValue(of({ totalCount: 0 }));
    usersApiSpy.apiUsersGet.mockReturnValue(of({ totalCount: 1 }));
    stubAllTransportsDisabled();

    smtpSettingsApiSpy.apiSmtpSettingsGet.mockReturnValue(of({ smtpHost: 'smtp.example.com' }));
    let items = await service.fetchItems();
    expect(items.find((item) => item.id === 'configure-smtp')?.complete).toBe(true);

    smtpSettingsApiSpy.apiSmtpSettingsGet.mockReturnValue(of({ smtpHost: '   ' }));
    items = await service.fetchItems();
    expect(items.find((item) => item.id === 'configure-smtp')?.complete).toBe(false);

    smtpSettingsApiSpy.apiSmtpSettingsGet.mockReturnValue(of({ smtpHost: null }));
    items = await service.fetchItems();
    expect(items.find((item) => item.id === 'configure-smtp')?.complete).toBe(false);
  });

  it('marks a row incomplete, rather than rejecting the whole batch, when its own request fails', async () => {
    allowAllPermissions();
    zonesApiSpy.apiZonesGet.mockReturnValue(throwError(() => new Error('403 Forbidden')));
    usersApiSpy.apiUsersGet.mockReturnValue(of({ totalCount: 5 }));
    stubAllTransportsDisabled();
    smtpSettingsApiSpy.apiSmtpSettingsGet.mockReturnValue(of({ smtpHost: null }));

    const items = await service.fetchItems();

    expect(items.find((item) => item.id === 'add-zone')?.complete).toBe(false);
    expect(items.find((item) => item.id === 'create-user')?.complete).toBe(true);
  });
});
