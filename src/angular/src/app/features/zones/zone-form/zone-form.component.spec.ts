import type { Mock } from 'vitest';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import { HttpErrorResponse } from '@angular/common/http';
import {
  CloudProviderCredentialsService,
  DnssecAlgorithmEnum,
  TsigKeysService,
  ZonesService,
  ZoneTypeEnum,
} from '../../../api-client';
import { SIGNING_PROHIBITED_DNSSEC_ALGORITHMS } from '../dnssec-keys/dnssec-key.model';
import { NotificationService } from '../../../shared/notification/notification.service';
import { ZoneFormComponent } from './zone-form.component';
import { AuthService } from '../../../core/auth/auth.service';

function flushMicrotasks(): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, 0));
}

/**
 * These tests cover the zone create and edit form: field validation, the type-dependent sections,
 * the request save() builds, the TSIG key and cloud credential pickers (including missing
 * permissions and failed loads), catalog membership and on-demand CAA/PTR reconciliation. They use
 * TestBed with spy-backed API services, a stubbed ActivatedRoute for the `zoneId` parameter and a
 * stubbed `AuthService.hasPermission`.
 */
describe('ZoneFormComponent', () => {
  // The permissions the signed-in test user lacks; it holds every other one, so each test sees
  // the page as an administrator would unless it denies something first.
  let deniedPermissions: string[] = [];
  beforeEach(() => (deniedPermissions = []));

  let zonesApiSpy: {
    apiZonesIdGet: Mock;
    apiZonesPost: Mock;
    apiZonesIdPut: Mock;
    apiZonesGet: Mock;
    apiZonesIdCatalogMembersGet: Mock;
    apiZonesIdCatalogMembershipPost: Mock;
    apiZonesIdCatalogMembershipDelete: Mock;
    apiZonesIdReconcileCaaPost: Mock;
    apiZonesIdReconcilePtrPost: Mock;
  };
  let tsigKeysApiSpy: { apiTsigKeysGet: Mock };
  let cloudCredentialsApiSpy: { apiCloudProviderCredentialsGet: Mock };
  let notificationSpy: { success: Mock; error: Mock };
  let navigateSpy: Mock;

  /**
   * This helper builds fresh spies, applies `configureApis` and then creates the component.
   * `configureApis` must run before creation because `ngOnInit` calls the APIs at once, and a spy
   * from an earlier call is discarded.
   */
  async function createComponent(
    zoneId: string | null,
    configureApis?: () => void,
    restricted = false,
  ) {
    zonesApiSpy = {
      apiZonesIdGet: vi.fn(),
      apiZonesPost: vi.fn(),
      apiZonesIdPut: vi.fn(),
      apiZonesGet: vi.fn(),
      apiZonesIdCatalogMembersGet: vi.fn(),
      apiZonesIdCatalogMembershipPost: vi.fn(),
      apiZonesIdCatalogMembershipDelete: vi.fn(),
      apiZonesIdReconcileCaaPost: vi.fn(),
      apiZonesIdReconcilePtrPost: vi.fn(),
    };
    tsigKeysApiSpy = { apiTsigKeysGet: vi.fn() };
    cloudCredentialsApiSpy = { apiCloudProviderCredentialsGet: vi.fn() };
    notificationSpy = { success: vi.fn(), error: vi.fn() };

    // Empty picker lists by default; tests that need options set them in configureApis.
    tsigKeysApiSpy.apiTsigKeysGet.mockReturnValue(
      of({ items: [], skip: 0, take: 500, totalCount: 0 }),
    );
    cloudCredentialsApiSpy.apiCloudProviderCredentialsGet.mockReturnValue(
      of({ items: [], skip: 0, take: 500, totalCount: 0 }),
    );
    // Empty catalog data by default; tests that need catalogs or members set them in
    // configureApis.
    zonesApiSpy.apiZonesGet.mockReturnValue(of({ items: [], skip: 0, take: 500, totalCount: 0 }));
    zonesApiSpy.apiZonesIdCatalogMembersGet.mockReturnValue(of({ memberZoneNames: [] }));
    zonesApiSpy.apiZonesIdCatalogMembershipPost.mockReturnValue(of({}));
    zonesApiSpy.apiZonesIdCatalogMembershipDelete.mockReturnValue(of({}));

    configureApis?.();

    await TestBed.configureTestingModule({
      imports: [ZoneFormComponent],
      providers: [
        provideRouter([]),
        { provide: ZonesService, useValue: zonesApiSpy },
        { provide: TsigKeysService, useValue: tsigKeysApiSpy },
        { provide: CloudProviderCredentialsService, useValue: cloudCredentialsApiSpy },
        { provide: NotificationService, useValue: notificationSpy },
        {
          provide: ActivatedRoute,
          useValue: {
            snapshot: { paramMap: convertToParamMap(zoneId ? { zoneId } : {}) },
          },
        },
      ],
    }).compileComponents();

    navigateSpy = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);

    vi.spyOn(TestBed.inject(AuthService), 'hasPermission').mockImplementation(
      (permission: string) => !deniedPermissions.includes(permission),
    );
    if (restricted) {
      TestBed.inject(AuthService).applySsoAccessToken(
        `x.${btoa(JSON.stringify({ 'https://ninlil.one/claims/zones-restricted': 'true' }))}.x`,
      );
    }
    const fixture = TestBed.createComponent(ZoneFormComponent);
    fixture.detectChanges();
    await flushMicrotasks();
    fixture.detectChanges();
    return fixture;
  }

  it('rejects an nsec3Iterations value above 150, the API maximum, and accepts 150', async () => {
    const fixture = await createComponent(null);

    fixture.componentInstance.form.controls.nsec3Iterations.setValue(151);
    expect(fixture.componentInstance.form.controls.nsec3Iterations.hasError('max')).toBe(true);

    fixture.componentInstance.form.controls.nsec3Iterations.setValue(150);
    expect(fixture.componentInstance.form.controls.nsec3Iterations.hasError('max')).toBe(false);
  });

  it('sends the secure update rules and age intervals for a new zone', async () => {
    const fixture = await createComponent(null);
    const element: HTMLElement = fixture.nativeElement;
    zonesApiSpy.apiZonesPost.mockReturnValue(of({ id: 'new-zone' }));
    fixture.componentInstance.form.controls.name.setValue('example.test');

    const toggle = (id: string) => element.querySelector<HTMLInputElement>(`#${id}`)?.click();
    const enter = (id: string, value: string) => {
      const input = element.querySelector<HTMLInputElement>(`#${id}`);
      if (!input) return;
      input.value = value;
      input.dispatchEvent(new Event('input'));
    };
    toggle('zone-dynamic-update');
    toggle('zone-gss-update');
    toggle('zone-aging');
    enter('zone-gss-principals', '*@EXAMPLE.TEST\n DC1@EXAMPLE.TEST ');
    enter('zone-gss-proxies', 'DNS/dhcp.example.test@EXAMPLE.TEST');
    enter('zone-unsigned-networks', '192.0.2.0/24\n2001:db8::/64');
    enter('zone-aging-refresh', '3.12:00:00');
    await fixture.componentInstance.save();

    expect(zonesApiSpy.apiZonesPost).toHaveBeenCalledWith({
      body: expect.objectContaining({
        gssUpdateEnabled: true,
        gssUpdatePrincipals: ['*@EXAMPLE.TEST', ' DC1@EXAMPLE.TEST '],
        gssUpdateProxyPrincipals: ['DNS/dhcp.example.test@EXAMPLE.TEST'],
        unsignedUpdateNetworks: ['192.0.2.0/24', '2001:db8::/64'],
        agingEnabled: true,
        agingNoRefreshInterval: '7.00:00:00',
        agingRefreshInterval: '3.12:00:00',
      }),
    });
  });

  it('preserves stored update and aging settings when another field changes', async () => {
    const settings = {
      gssUpdateEnabled: true,
      gssUpdatePrincipals: ['host/dc.example.test@EXAMPLE.TEST '],
      gssUpdateProxyPrincipals: [' *@EXAMPLE.TEST'],
      unsignedUpdateNetworks: ['192.0.2.0/24'],
      agingEnabled: false,
      agingNoRefreshInterval: '01:00:00',
      agingRefreshInterval: '00:20:00.5000000',
    };
    const fixture = await createComponent('zone-1', () => {
      zonesApiSpy.apiZonesIdGet.mockReturnValue(
        of({ ...settings, name: 'example.test', type: ZoneTypeEnum.Primary }),
      );
    });
    zonesApiSpy.apiZonesIdPut.mockReturnValue(of(undefined));
    fixture.componentInstance.form.controls.comments.setValue('Edited');
    await fixture.componentInstance.save();

    expect(zonesApiSpy.apiZonesIdPut).toHaveBeenCalledWith({
      id: 'zone-1',
      body: expect.objectContaining(settings),
    });
  });

  for (const mode of ['create', 'edit'] as const) {
    it(`${mode} mode ignores hidden aging controls and restores validation on return to Primary`, async () => {
      const zoneId = mode === 'edit' ? 'zone-1' : null;
      const fixture = await createComponent(zoneId, () => {
        zonesApiSpy.apiZonesIdGet.mockReturnValue(
          of({ name: 'example.test', type: ZoneTypeEnum.Primary, gssUpdateEnabled: true }),
        );
        zonesApiSpy.apiZonesPost.mockReturnValue(of({ id: 'zone-1' }));
        zonesApiSpy.apiZonesIdPut.mockReturnValue(of(undefined));
      });
      const { form } = fixture.componentInstance;
      form.patchValue({
        name: 'example.test',
        primaryServerAddressesText: '192.0.2.1',
        agingNoRefreshInterval: '',
        agingRefreshInterval: '3651.00:00:00',
      });
      expect(form.invalid).toBe(true);

      form.controls.type.setValue(ZoneTypeEnum.Secondary);
      expect(form.valid).toBe(true);
      form.controls.type.setValue(ZoneTypeEnum.Primary);
      expect(form.controls.agingNoRefreshInterval.value).toBe('');
      expect(form.invalid).toBe(true);

      form.controls.type.setValue(ZoneTypeEnum.Secondary);
      await fixture.componentInstance.save();
      const write = mode === 'edit' ? zonesApiSpy.apiZonesIdPut : zonesApiSpy.apiZonesPost;
      expect(write).toHaveBeenCalledTimes(1);
      const request = write.mock.lastCall?.[0].body;
      expect(request).toEqual(expect.objectContaining({ type: ZoneTypeEnum.Secondary }));
      for (const field of [
        'gssUpdateEnabled',
        'gssUpdatePrincipals',
        'gssUpdateProxyPrincipals',
        'unsignedUpdateNetworks',
        'agingEnabled',
        'agingNoRefreshInterval',
        'agingRefreshInterval',
      ]) {
        expect(Object.keys(request ?? {})).not.toContain(field);
      }
    });
  }

  it('a new zone starts at 0 NSEC3 iterations', async () => {
    const fixture = await createComponent(null);

    expect(fixture.componentInstance.form.controls.nsec3Iterations.value).toBe(0);
  });

  it('edit mode: a zone loaded without an NSEC3 iteration count shows 0', async () => {
    const fixture = await createComponent('zone-1', () => {
      zonesApiSpy.apiZonesIdGet.mockReturnValue(
        of({
          id: 'zone-1',
          name: 'example.com',
          type: ZoneTypeEnum.Primary,
          isDnssecSigned: false,
          isDisabled: false,
          cloudSyncInterval: '00:05:00',
        }),
      );
    });

    expect(fixture.componentInstance.form.controls.nsec3Iterations.value).toBe(0);
  });

  it('accepts a cloudSyncIntervalText value with a days prefix, a real TimeSpan "c" format shape the backend accepts', async () => {
    const fixture = await createComponent(null);

    fixture.componentInstance.form.controls.cloudSyncIntervalText.setValue('1.00:05:00');
    expect(fixture.componentInstance.form.controls.cloudSyncIntervalText.hasError('pattern')).toBe(
      false,
    );
  });

  it('names both interval forms in the sync interval label and in its error', async () => {
    const fixture = await createComponent(null);
    const element: HTMLElement = fixture.nativeElement;

    fixture.componentInstance.form.patchValue({ type: ZoneTypeEnum.CloudPrimary });
    fixture.detectChanges();

    expect(element.querySelector('label[for="zone-cloud-sync-interval"]')?.textContent).toContain(
      'hh:mm:ss or d.hh:mm:ss',
    );

    fixture.componentInstance.form.controls.cloudSyncIntervalText.setValue('5 minutes');
    fixture.componentInstance.form.controls.cloudSyncIntervalText.markAsTouched();
    fixture.detectChanges();
    expect(element.textContent).toContain('1.00:00:00 for one day');
  });

  it('offers none of the algorithms the server refuses to sign with', async () => {
    const fixture = await createComponent(null);

    for (const algorithm of SIGNING_PROHIBITED_DNSSEC_ALGORITHMS) {
      expect(fixture.componentInstance.dnssecAlgorithms).not.toContain(algorithm);
    }
    expect(fixture.componentInstance.dnssecAlgorithms).toContain(
      DnssecAlgorithmEnum.Ecdsap256Sha256,
    );
  });

  it('create mode: defaults to type Primary, with no owning zone to load', async () => {
    const fixture = await createComponent(null);

    expect(fixture.componentInstance.isEditMode).toBe(false);
    expect(fixture.componentInstance.selectedType()).toBe(ZoneTypeEnum.Primary);
    expect(zonesApiSpy.apiZonesIdGet).not.toHaveBeenCalled();
  });

  it('showTransferSection() is true only for a transfer-in zone type', async () => {
    const fixture = await createComponent(null);

    expect(fixture.componentInstance.showTransferSection()).toBe(false);
    fixture.componentInstance.form.controls.type.setValue(ZoneTypeEnum.Secondary);
    expect(fixture.componentInstance.showTransferSection()).toBe(true);
    expect(fixture.componentInstance.showOriginationSections()).toBe(false);
  });

  it('edit mode: loads the existing zone and populates every field, including array fields as newline text', async () => {
    const fixture = await createComponent('zone-1', () => {
      zonesApiSpy.apiZonesIdGet.mockReturnValue(
        of({
          id: 'zone-1',
          name: 'example.com',
          type: ZoneTypeEnum.Secondary,
          isDnssecSigned: false,
          isDisabled: false,
          primaryServerAddresses: ['192.0.2.1', '192.0.2.2'],
          forwarderAddresses: [],
          notifyAddresses: [],
          dynamicUpdateEnabled: false,
          cloudSyncInterval: '00:05:00',
          autoManageCaaRecords: null,
          autoManagePtrRecords: null,
        }),
      );
    });

    expect(fixture.componentInstance.isEditMode).toBe(true);
    expect(fixture.componentInstance.selectedType()).toBe(ZoneTypeEnum.Secondary);
    expect(fixture.componentInstance.form.controls.primaryServerAddressesText.value).toBe(
      '192.0.2.1\n192.0.2.2',
    );
  });

  it('edit mode: shows the default algorithm for a zone stored with one the server no longer signs with', async () => {
    const fixture = await createComponent('zone-1', () => {
      zonesApiSpy.apiZonesIdGet.mockReturnValue(
        of({
          id: 'zone-1',
          name: 'example.com',
          type: ZoneTypeEnum.Primary,
          isDnssecSigned: true,
          dnssecAlgorithm: DnssecAlgorithmEnum.Rsasha1,
          isDisabled: false,
          primaryServerAddresses: [],
          forwarderAddresses: [],
          notifyAddresses: [],
          dynamicUpdateEnabled: false,
          cloudSyncInterval: '00:05:00',
          autoManageCaaRecords: null,
          autoManagePtrRecords: null,
        }),
      );
    });

    expect(fixture.componentInstance.form.controls.dnssecAlgorithm.value).toBe(
      DnssecAlgorithmEnum.Ecdsap256Sha256,
    );
  });

  it("save() in create mode POSTs the built request and navigates to the new zone's own records", async () => {
    const fixture = await createComponent(null, () => {
      zonesApiSpy.apiZonesPost.mockReturnValue(of({ id: 'new-zone', name: 'example.com' }));
    });

    fixture.componentInstance.form.patchValue({ name: 'example.com' });
    await fixture.componentInstance.save();

    expect(zonesApiSpy.apiZonesPost).toHaveBeenCalledWith({
      body: expect.objectContaining({
        name: 'example.com',
        type: ZoneTypeEnum.Primary,
      }),
    });
    expect(navigateSpy).toHaveBeenCalledWith(['/zones', 'new-zone', 'records']);
  });

  it('creates an unsigned primary with an apex alias target', async () => {
    const fixture = await createComponent(null, () => {
      zonesApiSpy.apiZonesPost.mockReturnValue(of({ id: 'zone-1' }));
    });
    fixture.componentInstance.form.controls.name.setValue('example.com');
    const element: HTMLElement = fixture.nativeElement;
    const target = element.querySelector<HTMLInputElement>('#zone-aname-target');
    expect(target).not.toBeNull();
    target!.value = ' target.example.net. ';
    target!.dispatchEvent(new Event('input'));
    await fixture.componentInstance.save();

    expect(zonesApiSpy.apiZonesPost).toHaveBeenCalledWith({
      body: expect.objectContaining({ name: 'example.com', anameTarget: 'target.example.net.' }),
    });
  });

  it.each(['*.example.net', '.', 'café.example.net', 'example..net', 'EXAMPLE.COM.'])(
    'refuses the invalid apex alias target %s',
    async (name) => {
      const fixture = await createComponent(null);
      const component = fixture.componentInstance;
      component.form.controls.name.setValue('example.com');
      const element: HTMLElement = fixture.nativeElement;
      const target = element.querySelector<HTMLInputElement>('#zone-aname-target');
      expect(target).not.toBeNull();
      target!.value = name;
      target!.dispatchEvent(new Event('input'));

      await component.save();
      expect(component.form.invalid).toBe(true);
      expect(zonesApiSpy.apiZonesPost).not.toHaveBeenCalled();
    },
  );

  it('keeps a saved alias editable until it is cleared before signing', async () => {
    const fixture = await createComponent('zone-1', () => {
      zonesApiSpy.apiZonesIdGet.mockReturnValue(
        of({
          id: 'zone-1',
          type: ZoneTypeEnum.Primary,
          name: 'example.com',
          anameTarget: 'target.example.net.',
        }),
      );
      zonesApiSpy.apiZonesIdPut.mockReturnValue(of(undefined));
    });
    const component = fixture.componentInstance;
    const element: HTMLElement = fixture.nativeElement;
    const target = element.querySelector<HTMLInputElement>('#zone-aname-target');
    const signed = element.querySelector<HTMLInputElement>('#zone-dnssec-signed');
    expect(target?.value).toBe('target.example.net.');
    expect(signed).not.toBeNull();
    signed!.click();
    fixture.detectChanges();

    expect(element.querySelector('#zone-aname-target')).toBe(target);
    expect(element.querySelector('#zone-aname-hint')?.textContent).toContain(
      'Clear the alias target',
    );
    await component.save();
    expect(zonesApiSpy.apiZonesIdPut).not.toHaveBeenCalled();

    target!.value = '';
    target!.dispatchEvent(new Event('input'));
    await component.save();
    expect(zonesApiSpy.apiZonesIdPut).toHaveBeenCalledWith({
      id: 'zone-1',
      body: expect.objectContaining({ anameTarget: null, isDnssecSigned: true }),
    });
  });

  it('hides the empty alias field when a non-primary zone type is selected', async () => {
    const fixture = await createComponent(null);
    const element: HTMLElement = fixture.nativeElement;
    const type = element.querySelector<HTMLSelectElement>('#zone-type');
    expect(type).not.toBeNull();
    type!.value = ZoneTypeEnum.Secondary;
    type!.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    expect(element.querySelector('#zone-aname-target')).toBeNull();
  });

  it('save() splits a multi-line address textarea into a trimmed array, dropping blank lines', async () => {
    const fixture = await createComponent(null, () => {
      zonesApiSpy.apiZonesPost.mockReturnValue(of({ id: 'new-zone' }));
    });

    fixture.componentInstance.form.patchValue({
      name: 'example.com',
      type: ZoneTypeEnum.Secondary,
      primaryServerAddressesText: '192.0.2.1\n\n192.0.2.2\n',
    });
    await fixture.componentInstance.save();

    expect(zonesApiSpy.apiZonesPost).toHaveBeenCalledWith({
      body: expect.objectContaining({
        primaryServerAddresses: ['192.0.2.1', '192.0.2.2'],
      }),
    });
  });

  for (const type of [
    ZoneTypeEnum.Secondary,
    ZoneTypeEnum.SecondaryCatalog,
    ZoneTypeEnum.CloudSecondary,
  ]) {
    it(`creates a signed ${type} without local signing settings`, async () => {
      const fixture = await createComponent(null);
      zonesApiSpy.apiZonesPost.mockReturnValue(of({ id: 'new-zone' }));
      const component = fixture.componentInstance;
      const element: HTMLElement = fixture.nativeElement;
      component.form.patchValue({
        name: 'signed.example',
        type,
        primaryServerAddressesText: '192.0.2.1',
      });
      fixture.detectChanges();

      const checkbox = element.querySelector<HTMLInputElement>('#zone-dnssec-signed');
      expect(checkbox?.checked).toBe(false);
      checkbox?.click();
      fixture.detectChanges();
      const section = element.querySelector('#section-dnssec-body');
      expect(section?.textContent).toContain('Serve transferred DNSSEC records');
      expect(section?.textContent).not.toContain('DNSSEC Keys');
      expect(section?.querySelectorAll('input, select').length).toBe(1);
      if (type === ZoneTypeEnum.CloudSecondary) {
        expect(section?.textContent).toContain('Cloud connectors do not import DNSSEC records');
      }
      await component.save();
      const request = zonesApiSpy.apiZonesPost.mock.lastCall?.[0].body;
      expect(request).toEqual(expect.objectContaining({ type, isDnssecSigned: true }));
      for (const field of [
        'dnssecAlgorithm',
        'denialOfExistenceMode',
        'nsec3Iterations',
        'nsec3SaltHex',
      ]) {
        expect(request).not.toHaveProperty(field);
      }
    });
  }

  it('loads the signed flag for an existing secondary and can clear it on save', async () => {
    const fixture = await createComponent('zone-1', () => {
      zonesApiSpy.apiZonesIdGet.mockReturnValue(
        of({
          id: 'zone-1',
          name: 'signed.example',
          type: ZoneTypeEnum.Secondary,
          isDnssecSigned: true,
          primaryServerAddresses: ['192.0.2.1'],
        }),
      );
      zonesApiSpy.apiZonesIdPut.mockReturnValue(of(undefined));
    });
    const element: HTMLElement = fixture.nativeElement;
    const checkbox = element.querySelector<HTMLInputElement>('#zone-dnssec-signed');
    expect(checkbox?.checked).toBe(true);
    checkbox?.click();
    await fixture.componentInstance.save();
    expect(zonesApiSpy.apiZonesIdPut).toHaveBeenCalledWith({
      id: 'zone-1',
      body: expect.objectContaining({ isDnssecSigned: false }),
    });
  });

  it('preserves primary signing controls across type changes without validating hidden NSEC3 settings', async () => {
    const fixture = await createComponent(null);
    zonesApiSpy.apiZonesPost.mockReturnValue(of({ id: 'new-zone' }));
    const component = fixture.componentInstance;
    const element: HTMLElement = fixture.nativeElement;
    component.form.patchValue({
      name: 'signed.example',
      isDnssecSigned: true,
      nsec3Iterations: 151,
    });
    fixture.detectChanges();
    expect(element.querySelector('#zone-dnssec-algorithm')).not.toBeNull();
    expect(component.form.invalid).toBe(true);
    component.form.controls.type.setValue(ZoneTypeEnum.Secondary);
    fixture.detectChanges();
    expect(component.form.valid).toBe(true);
    expect(element.querySelector('#zone-dnssec-algorithm')).toBeNull();
    component.form.controls.type.setValue(ZoneTypeEnum.Primary);
    fixture.detectChanges();
    expect(component.form.invalid).toBe(true);
    expect(element.querySelector('#section-dnssec-body')?.textContent).toContain(
      'Sign this zone with DNSSEC',
    );
    component.form.controls.nsec3Iterations.setValue(3);
    await component.save();
    expect(zonesApiSpy.apiZonesPost.mock.lastCall?.[0].body).toEqual(
      expect.objectContaining({
        isDnssecSigned: true,
        dnssecAlgorithm: DnssecAlgorithmEnum.Ecdsap256Sha256,
        nsec3Iterations: 3,
      }),
    );
  });

  it('does not carry a signed flag into a stub, catalog or forwarder', async () => {
    const fixture = await createComponent(null);
    const component = fixture.componentInstance;
    const element: HTMLElement = fixture.nativeElement;
    zonesApiSpy.apiZonesPost.mockReturnValue(of({ id: 'new-zone' }));
    component.form.patchValue({
      name: 'signed.example',
      type: ZoneTypeEnum.Secondary,
      isDnssecSigned: true,
    });
    for (const type of [
      ZoneTypeEnum.Stub,
      ZoneTypeEnum.Catalog,
      ZoneTypeEnum.Forwarder,
      ZoneTypeEnum.SecondaryForwarder,
    ]) {
      component.form.controls.type.setValue(type);
      fixture.detectChanges();
      expect(element.querySelector('#zone-dnssec-signed')).toBeNull();
      await component.save();
      expect(zonesApiSpy.apiZonesPost.mock.lastCall?.[0].body).toEqual(
        expect.objectContaining({ type, isDnssecSigned: false }),
      );
    }
  });

  it('forwarder zone: the validate-DNSSEC switch is shown, off by default, and submitted', async () => {
    const fixture = await createComponent(null, () => {
      zonesApiSpy.apiZonesPost.mockReturnValue(of({ id: 'new-zone' }));
    });
    const component = fixture.componentInstance;
    const element: HTMLElement = fixture.nativeElement;

    // The switch belongs to the Forwarding section, which only forwarder types show.
    expect(element.querySelector('#zone-validate-dnssec')).toBeNull();
    component.form.patchValue({
      name: 'corp.example',
      type: ZoneTypeEnum.Forwarder,
      forwarderAddressesText: '10.0.0.53',
    });
    fixture.detectChanges();

    const checkbox: HTMLInputElement | null = element.querySelector('#zone-validate-dnssec');
    expect(checkbox).not.toBeNull();
    expect(checkbox?.checked).toBe(false);
    expect(element.querySelector('#zone-validate-dnssec-hint')?.textContent).toContain(
      'Insecure domains',
    );

    await component.save();
    expect(zonesApiSpy.apiZonesPost).toHaveBeenCalledWith({
      body: expect.objectContaining({ validateDnssec: false }),
    });

    checkbox?.click();
    fixture.detectChanges();
    expect(component.form.controls.validateDnssec.value).toBe(true);

    await component.save();
    expect(zonesApiSpy.apiZonesPost).toHaveBeenCalledWith({
      body: expect.objectContaining({ validateDnssec: true }),
    });
  });

  it('forwarder zone: edit mode loads the switch and keeps it on a PUT', async () => {
    const fixture = await createComponent('zone-1', () => {
      zonesApiSpy.apiZonesIdGet.mockReturnValue(
        of({
          id: 'zone-1',
          name: 'signed.example',
          type: ZoneTypeEnum.Forwarder,
          forwarderAddresses: ['192.0.2.53'],
          validateDnssec: true,
          cloudSyncInterval: '00:05:00',
        }),
      );
      zonesApiSpy.apiZonesIdPut.mockReturnValue(of(undefined));
    });

    expect(fixture.componentInstance.form.controls.validateDnssec.value).toBe(true);

    await fixture.componentInstance.save();

    expect(zonesApiSpy.apiZonesIdPut).toHaveBeenCalledWith({
      id: 'zone-1',
      body: expect.objectContaining({ validateDnssec: true }),
    });
  });

  it('forwarder zone: a zone without the field loads with the switch off', async () => {
    const fixture = await createComponent('zone-1', () => {
      zonesApiSpy.apiZonesIdGet.mockReturnValue(
        of({ id: 'zone-1', name: 'old.example', type: ZoneTypeEnum.Forwarder }),
      );
    });

    expect(fixture.componentInstance.form.controls.validateDnssec.value).toBe(false);
  });

  it('save() in edit mode PUTs the built request and navigates back to the zone list', async () => {
    const fixture = await createComponent('zone-1', () => {
      zonesApiSpy.apiZonesIdGet.mockReturnValue(
        of({ id: 'zone-1', name: 'example.com', type: ZoneTypeEnum.Primary }),
      );
      zonesApiSpy.apiZonesIdPut.mockReturnValue(of(undefined));
    });

    await fixture.componentInstance.save();

    expect(zonesApiSpy.apiZonesIdPut).toHaveBeenCalledWith({
      id: 'zone-1',
      body: expect.objectContaining({ name: 'example.com' }),
    });
    expect(navigateSpy).toHaveBeenCalledWith(['/zones']);
  });

  it('shows an error message and does not navigate when saving fails', async () => {
    const fixture = await createComponent(null, () => {
      zonesApiSpy.apiZonesPost.mockReturnValue(
        throwError(
          () =>
            new HttpErrorResponse({
              status: 409,
              error: 'A zone named example.com already exists.',
            }),
        ),
      );
    });
    fixture.componentInstance.form.patchValue({ name: 'example.com' });

    await fixture.componentInstance.save();

    expect(fixture.componentInstance.errorMessage()).toBe(
      'A zone named example.com already exists.',
    );
    expect(navigateSpy).not.toHaveBeenCalled();
  });

  it('save() does nothing while the form is invalid', async () => {
    const fixture = await createComponent(null);
    fixture.componentInstance.form.patchValue({ name: '' });

    await fixture.componentInstance.save();

    expect(zonesApiSpy.apiZonesPost).not.toHaveBeenCalled();
  });

  it('TSIG key dropdown: loads the live key list and offers it as select options', async () => {
    const fixture = await createComponent(null, () => {
      tsigKeysApiSpy.apiTsigKeysGet.mockReturnValue(
        of({
          items: [
            { id: 'key-1', name: 'transfer-key' },
            { id: 'key-2', name: 'update-key' },
          ],
          skip: 0,
          take: 500,
          totalCount: 2,
        }),
      );
    });

    expect(tsigKeysApiSpy.apiTsigKeysGet).toHaveBeenCalledWith({ skip: 0, take: 500 });
    expect(fixture.componentInstance.tsigKeys().map((key) => key.name)).toEqual([
      'transfer-key',
      'update-key',
    ]);
  });

  it('TSIG key dropdown: leaves cluster keys out of the options', async () => {
    const fixture = await createComponent(null, () => {
      tsigKeysApiSpy.apiTsigKeysGet.mockReturnValue(
        of({
          items: [
            { id: 'key-1', name: 'transfer-key', isClusterKey: false },
            { id: 'key-2', name: 'cluster-abc', isClusterKey: true },
          ],
          skip: 0,
          take: 500,
          totalCount: 2,
        }),
      );
    });

    expect(fixture.componentInstance.tsigKeys().map((key) => key.name)).toEqual(['transfer-key']);
  });

  it('TSIG key dropdown: selecting a known key writes its name into tsigKeyName and hides the custom field', async () => {
    const fixture = await createComponent(null, () => {
      tsigKeysApiSpy.apiTsigKeysGet.mockReturnValue(
        of({
          items: [{ id: 'key-1', name: 'transfer-key' }],
          skip: 0,
          take: 500,
          totalCount: 1,
        }),
      );
    });

    fixture.componentInstance.form.controls.tsigKeySelection.setValue('transfer-key');

    expect(fixture.componentInstance.form.controls.tsigKeyName.value).toBe('transfer-key');
    expect(fixture.componentInstance.showCustomTsigKeyField()).toBe(false);
  });

  it('TSIG key dropdown: selecting "enter a custom name" reveals the free-text field without clobbering it', async () => {
    const fixture = await createComponent(null);

    fixture.componentInstance.form.controls.tsigKeySelection.setValue(
      fixture.componentInstance.customTsigKeyOption,
    );
    fixture.componentInstance.form.controls.tsigKeyName.setValue('not-yet-created-key');

    expect(fixture.componentInstance.showCustomTsigKeyField()).toBe(true);
    expect(fixture.componentInstance.form.controls.tsigKeyName.value).toBe('not-yet-created-key');
  });

  it('TSIG key dropdown: edit mode selects the matching key from the list when the zone already references one', async () => {
    const fixture = await createComponent('zone-1', () => {
      tsigKeysApiSpy.apiTsigKeysGet.mockReturnValue(
        of({
          items: [{ id: 'key-1', name: 'transfer-key' }],
          skip: 0,
          take: 500,
          totalCount: 1,
        }),
      );
      zonesApiSpy.apiZonesIdGet.mockReturnValue(
        of({
          id: 'zone-1',
          name: 'example.com',
          type: ZoneTypeEnum.Primary,
          tsigKeyName: 'transfer-key',
        }),
      );
    });

    expect(fixture.componentInstance.form.controls.tsigKeySelection.value).toBe('transfer-key');
    expect(fixture.componentInstance.showCustomTsigKeyField()).toBe(false);
  });

  it('still loads the zone without tsigkeys:read or cloudprovidercredentials:read, skipping both lists', async () => {
    deniedPermissions = ['tsigkeys:read', 'cloudprovidercredentials:read'];
    const fixture = await createComponent('zone-1', () => {
      zonesApiSpy.apiZonesIdGet.mockReturnValue(
        of({
          id: 'zone-1',
          name: 'example.com',
          type: ZoneTypeEnum.Primary,
          tsigKeyName: 'transfer-key',
        }),
      );
    });

    expect(tsigKeysApiSpy.apiTsigKeysGet).not.toHaveBeenCalled();
    expect(cloudCredentialsApiSpy.apiCloudProviderCredentialsGet).not.toHaveBeenCalled();
    expect(fixture.componentInstance.errorMessage()).toBeNull();
    expect(fixture.componentInstance.form.controls.name.value).toBe('example.com');
    expect(fixture.componentInstance.tsigKeysUnavailable()).toBe(true);
    expect(fixture.componentInstance.cloudCredentialsUnavailable()).toBe(true);
    // The existing key is kept through the picker's custom-name entry.
    expect(fixture.componentInstance.form.controls.tsigKeyName.value).toBe('transfer-key');
    expect(fixture.componentInstance.showCustomTsigKeyField()).toBe(true);
  });

  it('still loads the zone when the TSIG key list request itself fails', async () => {
    const fixture = await createComponent('zone-1', () => {
      tsigKeysApiSpy.apiTsigKeysGet.mockReturnValue(throwError(() => new Error('forbidden')));
      zonesApiSpy.apiZonesIdGet.mockReturnValue(
        of({ id: 'zone-1', name: 'example.com', type: ZoneTypeEnum.Primary }),
      );
    });

    expect(fixture.componentInstance.errorMessage()).toBeNull();
    expect(fixture.componentInstance.tsigKeysUnavailable()).toBe(true);
    expect(fixture.componentInstance.cloudCredentialsUnavailable()).toBe(false);
  });

  it('TSIG key dropdown: edit mode falls back to the custom field when the zone references a key not in the visible list', async () => {
    const fixture = await createComponent('zone-1', () => {
      tsigKeysApiSpy.apiTsigKeysGet.mockReturnValue(
        of({ items: [], skip: 0, take: 500, totalCount: 0 }),
      );
      zonesApiSpy.apiZonesIdGet.mockReturnValue(
        of({
          id: 'zone-1',
          name: 'example.com',
          type: ZoneTypeEnum.Primary,
          tsigKeyName: 'deleted-key',
        }),
      );
    });

    expect(fixture.componentInstance.showCustomTsigKeyField()).toBe(true);
    expect(fixture.componentInstance.form.controls.tsigKeyName.value).toBe('deleted-key');
  });

  it('save() submits the selected known TSIG key name', async () => {
    const fixture = await createComponent(null, () => {
      tsigKeysApiSpy.apiTsigKeysGet.mockReturnValue(
        of({
          items: [{ id: 'key-1', name: 'transfer-key' }],
          skip: 0,
          take: 500,
          totalCount: 1,
        }),
      );
      zonesApiSpy.apiZonesPost.mockReturnValue(of({ id: 'new-zone' }));
    });

    fixture.componentInstance.form.patchValue({ name: 'example.com' });
    fixture.componentInstance.form.controls.tsigKeySelection.setValue('transfer-key');
    await fixture.componentInstance.save();

    expect(zonesApiSpy.apiZonesPost).toHaveBeenCalledWith({
      body: expect.objectContaining({ tsigKeyName: 'transfer-key' }),
    });
  });

  it('key lists: ticking keys is submitted as updateTsigKeyNames and transferTsigKeyNames', async () => {
    const fixture = await createComponent(null, () => {
      tsigKeysApiSpy.apiTsigKeysGet.mockReturnValue(
        of({
          items: [
            { id: 'key-1', name: 'update-key' },
            { id: 'key-2', name: 'transfer-key' },
          ],
          skip: 0,
          take: 500,
          totalCount: 2,
        }),
      );
      zonesApiSpy.apiZonesPost.mockReturnValue(of({ id: 'new-zone' }));
    });

    fixture.componentInstance.form.patchValue({ name: 'example.com' });
    fixture.componentInstance.toggleBoundKey('update', 'update-key', true);
    fixture.componentInstance.toggleBoundKey('transfer', 'transfer-key', true);
    fixture.componentInstance.toggleBoundKey('transfer', 'update-key', true);
    fixture.componentInstance.toggleBoundKey('transfer', 'update-key', false);
    await fixture.componentInstance.save();

    expect(zonesApiSpy.apiZonesPost).toHaveBeenCalledWith({
      body: expect.objectContaining({
        updateTsigKeyNames: ['update-key'],
        transferTsigKeyNames: ['transfer-key'],
      }),
    });
  });

  it('key lists: edit mode loads the bound names and keeps one the session cannot list', async () => {
    const fixture = await createComponent('zone-1', () => {
      tsigKeysApiSpy.apiTsigKeysGet.mockReturnValue(
        of({ items: [{ id: 'key-1', name: 'listed-key' }], skip: 0, take: 500, totalCount: 1 }),
      );
      zonesApiSpy.apiZonesIdGet.mockReturnValue(
        of({
          id: 'zone-1',
          name: 'example.com',
          type: ZoneTypeEnum.Primary,
          isDnssecSigned: false,
          isDisabled: false,
          dynamicUpdateEnabled: true,
          updateTsigKeyNames: ['listed-key'],
          transferTsigKeyNames: ['hidden-key'],
          cloudSyncInterval: '00:05:00',
        }),
      );
      zonesApiSpy.apiZonesIdPut.mockReturnValue(of(undefined));
    });

    expect(fixture.componentInstance.updateKeyNames()).toEqual(['listed-key']);
    expect(
      fixture.componentInstance.keyChoices(fixture.componentInstance.transferKeyNames()),
    ).toEqual(['listed-key', 'hidden-key']);

    await fixture.componentInstance.save();

    expect(zonesApiSpy.apiZonesIdPut).toHaveBeenCalledWith({
      id: 'zone-1',
      body: expect.objectContaining({
        updateTsigKeyNames: ['listed-key'],
        transferTsigKeyNames: ['hidden-key'],
      }),
    });
  });

  it('save() submits a custom-entered TSIG key name', async () => {
    const fixture = await createComponent(null, () => {
      zonesApiSpy.apiZonesPost.mockReturnValue(of({ id: 'new-zone' }));
    });

    fixture.componentInstance.form.patchValue({ name: 'example.com' });
    fixture.componentInstance.form.controls.tsigKeySelection.setValue(
      fixture.componentInstance.customTsigKeyOption,
    );
    fixture.componentInstance.form.controls.tsigKeyName.setValue('not-yet-created-key');
    await fixture.componentInstance.save();

    expect(zonesApiSpy.apiZonesPost).toHaveBeenCalledWith({
      body: expect.objectContaining({ tsigKeyName: 'not-yet-created-key' }),
    });
  });

  it('cloud provider credential dropdown: loads the live credential list and offers it as select options', async () => {
    const fixture = await createComponent(null, () => {
      cloudCredentialsApiSpy.apiCloudProviderCredentialsGet.mockReturnValue(
        of({
          items: [
            { id: 'cred-1', name: 'Cloudflare prod' },
            { id: 'cred-2', name: 'Route53 staging' },
          ],
          skip: 0,
          take: 500,
          totalCount: 2,
        }),
      );
    });

    expect(cloudCredentialsApiSpy.apiCloudProviderCredentialsGet).toHaveBeenCalledWith({
      skip: 0,
      take: 500,
    });
    expect(
      fixture.componentInstance.cloudCredentials().map((credential) => credential.name),
    ).toEqual(['Cloudflare prod', 'Route53 staging']);
  });

  it('cloud provider credential dropdown: selecting a known credential writes its ID into cloudProviderCredentialId and hides the custom field', async () => {
    const fixture = await createComponent(null, () => {
      cloudCredentialsApiSpy.apiCloudProviderCredentialsGet.mockReturnValue(
        of({
          items: [{ id: 'cred-1', name: 'Cloudflare prod' }],
          skip: 0,
          take: 500,
          totalCount: 1,
        }),
      );
    });

    fixture.componentInstance.form.controls.cloudProviderCredentialSelection.setValue('cred-1');

    expect(fixture.componentInstance.form.controls.cloudProviderCredentialId.value).toBe('cred-1');
    expect(fixture.componentInstance.showCustomCloudCredentialField()).toBe(false);
  });

  it('cloud provider credential dropdown: selecting "enter a custom ID" reveals the free-text field without clobbering it', async () => {
    const fixture = await createComponent(null);

    fixture.componentInstance.form.controls.cloudProviderCredentialSelection.setValue(
      fixture.componentInstance.customCloudCredentialOption,
    );
    fixture.componentInstance.form.controls.cloudProviderCredentialId.setValue(
      'not-yet-created-cred',
    );

    expect(fixture.componentInstance.showCustomCloudCredentialField()).toBe(true);
    expect(fixture.componentInstance.form.controls.cloudProviderCredentialId.value).toBe(
      'not-yet-created-cred',
    );
  });

  it('cloud provider credential dropdown: edit mode selects the matching credential from the list when the zone already references one', async () => {
    const fixture = await createComponent('zone-1', () => {
      cloudCredentialsApiSpy.apiCloudProviderCredentialsGet.mockReturnValue(
        of({
          items: [{ id: 'cred-1', name: 'Cloudflare prod' }],
          skip: 0,
          take: 500,
          totalCount: 1,
        }),
      );
      zonesApiSpy.apiZonesIdGet.mockReturnValue(
        of({
          id: 'zone-1',
          name: 'example.com',
          type: ZoneTypeEnum.CloudPrimary,
          cloudProviderCredentialId: 'cred-1',
        }),
      );
    });

    expect(fixture.componentInstance.form.controls.cloudProviderCredentialSelection.value).toBe(
      'cred-1',
    );
    expect(fixture.componentInstance.showCustomCloudCredentialField()).toBe(false);
  });

  it('cloud provider credential dropdown: edit mode falls back to the custom field when the zone references a credential not in the visible list', async () => {
    const fixture = await createComponent('zone-1', () => {
      cloudCredentialsApiSpy.apiCloudProviderCredentialsGet.mockReturnValue(
        of({ items: [], skip: 0, take: 500, totalCount: 0 }),
      );
      zonesApiSpy.apiZonesIdGet.mockReturnValue(
        of({
          id: 'zone-1',
          name: 'example.com',
          type: ZoneTypeEnum.CloudPrimary,
          cloudProviderCredentialId: 'deleted-cred',
        }),
      );
    });

    expect(fixture.componentInstance.showCustomCloudCredentialField()).toBe(true);
    expect(fixture.componentInstance.form.controls.cloudProviderCredentialId.value).toBe(
      'deleted-cred',
    );
  });

  it('save() submits the selected known cloud provider credential ID', async () => {
    const fixture = await createComponent(null, () => {
      cloudCredentialsApiSpy.apiCloudProviderCredentialsGet.mockReturnValue(
        of({
          items: [{ id: 'cred-1', name: 'Cloudflare prod' }],
          skip: 0,
          take: 500,
          totalCount: 1,
        }),
      );
      zonesApiSpy.apiZonesPost.mockReturnValue(of({ id: 'new-zone' }));
    });

    fixture.componentInstance.form.patchValue({ name: 'example.com' });
    fixture.componentInstance.form.controls.cloudProviderCredentialSelection.setValue('cred-1');
    await fixture.componentInstance.save();

    expect(zonesApiSpy.apiZonesPost).toHaveBeenCalledWith({
      body: expect.objectContaining({ cloudProviderCredentialId: 'cred-1' }),
    });
  });

  it('save() submits a custom-entered cloud provider credential ID', async () => {
    const fixture = await createComponent(null, () => {
      zonesApiSpy.apiZonesPost.mockReturnValue(of({ id: 'new-zone' }));
    });

    fixture.componentInstance.form.patchValue({ name: 'example.com' });
    fixture.componentInstance.form.controls.cloudProviderCredentialSelection.setValue(
      fixture.componentInstance.customCloudCredentialOption,
    );
    fixture.componentInstance.form.controls.cloudProviderCredentialId.setValue(
      'not-yet-created-cred',
    );
    await fixture.componentInstance.save();

    expect(zonesApiSpy.apiZonesPost).toHaveBeenCalledWith({
      body: expect.objectContaining({
        cloudProviderCredentialId: 'not-yet-created-cred',
      }),
    });
  });

  it('showCatalogMembershipSection() is false in create mode, even for a locally-originated type', async () => {
    const fixture = await createComponent(null);

    expect(fixture.componentInstance.showCatalogMembershipSection()).toBe(false);
  });

  it('showCatalogMembershipSection() is true in edit mode for a Primary zone, and loads the live Catalog zone list', async () => {
    const fixture = await createComponent('zone-1', () => {
      zonesApiSpy.apiZonesIdGet.mockReturnValue(
        of({ id: 'zone-1', name: 'example.com', type: ZoneTypeEnum.Primary }),
      );
      zonesApiSpy.apiZonesGet.mockReturnValue(
        of({
          items: [
            { id: 'catalog-1', name: 'catalog.invalid', type: ZoneTypeEnum.Catalog },
            { id: 'zone-2', name: 'other.example.com', type: ZoneTypeEnum.Secondary },
          ],
          skip: 0,
          take: 500,
          totalCount: 2,
        }),
      );
    });

    expect(fixture.componentInstance.showCatalogMembershipSection()).toBe(true);
    expect(fixture.componentInstance.showCatalogMembersListSection()).toBe(false);
    // Only the Catalog zone is offered, not the Secondary zone in the same response.
    expect(fixture.componentInstance.catalogOptions().map((zone) => zone.id)).toEqual([
      'catalog-1',
    ]);
    expect(fixture.componentInstance.memberOfCatalogZoneId()).toBeNull();
  });

  it('edit mode: an already-joined Primary zone shows its own current catalog membership', async () => {
    const fixture = await createComponent('zone-1', () => {
      zonesApiSpy.apiZonesIdGet.mockReturnValue(
        of({
          id: 'zone-1',
          name: 'example.com',
          type: ZoneTypeEnum.Primary,
          memberOfCatalogZoneId: 'catalog-1',
        }),
      );
      zonesApiSpy.apiZonesGet.mockReturnValue(
        of({
          items: [{ id: 'catalog-1', name: 'catalog.invalid', type: ZoneTypeEnum.Catalog }],
          skip: 0,
          take: 500,
          totalCount: 1,
        }),
      );
    });

    expect(fixture.componentInstance.memberOfCatalogZoneId()).toBe('catalog-1');
    expect(fixture.componentInstance.memberOfCatalogZoneName()).toBe('catalog.invalid');
  });

  it('joinCatalog() POSTs the selected catalog and updates memberOfCatalogZoneId on success', async () => {
    const fixture = await createComponent('zone-1', () => {
      zonesApiSpy.apiZonesIdGet.mockReturnValue(
        of({ id: 'zone-1', name: 'example.com', type: ZoneTypeEnum.Primary }),
      );
    });

    fixture.componentInstance.selectedCatalogZoneId.set('catalog-1');
    await fixture.componentInstance.joinCatalog();

    expect(zonesApiSpy.apiZonesIdCatalogMembershipPost).toHaveBeenCalledWith({
      id: 'zone-1',
      body: { catalogZoneId: 'catalog-1' },
    });
    expect(fixture.componentInstance.memberOfCatalogZoneId()).toBe('catalog-1');
    expect(notificationSpy.success).toHaveBeenCalled();
  });

  it('joinCatalog() surfaces a failure via catalogActionError rather than throwing', async () => {
    const fixture = await createComponent('zone-1', () => {
      zonesApiSpy.apiZonesIdGet.mockReturnValue(
        of({ id: 'zone-1', name: 'example.com', type: ZoneTypeEnum.Primary }),
      );
      zonesApiSpy.apiZonesIdCatalogMembershipPost.mockReturnValue(
        throwError(() => new HttpErrorResponse({ status: 400, error: 'not a catalog zone' })),
      );
    });

    fixture.componentInstance.selectedCatalogZoneId.set('catalog-1');
    await fixture.componentInstance.joinCatalog();

    expect(fixture.componentInstance.catalogActionError()).toBeTruthy();
    expect(fixture.componentInstance.memberOfCatalogZoneId()).toBeNull();
  });

  it('leaveCatalog() DELETEs the membership and clears memberOfCatalogZoneId on success', async () => {
    const fixture = await createComponent('zone-1', () => {
      zonesApiSpy.apiZonesIdGet.mockReturnValue(
        of({
          id: 'zone-1',
          name: 'example.com',
          type: ZoneTypeEnum.Primary,
          memberOfCatalogZoneId: 'catalog-1',
        }),
      );
    });

    expect(fixture.componentInstance.memberOfCatalogZoneId()).toBe('catalog-1');

    await fixture.componentInstance.leaveCatalog();

    expect(zonesApiSpy.apiZonesIdCatalogMembershipDelete).toHaveBeenCalledWith({ id: 'zone-1' });
    expect(fixture.componentInstance.memberOfCatalogZoneId()).toBeNull();
    expect(notificationSpy.success).toHaveBeenCalled();
  });

  it('showCatalogMembersListSection() is true for a Catalog zone in edit mode, and loads its own member list', async () => {
    const fixture = await createComponent('catalog-1', () => {
      zonesApiSpy.apiZonesIdGet.mockReturnValue(
        of({ id: 'catalog-1', name: 'catalog.invalid', type: ZoneTypeEnum.Catalog }),
      );
      zonesApiSpy.apiZonesIdCatalogMembersGet.mockReturnValue(
        of({ memberZoneNames: ['branch-office.example.com', 'example.net'] }),
      );
    });

    expect(fixture.componentInstance.showCatalogMembersListSection()).toBe(true);
    expect(fixture.componentInstance.showCatalogMembershipSection()).toBe(false);
    expect(fixture.componentInstance.catalogMembers()).toEqual([
      'branch-office.example.com',
      'example.net',
    ]);
    expect(zonesApiSpy.apiZonesIdCatalogMembersGet).toHaveBeenCalledWith({ id: 'catalog-1' });
  });

  it('showCatalogMembersListSection() is also true for a SecondaryCatalog zone in edit mode', async () => {
    const fixture = await createComponent('catalog-2', () => {
      zonesApiSpy.apiZonesIdGet.mockReturnValue(
        of({ id: 'catalog-2', name: 'catalog.invalid', type: ZoneTypeEnum.SecondaryCatalog }),
      );
    });

    expect(fixture.componentInstance.showCatalogMembersListSection()).toBe(true);
  });

  it('rejects a ptrIpv4PrefixLength value outside 24-30', async () => {
    const fixture = await createComponent(null);

    fixture.componentInstance.form.controls.ptrIpv4PrefixLength.setValue(31);
    expect(fixture.componentInstance.form.controls.ptrIpv4PrefixLength.hasError('max')).toBe(true);

    fixture.componentInstance.form.controls.ptrIpv4PrefixLength.setValue(23);
    expect(fixture.componentInstance.form.controls.ptrIpv4PrefixLength.hasError('min')).toBe(true);

    fixture.componentInstance.form.controls.ptrIpv4PrefixLength.setValue(26);
    expect(fixture.componentInstance.form.controls.ptrIpv4PrefixLength.valid).toBe(true);
  });

  it('rejects a ptrIpv6PrefixLength value outside 16-124 or not a multiple of 4, and shows the error', async () => {
    const fixture = await createComponent(null);
    const control = fixture.componentInstance.form.controls.ptrIpv6PrefixLength;
    const element: HTMLElement = fixture.nativeElement;

    for (const value of [8, 128, 18]) {
      control.setValue(value);
      expect(control.hasError('ptrIpv6PrefixLength')).toBe(true);
    }
    expect(fixture.componentInstance.form.valid).toBe(false);

    control.markAsTouched();
    fixture.detectChanges();
    expect(element.textContent).toContain('Must be a multiple of 4 between 16 and 124');
  });

  it('accepts a ptrIpv6PrefixLength of 64 and an empty one', async () => {
    const fixture = await createComponent(null);
    const control = fixture.componentInstance.form.controls.ptrIpv6PrefixLength;

    control.setValue(64);
    expect(control.valid).toBe(true);
    control.setValue(null);
    expect(control.valid).toBe(true);
  });

  it('CloudPrimary zone: shows the dynamic-update checkbox, the update keys and the cloud hint', async () => {
    const fixture = await createComponent(null);
    const element: HTMLElement = fixture.nativeElement;

    fixture.componentInstance.form.patchValue({ type: ZoneTypeEnum.CloudPrimary });
    fixture.detectChanges();

    expect(element.querySelector('#zone-dynamic-update')).not.toBeNull();
    expect(element.querySelector('#zone-update-keys')).not.toBeNull();
    expect(element.querySelector('#zone-dynamic-update-cloud-hint')?.textContent).toContain(
      'pushed to the cloud provider',
    );
  });

  it('Primary zone: shows the dynamic-update checkbox and the update keys without the cloud hint', async () => {
    const fixture = await createComponent(null);
    const element: HTMLElement = fixture.nativeElement;

    expect(element.querySelector('#zone-dynamic-update')).not.toBeNull();
    expect(element.querySelector('#zone-update-keys')).not.toBeNull();
    expect(element.querySelector('#zone-dynamic-update-cloud-hint')).toBeNull();
  });

  it('save() sends dynamicUpdateEnabled false for a type without dynamic updates, even when the control is ticked', async () => {
    const fixture = await createComponent(null, () => {
      zonesApiSpy.apiZonesPost.mockReturnValue(of({ id: 'new-zone' }));
    });

    fixture.componentInstance.form.patchValue({
      name: 'example.com',
      type: ZoneTypeEnum.Secondary,
      primaryServerAddressesText: '192.0.2.1',
      dynamicUpdateEnabled: true,
    });
    await fixture.componentInstance.save();

    expect(zonesApiSpy.apiZonesPost).toHaveBeenCalledWith({
      body: expect.objectContaining({ dynamicUpdateEnabled: false }),
    });
  });

  it('save() sends dynamicUpdateEnabled true for a CloudPrimary zone with the box ticked', async () => {
    const fixture = await createComponent(null, () => {
      zonesApiSpy.apiZonesPost.mockReturnValue(of({ id: 'new-zone' }));
    });

    fixture.componentInstance.form.patchValue({
      name: 'example.com',
      type: ZoneTypeEnum.CloudPrimary,
      dynamicUpdateEnabled: true,
    });
    await fixture.componentInstance.save();

    expect(zonesApiSpy.apiZonesPost).toHaveBeenCalledWith({
      body: expect.objectContaining({ dynamicUpdateEnabled: true }),
    });
  });

  it('showReconcileNowSection() is false in create mode (no saved zone id to act on)', async () => {
    const fixture = await createComponent(null);

    expect(fixture.componentInstance.showReconcileNowSection()).toBe(false);
  });

  it('showReconcileNowSection() is true in edit mode for an origination-eligible zone type', async () => {
    const fixture = await createComponent('zone-1', () => {
      zonesApiSpy.apiZonesIdGet.mockReturnValue(
        of({ id: 'zone-1', name: 'example.com', type: ZoneTypeEnum.Primary }),
      );
    });

    expect(fixture.componentInstance.showReconcileNowSection()).toBe(true);
  });

  it('reconcileCaaNow() posts to the reconcile-caa endpoint and summarizes a real change', async () => {
    const fixture = await createComponent('zone-1', () => {
      zonesApiSpy.apiZonesIdGet.mockReturnValue(
        of({ id: 'zone-1', name: 'example.com', type: ZoneTypeEnum.Primary }),
      );
      zonesApiSpy.apiZonesIdReconcileCaaPost.mockReturnValue(
        of({ recordsAdded: 1, recordsRemoved: 0, skipped: false, skipReason: null }),
      );
    });

    await fixture.componentInstance.reconcileCaaNow();

    expect(zonesApiSpy.apiZonesIdReconcileCaaPost).toHaveBeenCalledWith({ id: 'zone-1' });
    expect(fixture.componentInstance.reconcileCaaResult()).toBe(
      'Reconciled: 1 record(s) added, 0 removed.',
    );
    expect(fixture.componentInstance.reconcileCaaPending()).toBe(false);
  });

  it('reconcileCaaNow() surfaces a skip reason without treating it as an error', async () => {
    const fixture = await createComponent('zone-1', () => {
      zonesApiSpy.apiZonesIdGet.mockReturnValue(
        of({ id: 'zone-1', name: 'example.com', type: ZoneTypeEnum.Primary }),
      );
      zonesApiSpy.apiZonesIdReconcileCaaPost.mockReturnValue(
        of({
          recordsAdded: 0,
          recordsRemoved: 0,
          skipped: true,
          skipReason: 'CAA auto-management is not enabled for this zone.',
        }),
      );
    });

    await fixture.componentInstance.reconcileCaaNow();

    expect(fixture.componentInstance.reconcileCaaResult()).toBe(
      'CAA auto-management is not enabled for this zone.',
    );
  });

  it('reconcilePtrNow() posts to the reconcile-ptr endpoint and summarizes a real change', async () => {
    const fixture = await createComponent('zone-1', () => {
      zonesApiSpy.apiZonesIdGet.mockReturnValue(
        of({ id: 'zone-1', name: 'example.com', type: ZoneTypeEnum.Primary }),
      );
      zonesApiSpy.apiZonesIdReconcilePtrPost.mockReturnValue(
        of({ recordsAdded: 2, recordsRemoved: 0, reverseZonesTouched: 2, skipped: false }),
      );
    });

    await fixture.componentInstance.reconcilePtrNow();

    expect(zonesApiSpy.apiZonesIdReconcilePtrPost).toHaveBeenCalledWith({ id: 'zone-1' });
    expect(fixture.componentInstance.reconcilePtrResult()).toBe(
      'Reconciled: 2 record(s) added, 0 removed, across 2 reverse zone(s).',
    );
    expect(fixture.componentInstance.reconcilePtrPending()).toBe(false);
  });

  it('reconcilePtrNow() surfaces an error message when the call fails', async () => {
    const fixture = await createComponent('zone-1', () => {
      zonesApiSpy.apiZonesIdGet.mockReturnValue(
        of({ id: 'zone-1', name: 'example.com', type: ZoneTypeEnum.Primary }),
      );
      zonesApiSpy.apiZonesIdReconcilePtrPost.mockReturnValue(
        throwError(() => new HttpErrorResponse({ status: 500, error: 'boom' })),
      );
    });

    await fixture.componentInstance.reconcilePtrNow();

    expect(fixture.componentInstance.reconcilePtrResult()).toBe('boom');
    expect(fixture.componentInstance.reconcilePtrPending()).toBe(false);
  });
  it('keeps granted zone settings editable while locking fields and actions that affect other zones', async () => {
    const fixture = await createComponent(
      'zone-1',
      () => {
        zonesApiSpy.apiZonesIdGet.mockReturnValue(
          of({
            id: 'zone-1',
            name: 'example.com',
            type: ZoneTypeEnum.Primary,
            autoManagePtrRecords: true,
            ptrIpv4PrefixLength: 24,
            ptrIpv6PrefixLength: 64,
          }),
        );
      },
      true,
    );
    const root: HTMLElement = fixture.nativeElement;

    expect(root.querySelector<HTMLInputElement>('#zone-name')?.disabled).toBe(true);
    expect(root.querySelector<HTMLSelectElement>('#zone-type')?.disabled).toBe(true);
    expect(root.querySelector<HTMLSelectElement>('#zone-auto-ptr')?.disabled).toBe(true);
    expect(root.querySelector<HTMLInputElement>('#zone-ptr-ipv4-prefix')?.disabled).toBe(true);
    expect(root.querySelector<HTMLInputElement>('#zone-ptr-ipv6-prefix')?.disabled).toBe(true);
    expect(root.querySelector<HTMLTextAreaElement>('#zone-comments')?.disabled).toBe(false);
    expect(root.textContent).not.toContain('Reconcile PTR now');
    expect(root.textContent).not.toContain('Catalog membership');
    expect(root.textContent).toContain('Reconcile CAA now');
  });
});
