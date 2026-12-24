import { AuthService } from '../../../core/auth/auth.service';
import { Component, inject, signal } from '@angular/core';
import { CdkTableModule } from '@angular/cdk/table';
import { RouterLink } from '@angular/router';
import {
  BadgeComponent,
  ButtonDirective,
  SpinnerComponent,
  TableDirective,
  TooltipDirective,
} from '@coreui/angular';
import { IconDirective } from '@coreui/icons-angular';
import { firstValueFrom } from 'rxjs';
import { ZoneDetail, ZoneFileImportResult, ZonesService } from '../../../api-client';
import {
  ConfirmDialogComponent,
  ConfirmDialogData,
} from '../../../shared/confirm-dialog/confirm-dialog.component';
import {
  CoreuiPaginationComponent,
  PageChangeEvent,
} from '../../../shared/coreui-pagination/coreui-pagination.component';
import { EmptyStateComponent } from '../../../shared/empty-state/empty-state.component';
import { extractErrorMessage } from '../../../shared/http-error/http-error.util';
import { NotificationService } from '../../../shared/notification/notification.service';
import { IfPermissionDirective } from '../../../shared/if-permission/if-permission.directive';
import { zoneTypeAllowsWrites } from '../zone.model';
import { DEFAULT_PAGE_SIZE } from '../../../shared/pagination/default-page-size';
import { ZoneFileImportDialogComponent } from '../zone-file-import-dialog/zone-file-import-dialog.component';

/**
 * This component is the Zones page (`/zones`). It lists every zone a page at a time through
 * `GET /api/zones` with server-side `skip`/`take`, and links to each zone's records, DNSSEC keys
 * and edit form (`ZoneFormComponent`). Reading needs `zones:read`. With `zones:write` the operator
 * can also create, enable or disable a zone (a one-field `PATCH /api/zones/{id}`) and delete one
 * (`DELETE /api/zones/{id}`). The delete confirmation warns that the backend also removes the
 * zone's records and DNSSEC keys. The DNSSEC column shows a lock for the signed state and a warning
 * icon for a zone marked signed that the server currently serves unsigned (the zone's
 * `dnssecServedUnsigned` flag, which describes the node that answered).
 */
@Component({
  selector: 'app-zone-list',
  imports: [
    IfPermissionDirective,
    RouterLink,
    CdkTableModule,
    ButtonDirective,
    BadgeComponent,
    SpinnerComponent,
    TableDirective,
    TooltipDirective,
    IconDirective,
    CoreuiPaginationComponent,
    ConfirmDialogComponent,
    ZoneFileImportDialogComponent,
    EmptyStateComponent,
  ],
  templateUrl: './zone-list.component.html',
  styleUrl: './zone-list.component.scss',
})
export class ZoneListComponent {
  private readonly auth = inject(AuthService);
  /** Controls creation links and the empty state for accounts limited to assigned zones. */
  readonly zonesRestricted = this.auth.zonesRestricted;

  private readonly zonesApi = inject(ZonesService);
  private readonly notification = inject(NotificationService);

  /** Whether {@link ConfirmDialogComponent} is currently shown for this list's pending delete. */
  readonly confirmDialogVisible = signal(false);

  /** The text {@link ConfirmDialogComponent} is currently showing, if any. */
  readonly confirmDialogData = signal<ConfirmDialogData | null>(null);

  /** Resolves the {@link confirm} promise currently awaiting the operator's choice, if any. */
  private confirmResolve: ((confirmed: boolean) => void) | null = null;

  readonly displayedColumns = ['name', 'type', 'dnssec', 'disabled', 'actions'];

  /** Opens the dry-run workflow for a new primary zone. */
  readonly creatingFromFile = signal(false);

  readonly zones = signal<ZoneDetail[]>([]);
  readonly totalCount = signal(0);
  readonly pageSize = signal(DEFAULT_PAGE_SIZE);
  readonly pageIndex = signal(0);
  readonly loading = signal(true);
  readonly errorMessage = signal<string | null>(null);

  constructor() {
    void this.loadPage();
  }

  /** This method reloads the current page after a {@link CoreuiPaginationComponent} page/size change. */
  async onPageChange(event: PageChangeEvent): Promise<void> {
    this.pageIndex.set(event.pageIndex);
    this.pageSize.set(event.pageSize);
    await this.loadPage();
  }

  /** Whether the operator can edit this row as well as inspect it. */
  canWriteZone(zone: ZoneDetail): boolean {
    return (
      this.auth.hasPermission('zones:write') &&
      zoneTypeAllowsWrites(zone.type, this.zonesRestricted())
    );
  }

  /** This method flips a zone's `isDisabled` flag with a one-field RFC 7396 merge patch. */
  async toggleDisabled(zone: ZoneDetail): Promise<void> {
    if (!zone.id || !this.canWriteZone(zone)) return;

    try {
      await firstValueFrom(
        this.zonesApi.apiZonesIdPatch({ id: zone.id, body: { isDisabled: !zone.isDisabled } }),
      );
      await this.loadPage();
      this.notification.success(zone.isDisabled ? 'Zone enabled.' : 'Zone disabled.');
    } catch (error) {
      this.notification.error(extractErrorMessage(error, 'Could not update this zone.'));
    }
  }

  /** This method asks for confirmation, then deletes a zone with its records and DNSSEC keys. */
  async deleteZone(zone: ZoneDetail): Promise<void> {
    if (!zone.id || !this.canWriteZone(zone)) return;

    const confirmed = await this.confirm({
      title: `Delete ${zone.name}?`,
      message:
        'This permanently deletes the zone, every record it contains (including its own SOA), and every DNSSEC key belonging to it. This cannot be undone.',
    });

    if (!confirmed) return;

    try {
      await firstValueFrom(this.zonesApi.apiZonesIdDelete({ id: zone.id }));
      this.notification.success('Zone deleted.');
      await this.loadPage();
    } catch (error) {
      this.notification.error(extractErrorMessage(error, 'Could not delete this zone.'));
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

  /** Refreshes the zone list once the server creates a zone from its file. */
  async onCreatedFromFile(result: ZoneFileImportResult): Promise<void> {
    this.creatingFromFile.set(false);
    this.notification.success('Created zone ' + result.origin + '.');
    this.pageIndex.set(0);
    await this.loadPage();
  }

  private async loadPage(): Promise<void> {
    this.loading.set(true);
    this.errorMessage.set(null);

    try {
      const page = await firstValueFrom(
        this.zonesApi.apiZonesGet({
          skip: this.pageIndex() * this.pageSize(),
          take: this.pageSize(),
        }),
      );
      this.zones.set(page.items ?? []);
      this.totalCount.set(page.totalCount ?? 0);
    } catch (error) {
      this.errorMessage.set(extractErrorMessage(error, 'Could not load zones.'));
    } finally {
      this.loading.set(false);
    }
  }
}
