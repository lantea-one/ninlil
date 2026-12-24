import type { Mock } from 'vitest';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import {
  ClientGroupsService,
  DnsResourceRecordTypeEnum,
  RecordManagedByFeatureEnum,
  RecordsService,
  ZoneTypeEnum,
  ZonesService,
} from '../../../../api-client';
import { AuthService } from '../../../../core/auth/auth.service';
import { NotificationService } from '../../../../shared/notification/notification.service';
import { RecordFormComponent } from './record-form.component';

/**
 * This helper waits one macrotask so the component's async loads settle. The app is zoneless, so
 * `whenStable()` does not see them; `dashboard.component.spec.ts` explains this in full.
 */
function flushMicrotasks(): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, 0));
}

/**
 * These tests cover the record add and edit form: TTL validation, the SOA lock for an empty zone
 * and for an existing SOA, loading a record into the common fields and the type-specific form,
 * and saving. They use TestBed with spy-backed API services and a stubbed ActivatedRoute; the
 * A-record form is mounted for real through NgComponentOutlet.
 */
describe('RecordFormComponent', () => {
  let recordsApiSpy: {
    apiZonesZoneIdRecordsGet: Mock;
    apiZonesZoneIdRecordsIdGet: Mock;
    apiZonesZoneIdRecordsPost: Mock;
    apiZonesZoneIdRecordsIdPut: Mock;
  };
  let zonesApiSpy: { apiZonesIdGet: Mock };
  let groupsApi: Mock;
  let notificationSpy: { success: Mock; error: Mock };
  let navigateSpy: Mock;

  /**
   * This helper creates fresh spies with defaults, applies `configureApis` and then creates the
   * component. `ngOnInit` calls the APIs at once, so anything the initial load should see must be
   * set in `configureApis`, not afterwards.
   */
  async function createComponent(
    params: { zoneId: string; recordId?: string },
    configureApis?: () => void,
    canReadGroups = false,
  ) {
    recordsApiSpy = {
      apiZonesZoneIdRecordsGet: vi.fn(),
      apiZonesZoneIdRecordsIdGet: vi.fn(),
      apiZonesZoneIdRecordsPost: vi.fn(),
      apiZonesZoneIdRecordsIdPut: vi.fn(),
    };
    zonesApiSpy = { apiZonesIdGet: vi.fn() };
    notificationSpy = { success: vi.fn(), error: vi.fn() };

    zonesApiSpy.apiZonesIdGet.mockReturnValue(
      of({
        id: params.zoneId,
        name: 'example.com',
        type: ZoneTypeEnum.Primary,
        isDnssecSigned: false,
      }),
    );
    groupsApi = vi.fn().mockReturnValue(of({ items: [], totalCount: 0 }));
    recordsApiSpy.apiZonesZoneIdRecordsGet.mockReturnValue(
      of({ items: [], skip: 0, take: 1, totalCount: 3 }),
    );

    configureApis?.();

    await TestBed.configureTestingModule({
      imports: [RecordFormComponent],
      providers: [
        provideRouter([]),
        { provide: RecordsService, useValue: recordsApiSpy },
        { provide: ZonesService, useValue: zonesApiSpy },
        { provide: ClientGroupsService, useValue: { apiClientGroupsGet: groupsApi } },
        { provide: AuthService, useValue: { hasPermission: () => canReadGroups } },
        { provide: NotificationService, useValue: notificationSpy },
        {
          provide: ActivatedRoute,
          useValue: { snapshot: { paramMap: convertToParamMap(params) } },
        },
      ],
    }).compileComponents();

    navigateSpy = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);

    const fixture = TestBed.createComponent(RecordFormComponent);
    fixture.detectChanges();
    await flushMicrotasks();
    fixture.detectChanges();
    return fixture;
  }

  /** This helper returns the address control of the mounted `ARecordFormComponent`, so a test can fill it. */
  function addressControlOf(fixture: { componentInstance: unknown }) {
    return (
      fixture.componentInstance as unknown as {
        dataFormOutlet: () =>
          | {
              componentInstance: {
                form: { controls: { address: { setValue: (v: string) => void } } };
              };
            }
          | undefined;
      }
    ).dataFormOutlet()?.componentInstance.form.controls.address;
  }

  /** Loads an editable address with an optional policy and no dependency on the group directory. */
  function setupPolicyRecord(groupId: string | null, priority: number | null) {
    recordsApiSpy.apiZonesZoneIdRecordsIdGet.mockReturnValue(
      of({
        id: 'record-1',
        name: 'www.example.com',
        type: DnsResourceRecordTypeEnum.A,
        data: { address: '203.0.113.9' },
        clientGroupId: groupId,
        failoverPriority: priority,
      }),
    );
    recordsApiSpy.apiZonesZoneIdRecordsIdPut.mockReturnValue(of({ id: 'record-1' }));
  }

  /** Sends an edit through a native number input or select and lets Angular apply its value. */
  function changeField(
    fixture: { nativeElement: HTMLElement; detectChanges(): void },
    id: string,
    value: string,
    event: 'input' | 'change',
  ) {
    const field = fixture.nativeElement.querySelector<HTMLInputElement | HTMLSelectElement>(id);
    if (!field) throw new Error('Missing field ' + id);
    field.value = value;
    field.dispatchEvent(new Event(event));
    fixture.detectChanges();
  }

  it('offers enabled client groups and saves a scoped address at priority zero', async () => {
    const fixture = await createComponent(
      { zoneId: 'zone-1' },
      () => {
        groupsApi.mockReturnValue(
          of({
            items: [
              { id: 'staff', name: 'Staff' },
              { id: 'retired', name: 'Retired', isDisabled: true },
            ],
            totalCount: 2,
          }),
        );
        recordsApiSpy.apiZonesZoneIdRecordsPost.mockReturnValue(of({ id: 'record-1' }));
      },
      true,
    );

    const element: HTMLElement = fixture.nativeElement;
    expect(
      element.querySelector('#record-client-group option[value="staff"]')?.textContent?.trim(),
    ).toBe('Staff');
    expect(element.querySelector('#record-client-group option[value="retired"]')).toBeNull();
    fixture.componentInstance.form.patchValue({ name: 'www' });
    addressControlOf(fixture)?.setValue('203.0.113.9');
    changeField(fixture, '#record-client-group', 'staff', 'change');
    changeField(fixture, '#record-failover-priority', '0', 'input');
    await fixture.componentInstance.save();
    expect(recordsApiSpy.apiZonesZoneIdRecordsPost.mock.lastCall?.[0].body).toMatchObject({
      clientGroupId: 'staff',
      failoverPriority: 0,
    });
  });

  it('retains an unreadable group on ordinary edits and sends null when the operator clears policy', async () => {
    const fixture = await createComponent({ zoneId: 'zone-1', recordId: 'record-1' }, () =>
      setupPolicyRecord('saved-group', 50),
    );
    const element: HTMLElement = fixture.nativeElement;
    expect(element.querySelector<HTMLSelectElement>('#record-client-group')?.value).toBe(
      'saved-group',
    );
    expect(groupsApi).not.toHaveBeenCalled();
    await fixture.componentInstance.save();
    expect(recordsApiSpy.apiZonesZoneIdRecordsIdPut.mock.lastCall?.[0].body).not.toHaveProperty(
      'clientGroupId',
    );

    changeField(fixture, '#record-client-group', '', 'change');
    changeField(fixture, '#record-failover-priority', '', 'input');
    await fixture.componentInstance.save();
    expect(recordsApiSpy.apiZonesZoneIdRecordsIdPut.mock.lastCall?.[0].body).toMatchObject({
      clientGroupId: null,
      failoverPriority: null,
    });
  });

  it.each(['-1', '1.5', '65536', '1e'])('rejects invalid failover priority %s', async (value) => {
    const fixture = await createComponent({ zoneId: 'zone-1', recordId: 'record-1' }, () =>
      setupPolicyRecord(null, null),
    );
    const element: HTMLElement = fixture.nativeElement;
    expect(element.querySelector('#record-failover-priority')).not.toBeNull();
    changeField(fixture, '#record-failover-priority', value, 'input');
    await fixture.componentInstance.save();
    expect(recordsApiSpy.apiZonesZoneIdRecordsIdPut).not.toHaveBeenCalled();
  });

  it.each([
    ['signed primary', { isDnssecSigned: true }, {}],
    ['secondary', { type: ZoneTypeEnum.Secondary }, {}],
    ['dynamic record', {}, { dynamicRefreshedUtc: '2026-12-24T00:00:00Z' }],
    ['DHCP-managed record', {}, { managedByFeature: RecordManagedByFeatureEnum.Dhcp }],
  ])('keeps policy fields hidden for %s', async (_case, zone, record) => {
    const fixture = await createComponent(
      { zoneId: 'zone-1', recordId: 'record-1' },
      () => {
        zonesApiSpy.apiZonesIdGet.mockReturnValue(
          of({ id: 'zone-1', name: 'example.com', type: ZoneTypeEnum.Primary, ...zone }),
        );
        recordsApiSpy.apiZonesZoneIdRecordsIdGet.mockReturnValue(
          of({
            id: 'record-1',
            name: 'www.example.com',
            type: DnsResourceRecordTypeEnum.A,
            ...record,
          }),
        );
      },
      true,
    );
    const element: HTMLElement = fixture.nativeElement;
    expect(element.querySelector('#record-client-group')).toBeNull();
    expect(element.querySelector('#record-failover-priority')).toBeNull();
    expect(groupsApi).not.toHaveBeenCalled();
  });

  it('loads more groups after a page containing only disabled groups', async () => {
    const fixture = await createComponent(
      { zoneId: 'zone-1' },
      () => {
        groupsApi
          .mockReturnValueOnce(
            of({
              items: [{ id: 'disabled', name: 'Disabled group', isDisabled: true }],
              totalCount: 2,
            }),
          )
          .mockReturnValueOnce(
            of({
              items: [{ id: 'staff', name: 'Staff' }],
              totalCount: 2,
            }),
          );
      },
      true,
    );
    await fixture.componentInstance.loadGroups();
    fixture.detectChanges();
    const element: HTMLElement = fixture.nativeElement;
    expect(groupsApi).toHaveBeenLastCalledWith({ skip: 1, take: 100 });
    expect(
      element.querySelector('#record-client-group option[value="staff"]')?.textContent?.trim(),
    ).toBe('Staff');
  });

  it('keeps the saved scope and lets the operator retry when the group directory denies access', async () => {
    const { HttpErrorResponse } = await import('@angular/common/http');
    const fixture = await createComponent(
      { zoneId: 'zone-1', recordId: 'record-1' },
      () => {
        setupPolicyRecord('saved-group', null);
        groupsApi.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 403 })));
      },
      true,
    );
    const element: HTMLElement = fixture.nativeElement;
    expect(element.querySelector<HTMLSelectElement>('#record-client-group')?.value).toBe(
      'saved-group',
    );
    expect(element.textContent).toContain('Retry loading groups');
    await fixture.componentInstance.save();
    expect(recordsApiSpy.apiZonesZoneIdRecordsIdPut.mock.lastCall?.[0].body).not.toHaveProperty(
      'clientGroupId',
    );
  });

  it('rejects a timeToLiveSeconds value above 4294967295, the real 32-bit unsigned backend bound', async () => {
    const fixture = await createComponent({ zoneId: 'zone-1' });

    fixture.componentInstance.form.controls.timeToLiveSeconds.setValue(4294967296);
    expect(fixture.componentInstance.form.controls.timeToLiveSeconds.hasError('max')).toBe(true);

    fixture.componentInstance.form.controls.timeToLiveSeconds.setValue(4294967295);
    expect(fixture.componentInstance.form.controls.timeToLiveSeconds.hasError('max')).toBe(false);
  });

  it('create mode: leaves the type selector open when the zone already has records', async () => {
    const fixture = await createComponent({ zoneId: 'zone-1' });

    expect(fixture.componentInstance.isFirstRecordInZone()).toBe(false);
    expect(fixture.componentInstance.form.controls.type.disabled).toBe(false);
    expect(fixture.componentInstance.zoneName()).toBe('example.com');
  });

  it("create mode: forces and locks the type to SOA when the zone has zero records (RecordsController's own bootstrap rule)", async () => {
    const fixture = await createComponent({ zoneId: 'zone-1' }, () => {
      recordsApiSpy.apiZonesZoneIdRecordsGet.mockReturnValue(
        of({ items: [], skip: 0, take: 1, totalCount: 0 }),
      );
    });

    expect(fixture.componentInstance.isFirstRecordInZone()).toBe(true);
    expect(fixture.componentInstance.form.controls.type.value).toBe(DnsResourceRecordTypeEnum.Soa);
    expect(fixture.componentInstance.form.controls.type.disabled).toBe(true);
  });

  it('edit mode: populates every common field, the selected type, and the type-specific initial data', async () => {
    const fixture = await createComponent({ zoneId: 'zone-1', recordId: 'record-1' }, () => {
      recordsApiSpy.apiZonesZoneIdRecordsIdGet.mockReturnValue(
        of({
          id: 'record-1',
          zoneId: 'zone-1',
          name: 'www',
          type: DnsResourceRecordTypeEnum.A,
          timeToLiveSeconds: 300,
          data: { address: '203.0.113.9' },
          isDisabled: true,
          comments: 'existing note',
          excludeFromSync: true,
        }),
      );
    });

    expect(fixture.componentInstance.isEditMode).toBe(true);
    expect(fixture.componentInstance.form.getRawValue()).toEqual(
      expect.objectContaining({
        name: 'www',
        type: DnsResourceRecordTypeEnum.A,
        timeToLiveSeconds: 300,
        isDisabled: true,
        excludeFromSync: true,
        comments: 'existing note',
      }),
    );
    expect(fixture.componentInstance.initialRecordData()).toEqual({ address: '203.0.113.9' });
  });

  it("edit mode: locks the type selector for the zone's own SOA record", async () => {
    const fixture = await createComponent({ zoneId: 'zone-1', recordId: 'record-1' }, () => {
      recordsApiSpy.apiZonesZoneIdRecordsIdGet.mockReturnValue(
        of({
          id: 'record-1',
          zoneId: 'zone-1',
          name: '@',
          type: DnsResourceRecordTypeEnum.Soa,
          timeToLiveSeconds: 3600,
          data: {
            primaryNameServer: 'ns1.example.com.',
            responsiblePersonMailbox: 'admin.example.com.',
            serial: 1,
            refreshSeconds: 3600,
            retrySeconds: 900,
            expireSeconds: 1209600,
            minimumTtlSeconds: 3600,
          },
          isDisabled: false,
          excludeFromSync: false,
        }),
      );
    });

    expect(fixture.componentInstance.form.controls.type.disabled).toBe(true);
  });

  it('create mode: does not offer SOA among the types when the zone already has records', async () => {
    const fixture = await createComponent({ zoneId: 'zone-1' });

    expect(fixture.componentInstance.typeOptions()).not.toContain(DnsResourceRecordTypeEnum.Soa);
    expect(fixture.componentInstance.typeOptions()).toContain(DnsResourceRecordTypeEnum.A);
    const options = Array.from(
      (fixture.nativeElement as HTMLElement).querySelectorAll('#record-type option'),
    ).map((option) => option.textContent?.trim());
    expect(options).not.toContain('SOA');
  });

  it('edit mode: does not offer SOA among the types when editing an A record', async () => {
    const fixture = await createComponent({ zoneId: 'zone-1', recordId: 'record-1' }, () => {
      recordsApiSpy.apiZonesZoneIdRecordsIdGet.mockReturnValue(
        of({
          id: 'record-1',
          zoneId: 'zone-1',
          name: 'www',
          type: DnsResourceRecordTypeEnum.A,
          timeToLiveSeconds: 300,
          data: { address: '203.0.113.9' },
          isDisabled: false,
          excludeFromSync: false,
        }),
      );
    });

    expect(fixture.componentInstance.typeOptions()).not.toContain(DnsResourceRecordTypeEnum.Soa);
    expect(fixture.componentInstance.typeOptions()).toContain(DnsResourceRecordTypeEnum.A);
  });

  it('create mode: offers only SOA, selected and disabled, for an empty zone', async () => {
    const fixture = await createComponent({ zoneId: 'zone-1' }, () => {
      recordsApiSpy.apiZonesZoneIdRecordsGet.mockReturnValue(
        of({ items: [], skip: 0, take: 1, totalCount: 0 }),
      );
    });

    expect(fixture.componentInstance.typeOptions()).toEqual([DnsResourceRecordTypeEnum.Soa]);
    expect(fixture.componentInstance.form.controls.type.value).toBe(DnsResourceRecordTypeEnum.Soa);
    expect(fixture.componentInstance.form.controls.type.disabled).toBe(true);
  });

  it('edit mode: offers only SOA, selected and disabled, when editing the SOA', async () => {
    const fixture = await createComponent({ zoneId: 'zone-1', recordId: 'record-1' }, () => {
      recordsApiSpy.apiZonesZoneIdRecordsIdGet.mockReturnValue(
        of({
          id: 'record-1',
          zoneId: 'zone-1',
          name: '@',
          type: DnsResourceRecordTypeEnum.Soa,
          timeToLiveSeconds: 3600,
          data: {},
          isDisabled: false,
          excludeFromSync: false,
        }),
      );
    });

    expect(fixture.componentInstance.typeOptions()).toEqual([DnsResourceRecordTypeEnum.Soa]);
    expect(fixture.componentInstance.form.controls.type.value).toBe(DnsResourceRecordTypeEnum.Soa);
    expect(fixture.componentInstance.form.controls.type.disabled).toBe(true);
  });

  it("save() in create mode POSTs the common fields plus the mounted type form's own data, then navigates to the record list", async () => {
    const fixture = await createComponent({ zoneId: 'zone-1' }, () => {
      recordsApiSpy.apiZonesZoneIdRecordsPost.mockReturnValue(
        of({ id: 'new-record', zoneId: 'zone-1' }),
      );
    });
    fixture.componentInstance.form.patchValue({ name: 'www', timeToLiveSeconds: 600 });

    // The default type is A, so NgComponentOutlet mounts ARecordFormComponent. Filling its
    // address field exercises the dynamic mount, not a stand-in.
    addressControlOf(fixture)?.setValue('203.0.113.5');
    fixture.detectChanges();

    await fixture.componentInstance.save();

    expect(recordsApiSpy.apiZonesZoneIdRecordsPost).toHaveBeenCalledWith({
      zoneId: 'zone-1',
      body: expect.objectContaining({
        name: 'www.example.com',
        type: DnsResourceRecordTypeEnum.A,
        timeToLiveSeconds: 600,
        data: { address: '203.0.113.5' },
      }),
    });
    expect(notificationSpy.success).toHaveBeenCalled();
    expect(navigateSpy).toHaveBeenCalledWith(['/zones', 'zone-1', 'records']);
  });

  it('save() sends a short name with the zone appended and a full name unchanged', async () => {
    const fixture = await createComponent({ zoneId: 'zone-1' }, () => {
      recordsApiSpy.apiZonesZoneIdRecordsPost.mockReturnValue(of({ id: 'r', zoneId: 'zone-1' }));
    });
    addressControlOf(fixture)?.setValue('203.0.113.5');

    fixture.componentInstance.form.patchValue({ name: 'www' });
    fixture.detectChanges();
    expect(fixture.componentInstance.storedName()).toBe('www.example.com');
    expect(fixture.nativeElement.querySelector('.stored-name').textContent).toContain(
      'www.example.com',
    );
    await fixture.componentInstance.save();

    fixture.componentInstance.form.patchValue({ name: 'www.example.com' });
    fixture.detectChanges();
    expect(fixture.componentInstance.storedName()).toBe('www.example.com');
    await fixture.componentInstance.save();

    const names = recordsApiSpy.apiZonesZoneIdRecordsPost.mock.calls.map(
      (args) => args[0].body.name,
    );
    expect(names).toEqual(['www.example.com', 'www.example.com']);
  });

  it('save() shows an error message and does not navigate when the backend rejects the request', async () => {
    const { HttpErrorResponse } = await import('@angular/common/http');
    const fixture = await createComponent({ zoneId: 'zone-1' }, () => {
      recordsApiSpy.apiZonesZoneIdRecordsPost.mockReturnValue(
        throwError(
          () =>
            new HttpErrorResponse({ error: 'A conflicting record already exists.', status: 409 }),
        ),
      );
    });
    fixture.componentInstance.form.patchValue({ name: 'www' });

    addressControlOf(fixture)?.setValue('203.0.113.5');
    fixture.detectChanges();

    await fixture.componentInstance.save();

    expect(fixture.componentInstance.errorMessage()).toBe('A conflicting record already exists.');
    expect(navigateSpy).not.toHaveBeenCalled();
  });

  it('save() does nothing while the form is invalid', async () => {
    const fixture = await createComponent({ zoneId: 'zone-1' });
    fixture.componentInstance.form.patchValue({ name: '' });

    await fixture.componentInstance.save();

    expect(recordsApiSpy.apiZonesZoneIdRecordsPost).not.toHaveBeenCalled();
  });
});
