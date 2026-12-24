import { DatePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { CdkTableModule } from '@angular/cdk/table';
import { ActivatedRoute, RouterLink } from '@angular/router';
import {
  BadgeComponent,
  ButtonDirective,
  SpinnerComponent,
  TableDirective,
  TooltipDirective,
} from '@coreui/angular';
import { IconDirective } from '@coreui/icons-angular';
import { firstValueFrom } from 'rxjs';
import {
  DnsResourceRecordTypeEnum,
  RecordDetail,
  RecordsService,
  ZoneFileImportResult,
  ZoneTypeEnum,
  ZonesService,
} from '../../../../api-client';
import {
  ConfirmDialogComponent,
  ConfirmDialogData,
} from '../../../../shared/confirm-dialog/confirm-dialog.component';
import {
  CoreuiPaginationComponent,
  PageChangeEvent,
} from '../../../../shared/coreui-pagination/coreui-pagination.component';
import { EmptyStateComponent } from '../../../../shared/empty-state/empty-state.component';
import { extractErrorMessage } from '../../../../shared/http-error/http-error.util';
import { NotificationService } from '../../../../shared/notification/notification.service';
import { IfPermissionDirective } from '../../../../shared/if-permission/if-permission.directive';
import { DEFAULT_PAGE_SIZE } from '../../../../shared/pagination/default-page-size';
import { AuthService } from '../../../../core/auth/auth.service';
import {
  isLocallyOriginatedZoneType,
  supportsDynamicUpdate,
  zoneTypeAllowsWrites,
} from '../../zone.model';
import { ZoneFileImportDialogComponent } from '../../zone-file-import-dialog/zone-file-import-dialog.component';
import { triggerBlobDownload } from '../../../backup/backup.model';

/**
 * This component is a zone's records page (`/zones/:zoneId/records`). It lists the zone's records
 * a page at a time through `GET /api/zones/{zoneId}/records` with server-side `skip`/`take`, and
 * shows the zone name from `GET /api/zones/{id}`. Reading needs `zones:read`. With `zones:write`
 * the operator can add and edit records (`RecordFormComponent`), enable or disable one (a
 * one-field `PATCH`), delete one and scavenge expired dynamic records in aging-enabled zones.
 * `RecordsController.Delete` refuses to delete the SOA with a
 * 409, so the SOA row's delete button is disabled with a tooltip saying why.
 */
@Component({
  selector: 'app-record-list',
  imports: [
    IfPermissionDirective,
    RouterLink,
    CdkTableModule,
    DatePipe,
    BadgeComponent,
    ButtonDirective,
    SpinnerComponent,
    TableDirective,
    TooltipDirective,
    IconDirective,
    CoreuiPaginationComponent,
    ConfirmDialogComponent,
    ZoneFileImportDialogComponent,
    EmptyStateComponent,
  ],
  templateUrl: './record-list.component.html',
  styleUrl: './record-list.component.scss',
})
export class RecordListComponent {
  private readonly route = inject(ActivatedRoute);
  private readonly recordsApi = inject(RecordsService);
  private readonly zonesApi = inject(ZonesService);
  private readonly notification = inject(NotificationService);
  private readonly authService = inject(AuthService);
  private readonly zoneType = signal<ZoneTypeEnum | null>(null);

  /** Catalog records stay readable to restricted operators while record changes are hidden. */
  readonly canWriteZone = computed(
    () =>
      this.authService.hasPermission('zones:write') &&
      zoneTypeAllowsWrites(this.zoneType(), this.authService.zonesRestricted()),
  );

  /** Whether this saved zone supports on-demand scavenging. */
  readonly zoneAllowsScavenging = signal(false);

  /** Whether a scavenging confirmation or request is pending. */
  readonly scavengingPending = signal(false);

  /** Whether {@link ConfirmDialogComponent} is currently shown for this list's pending record delete. */
  readonly confirmDialogVisible = signal(false);

  /** The text {@link ConfirmDialogComponent} is currently showing, if any. */
  readonly confirmDialogData = signal<ConfirmDialogData | null>(null);

  /** Resolves the {@link confirm} promise currently awaiting the operator's choice, if any. */
  private confirmResolve: ((confirmed: boolean) => void) | null = null;

  /** The `Soa` record type, for the template's "is this the SOA row?" check. */
  readonly soaType = DnsResourceRecordTypeEnum.Soa;

  readonly zoneId = this.route.snapshot.paramMap.get('zoneId') ?? '';

  readonly displayedColumns = ['name', 'type', 'ttl', 'disabled', 'actions'];

  /** Whether the saved zone accepts changes from a master file. */
  readonly zoneAllowsImport = signal(false);
  /** Whether the zone-file import dialog is open. */
  readonly importing = signal(false);
  /** Prevents overlapping requests for the same zone file. */
  readonly exporting = signal(false);

  readonly zoneName = signal<string | null>(null);

  /** The zone's apex alias target, shown separately from its stored address records. */
  readonly anameTarget = signal<string | null>(null);
  readonly records = signal<RecordDetail[]>([]);
  readonly totalCount = signal(0);
  readonly pageSize = signal(DEFAULT_PAGE_SIZE);
  readonly pageIndex = signal(0);
  readonly loading = signal(true);
  readonly errorMessage = signal<string | null>(null);

  constructor() {
    void this.loadZone();
    void this.loadPage();
  }

  /** This method reloads the current page after a {@link CoreuiPaginationComponent} page/size change. */
  async onPageChange(event: PageChangeEvent): Promise<void> {
    this.pageIndex.set(event.pageIndex);
    this.pageSize.set(event.pageSize);
    await this.loadPage();
  }

  /** This method flips a record's `isDisabled` flag with a one-field RFC 7396 merge patch. */
  async toggleDisabled(record: RecordDetail): Promise<void> {
    if (!record.id || !this.canWriteZone()) return;

    try {
      await firstValueFrom(
        this.recordsApi.apiZonesZoneIdRecordsIdPatch({
          zoneId: this.zoneId,
          id: record.id,
          body: { isDisabled: !record.isDisabled },
        }),
      );
      await this.loadPage();
      this.notification.success(record.isDisabled ? 'Record enabled.' : 'Record disabled.');
    } catch (error) {
      this.notification.error(extractErrorMessage(error, 'Could not update this record.'));
    }
  }

  /** Confirms the removal of stale dynamic records and calls the zone's scavenge endpoint. */
  async scavenge(): Promise<void> {
    if (
      !this.canWriteZone() ||
      !this.zoneAllowsScavenging() ||
      this.scavengingPending() ||
      this.confirmDialogVisible()
    )
      return;

    this.scavengingPending.set(true);
    try {
      const confirmed = await this.confirm({
        title: 'Scavenge stale records now?',
        message:
          'This permanently removes dynamic records past both aging intervals. Static records are kept.',
        confirmLabel: 'Scavenge now',
      });
      if (!confirmed) return;

      const result = await firstValueFrom(
        this.zonesApi.apiZonesIdScavengePost({ id: this.zoneId }),
      );
      const deleted = result.deletedRecords ?? 0;
      if (deleted > 0) {
        this.pageIndex.set(0);
        await this.loadPage();
      }
      this.notification.success(
        deleted === 0
          ? 'No stale records removed.'
          : `Removed ${deleted} stale ${deleted === 1 ? 'record' : 'records'}.`,
      );
    } catch (error) {
      this.notification.error(extractErrorMessage(error, 'Could not scavenge stale records.'));
    } finally {
      this.scavengingPending.set(false);
    }
  }

  /** This method asks for confirmation, then deletes a record. It ignores the SOA, which the server will not delete. */
  async deleteRecord(record: RecordDetail): Promise<void> {
    if (
      !record.id ||
      !this.canWriteZone() ||
      record.type === this.soaType ||
      this.confirmDialogVisible()
    )
      return;

    const confirmed = await this.confirm({
      title: `Delete this ${record.type} record?`,
      message: `This permanently removes ${record.name} (${record.type}). This cannot be undone.`,
    });

    if (!confirmed) return;

    try {
      await firstValueFrom(
        this.recordsApi.apiZonesZoneIdRecordsIdDelete({ zoneId: this.zoneId, id: record.id }),
      );
      this.notification.success('Record deleted.');
      await this.loadPage();
    } catch (error) {
      this.notification.error(extractErrorMessage(error, 'Could not delete this record.'));
    }
  }

  /**
   * This method shows {@link ConfirmDialogComponent} with the given text and resolves once the
   * operator confirms or dismisses it.
   */
  private confirm(data: ConfirmDialogData): Promise<boolean> {
    this.confirmDialogData.set(data);
    this.confirmDialogVisible.set(true);
    return new Promise<boolean>((resolve) => {
      this.confirmResolve = resolve;
    });
  }

  /** This method runs once {@link ConfirmDialogComponent} resolves, hiding it and settling the pending {@link confirm} promise. */
  onConfirmDialogResolved(confirmed: boolean): void {
    this.confirmDialogVisible.set(false);
    this.confirmResolve?.(confirmed);
    this.confirmResolve = null;
  }

  /** Downloads the text/dns response with the current zone name as the file name. */
  async exportZoneFile(): Promise<void> {
    if (!this.zoneId || this.exporting() || !this.authService.hasPermission('zones:read')) return;

    this.exporting.set(true);
    try {
      const body: unknown = await firstValueFrom(
        this.zonesApi.apiZonesIdExportGet({ id: this.zoneId }),
      );
      const blob = typeof body === 'string' ? new Blob([body], { type: 'text/dns' }) : body;
      if (!(blob instanceof Blob)) {
        this.notification.error('The server did not return a zone file.');
        return;
      }
      const name = (this.zoneName() || 'zone').replace(/[^a-zA-Z0-9._-]/g, '_');
      triggerBlobDownload(blob, name + '.dns');
    } catch (error) {
      this.notification.error(extractErrorMessage(error, 'Could not export this zone.'));
    } finally {
      this.exporting.set(false);
    }
  }

  /** Refreshes record counts after the server applies the zone file. */
  async onImported(result: ZoneFileImportResult): Promise<void> {
    this.importing.set(false);
    this.notification.success('Imported records into ' + result.origin + '.');
    this.pageIndex.set(0);
    await this.loadPage();
  }

  private async loadZone(): Promise<void> {
    try {
      const zone = await firstValueFrom(this.zonesApi.apiZonesIdGet({ id: this.zoneId }));
      this.zoneName.set(zone.name ?? null);
      this.zoneType.set(zone.type ?? null);
      this.anameTarget.set(zone.anameTarget ?? null);
      this.zoneAllowsImport.set(!!zone.type && isLocallyOriginatedZoneType(zone.type));
      this.zoneAllowsScavenging.set(
        !!zone.agingEnabled && !!zone.type && supportsDynamicUpdate(zone.type),
      );
    } catch {
      // The record list load reports a missing zone.
    }
  }

  private async loadPage(): Promise<void> {
    this.loading.set(true);
    this.errorMessage.set(null);

    try {
      const page = await firstValueFrom(
        this.recordsApi.apiZonesZoneIdRecordsGet({
          zoneId: this.zoneId,
          skip: this.pageIndex() * this.pageSize(),
          take: this.pageSize(),
        }),
      );
      this.records.set(page.items ?? []);
      this.totalCount.set(page.totalCount ?? 0);
    } catch (error) {
      this.errorMessage.set(extractErrorMessage(error, 'Could not load records.'));
    } finally {
      this.loading.set(false);
    }
  }
}
