import { Injectable, inject } from '@angular/core';
import { Observable, firstValueFrom } from 'rxjs';
import {
  ClientsService,
  FilterListsService as FilterListsApiService,
  ForwardersService as ForwardersApiService,
  NinlilWebService,
  StatusResponse,
  NotificationChannelsService as NotificationChannelsApiService,
  ZonesService as ZonesApiService,
} from '../../api-client-legacy';
import { AuthService } from '../../core/auth/auth.service';
import { navItemIcon } from '../../layout/app-shell/nav-item.model';
import { QuickStat } from './dashboard.model';

/*
 * The four tile icons below are read when this file loads, so a wrong nav path fails every spec at
 * once and `fetchQuickStats` never has to throw.
 */

/** This constant is the Zones tile's icon: the Zones menu entry's. */
const ZONES_ICON = navItemIcon('zones');

/** This constant is the Forwarders tile's icon: the Forwarders menu entry's. */
const FORWARDERS_ICON = navItemIcon('forwarders');

/** This constant is the Filter Lists tile's icon: the Filter Lists menu entry's. */
const FILTER_LISTS_ICON = navItemIcon('filter-lists');

/** This constant is the Notifications tile's icon: the Notifications menu entry's. */
const NOTIFICATIONS_ICON = navItemIcon('notification-channels');

/**
 * This interface is the one field the count needs from every generated `*PagedResult` model, so
 * `fetchCount` can take any of the four responses without importing each model.
 */
interface CountedPage {
  totalCount?: number;
}

/**
 * This service fetches Dashboard health from `GET /status` and quick-stat counts from each
 * resource. The discovered-device count comes from the Clients summary and needs `clients:read`.
 */
@Injectable({ providedIn: 'root' })
export class DashboardStatsService {
  private readonly statusApi = inject(NinlilWebService);
  private readonly zonesApi = inject(ZonesApiService);
  private readonly forwardersApi = inject(ForwardersApiService);
  private readonly filterListsApi = inject(FilterListsApiService);
  private readonly channelsApi = inject(NotificationChannelsApiService);
  private readonly clientsApi = inject(ClientsService);
  private readonly auth = inject(AuthService);

  /** This method fetches `GET /status`. Per-component detail is included only with `status:read`. */
  async fetchStatus(): Promise<StatusResponse> {
    return firstValueFrom(this.statusApi.statusGet());
  }

  /**
   * This method requests one `skip=0&take=1` page from each list endpoint it uses and reads
   * `totalCount`. Each request catches its error and yields `count: null`, so a user without
   * one resource's read permission still sees the other tiles. It never rejects. Each tile's icon
   * is the one of the menu entry of the same page.
   */
  async fetchQuickStats(): Promise<QuickStat[]> {
    return Promise.all([
      this.fetchCount('Zones', ZONES_ICON, () => this.zonesApi.apiZonesGet({ skip: 0, take: 1 })),
      this.fetchCount('Forwarders', FORWARDERS_ICON, () =>
        this.forwardersApi.apiForwardersGet({ skip: 0, take: 1 }),
      ),
      this.fetchCount('Filter Lists', FILTER_LISTS_ICON, () =>
        this.filterListsApi.apiFilterListsGet({ skip: 0, take: 1 }),
      ),
      ...(this.auth.hasPermission('notifications:read')
        ? [
            this.fetchCount('Notifications', NOTIFICATIONS_ICON, () =>
              this.channelsApi.apiNotificationChannelsGet({ skip: 0, take: 1 }),
            ),
          ]
        : []),
      ...(this.auth.hasPermission('clients:read') ? [this.fetchDiscoveredCount()] : []),
    ]);
  }

  /** Reads the number of devices awaiting acknowledgement through the client summary. */
  private async fetchDiscoveredCount(): Promise<QuickStat> {
    let count: number | null;
    try {
      const summary = await firstValueFrom(this.clientsApi.apiClientsSummaryGet({}));
      count = summary.discoveredCount ?? null;
    } catch {
      count = null;
    }

    return { label: 'Discovered devices', icon: 'cilDevices', count };
  }

  private async fetchCount(
    label: string,
    icon: string,
    request: () => Observable<CountedPage>,
  ): Promise<QuickStat> {
    try {
      const page = await firstValueFrom(request());
      return { label, icon, count: page.totalCount ?? 0 };
    } catch {
      return { label, icon, count: null };
    }
  }
}
