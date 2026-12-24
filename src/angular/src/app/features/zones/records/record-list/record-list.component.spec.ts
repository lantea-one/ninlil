import type { Mock } from 'vitest';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { of } from 'rxjs';
import {
  DnsResourceRecordTypeEnum,
  RecordsService,
  ZoneTypeEnum,
  ZonesService,
} from '../../../../api-client';
import { AuthService } from '../../../../core/auth/auth.service';
import { NotificationService } from '../../../../shared/notification/notification.service';
import { RecordListComponent } from './record-list.component';

function flushMicrotasks(): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, 0));
}

/**
 * These tests cover a zone's record list: loading the zone name and first page, paging, the
 * enable/disable toggle and the delete rules for SOA and other records. They use TestBed with
 * spy-backed `RecordsService`, `ZonesService` and `NotificationService` and a stubbed
 * ActivatedRoute.
 */
describe('RecordListComponent', () => {
  let recordsApiSpy: {
    apiZonesZoneIdRecordsGet: Mock;
    apiZonesZoneIdRecordsIdPatch: Mock;
    apiZonesZoneIdRecordsIdDelete: Mock;
  };
  let zonesApiSpy: {
    apiZonesIdGet: Mock;
    apiZonesIdScavengePost: Mock;
    apiZonesIdExportGet: Mock;
  };
  let notificationSpy: { success: Mock; error: Mock };

  /** Loads an aging-enabled primary zone with one static and one dynamic record. */
  async function createComponent(
    canWrite = true,
    anameTarget: string | null = null,
    type = ZoneTypeEnum.Primary as ZoneTypeEnum,
    restricted = false,
  ) {
    recordsApiSpy = {
      apiZonesZoneIdRecordsGet: vi.fn(),
      apiZonesZoneIdRecordsIdPatch: vi.fn(),
      apiZonesZoneIdRecordsIdDelete: vi.fn(),
    };
    zonesApiSpy = {
      apiZonesIdGet: vi.fn(),
      apiZonesIdScavengePost: vi.fn(),
      apiZonesIdExportGet: vi.fn(),
    };
    notificationSpy = { success: vi.fn(), error: vi.fn() };

    zonesApiSpy.apiZonesIdGet.mockReturnValue(
      of({
        id: 'zone-1',
        name: 'example.com',
        agingEnabled: true,
        type,
        anameTarget,
      }),
    );
    recordsApiSpy.apiZonesZoneIdRecordsGet.mockReturnValue(
      of({
        items: [
          {
            id: 'record-1',
            zoneId: 'zone-1',
            name: '@',
            type: DnsResourceRecordTypeEnum.Soa,
            timeToLiveSeconds: 3600,
            isDisabled: false,
          },
          {
            id: 'record-2',
            zoneId: 'zone-1',
            name: 'www',
            type: DnsResourceRecordTypeEnum.A,
            timeToLiveSeconds: 300,
            dynamicRefreshedUtc: '2026-01-02T12:00:00Z',
            isDisabled: false,
          },
        ],
        skip: 0,
        take: 25,
        totalCount: 2,
      }),
    );

    await TestBed.configureTestingModule({
      imports: [RecordListComponent],
      providers: [
        provideRouter([]),
        { provide: RecordsService, useValue: recordsApiSpy },
        { provide: ZonesService, useValue: zonesApiSpy },
        { provide: NotificationService, useValue: notificationSpy },
        {
          provide: ActivatedRoute,
          useValue: { snapshot: { paramMap: convertToParamMap({ zoneId: 'zone-1' }) } },
        },
      ],
    }).compileComponents();

    vi.spyOn(TestBed.inject(AuthService), 'hasPermission').mockImplementation(
      (permission) => permission !== 'zones:write' || canWrite,
    );
    if (restricted) {
      TestBed.inject(AuthService).applySsoAccessToken(
        `x.${btoa(JSON.stringify({ 'https://ninlil.one/claims/zones-restricted': 'true' }))}.x`,
      );
    }
    const fixture = TestBed.createComponent(RecordListComponent);
    fixture.detectChanges();
    await flushMicrotasks();
    fixture.detectChanges();
    return fixture;
  }

  it('shows a local address and its scope and priority to a read-only operator', async () => {
    const fixture = await createComponent(false);
    const scoped = {
      id: 'local',
      name: 'www',
      type: DnsResourceRecordTypeEnum.A,
      data: { address: '192.0.2.7' },
      clientGroupId: '00000000-0000-4000-8000-000000000001',
      failoverPriority: 0,
    };
    fixture.componentInstance.records.set([scoped]);
    fixture.detectChanges();
    const element: HTMLElement = fixture.nativeElement;
    const row = element.querySelector('tr[cdk-row]');
    expect(row?.textContent).toContain('192.0.2.7');
    expect(row?.textContent).toContain('00000000-0000-4000-8000-000000000001');
    expect(row?.textContent).toContain('Failover priority 0');
  });

  it('shows the apex alias target to a read-only operator', async () => {
    const fixture = await createComponent(false, 'target.example.net.');
    const element: HTMLElement = fixture.nativeElement;
    expect(element.querySelector('#zone-apex-alias code')?.textContent).toBe('target.example.net.');
    expect(element.textContent).not.toContain('Add record');
  });

  it('shows the refresh timestamp only for the dynamic record', async () => {
    const fixture = await createComponent(false);
    const element: HTMLElement = fixture.nativeElement;
    const timestamp = element.querySelector('time');
    expect(element.querySelectorAll('time').length).toBe(1);
    expect(timestamp?.getAttribute('datetime')).toBe('2026-01-02T12:00:00Z');
    expect(timestamp?.closest('td')?.textContent).toContain('Dynamic, refreshed');
  });

  it('lets a read-only user export the zone file and hides import', async () => {
    const fixture = await createComponent(false);
    const element: HTMLElement = fixture.nativeElement;
    const exportButton = element.querySelector<HTMLButtonElement>('#zone-file-export');
    expect(element.querySelector('#zone-file-import')).toBeNull();
    expect(exportButton).not.toBeNull();
    const text = '$ORIGIN example.com.\nwww 60 IN A 192.0.2.1';
    zonesApiSpy.apiZonesIdExportGet.mockReturnValue(of(text));
    const objectUrl = vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:zone-file');
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => {});
    const download = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});
    await fixture.componentInstance.exportZoneFile();
    expect(zonesApiSpy.apiZonesIdExportGet).toHaveBeenCalledExactlyOnceWith({ id: 'zone-1' });
    const file = objectUrl.mock.lastCall![0] as Blob;
    expect(await file.text()).toBe(text);
    expect(file.type).toBe('text/dns');
    expect(download).toHaveBeenCalledTimes(1);
  });

  it('hides and rejects scavenging for a caller without zones:write', async () => {
    const fixture = await createComponent(false);
    const element: HTMLElement = fixture.nativeElement;
    expect(element.textContent).not.toContain('Scavenge now');
    await fixture.componentInstance.scavenge();
    expect(zonesApiSpy.apiZonesIdScavengePost).not.toHaveBeenCalled();
  });

  it('scavenges only after confirmation and reloads the list when records are removed', async () => {
    const fixture = await createComponent();
    const element: HTMLElement = fixture.nativeElement;
    expect(element.textContent).toContain('Scavenge now');
    zonesApiSpy.apiZonesIdScavengePost.mockReturnValue(of({ deletedRecords: 1 }));
    recordsApiSpy.apiZonesZoneIdRecordsGet.mockClear();

    const request = fixture.componentInstance.scavenge();
    expect(zonesApiSpy.apiZonesIdScavengePost).not.toHaveBeenCalled();
    fixture.componentInstance.onConfirmDialogResolved(true);
    await request;

    expect(zonesApiSpy.apiZonesIdScavengePost).toHaveBeenCalledExactlyOnceWith({ id: 'zone-1' });
    expect(recordsApiSpy.apiZonesZoneIdRecordsGet).toHaveBeenCalledTimes(1);
    expect(notificationSpy.success).toHaveBeenCalledWith('Removed 1 stale record.');
  });

  it('loads the zone name and the first page of records on init', async () => {
    const fixture = await createComponent();

    expect(fixture.componentInstance.zoneName()).toBe('example.com');
    expect(fixture.componentInstance.records().length).toBe(2);
    expect(fixture.componentInstance.totalCount()).toBe(2);
  });

  it('onPageChange() requests the correctly offset skip/take for this zone', async () => {
    const fixture = await createComponent();

    await fixture.componentInstance.onPageChange({ pageIndex: 1, pageSize: 10 });

    expect(recordsApiSpy.apiZonesZoneIdRecordsGet).toHaveBeenCalledWith({
      zoneId: 'zone-1',
      skip: 10,
      take: 10,
    });
  });

  it("deleteRecord() refuses to even prompt for the zone's own SOA record", async () => {
    const fixture = await createComponent();

    await fixture.componentInstance.deleteRecord(fixture.componentInstance.records()[0]);

    expect(fixture.componentInstance.confirmDialogVisible()).toBe(false);
    expect(recordsApiSpy.apiZonesZoneIdRecordsIdDelete).not.toHaveBeenCalled();
  });

  it('deleteRecord() deletes a non-SOA record once confirmed, then reloads the page', async () => {
    const fixture = await createComponent();
    recordsApiSpy.apiZonesZoneIdRecordsIdDelete.mockReturnValue(of(undefined));

    const deletePromise = fixture.componentInstance.deleteRecord(
      fixture.componentInstance.records()[1],
    );
    fixture.componentInstance.onConfirmDialogResolved(true);
    await deletePromise;

    expect(recordsApiSpy.apiZonesZoneIdRecordsIdDelete).toHaveBeenCalledWith({
      zoneId: 'zone-1',
      id: 'record-2',
    });
    expect(notificationSpy.success).toHaveBeenCalled();
  });

  it('toggleDisabled() sends a single-field merge patch, then reloads the page', async () => {
    const fixture = await createComponent();
    recordsApiSpy.apiZonesZoneIdRecordsIdPatch.mockReturnValue(of(undefined));

    await fixture.componentInstance.toggleDisabled(fixture.componentInstance.records()[1]);

    expect(recordsApiSpy.apiZonesZoneIdRecordsIdPatch).toHaveBeenCalledWith({
      zoneId: 'zone-1',
      id: 'record-2',
      body: { isDisabled: true },
    });
  });
  it.each([ZoneTypeEnum.Catalog, ZoneTypeEnum.SecondaryCatalog])(
    'offers export and no record changes for a restricted editor on a %s zone',
    async (type) => {
      const fixture = await createComponent(true, null, type, true);
      const root: HTMLElement = fixture.nativeElement;

      expect(root.querySelector('#zone-file-export')).not.toBeNull();
      expect(root.querySelector('a[href="/zones/zone-1/records/new"]')).toBeNull();
      expect(root.querySelector('[aria-label="Edit record"]')).toBeNull();
      expect(root.querySelector('[aria-label="Delete record"]')).toBeNull();
      expect(root.querySelector<HTMLButtonElement>('td button')?.disabled).toBe(true);
    },
  );
});
