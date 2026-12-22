import { enabledProtocols } from '../dhcp-history/dhcp-history.model';
import { Injectable, computed, inject, signal } from '@angular/core';
import { rxResource } from '@angular/core/rxjs-interop';
import { StatisticsBucket, StatisticsService } from '../../../api-client-legacy';
import { AuthService } from '../../../core/auth/auth.service';

/** Shares the dashboard's time window and node selection across statistics panels. */
@Injectable()
export class TrafficHistoryService {
  private readonly api = inject(StatisticsService);
  private readonly auth = inject(AuthService);
  private readonly hours = signal(24);
  private readonly node = signal<string | undefined>(undefined);

  /** Indicates whether the session can read the DNS statistics endpoints. */
  readonly canReadDns = computed(() => this.auth.hasPermission('querylog:read'));
  /** Indicates whether the session can read local and relayed DHCP statistics. */
  readonly canReadDhcp = computed(() => this.auth.hasPermission('dhcpscopes:read'));
  /** Reads the responding node's live DHCP modes and pools when allowed. */
  readonly dhcp = rxResource({
    params: () => (this.canReadDhcp() ? true : undefined),
    stream: () => this.api.apiStatisticsDhcpSummaryGet(),
  });

  /** Shows DHCP history only if one of the protocols runs on this node. */
  readonly dhcpActive = computed(
    () => this.dhcp.hasValue() && enabledProtocols(this.dhcp.value()).length > 0,
  );

  /** The chosen lookback in hours. */
  readonly lookback = this.hours.asReadonly();

  /** Keeps one consistent window across all requests until the range changes. */
  readonly window = computed(() => {
    const hours = this.hours();
    const to = new Date();
    const from = new Date(to.getTime() - hours * 3_600_000);
    return { fromUtc: from.toISOString(), toUtc: to.toISOString() };
  });

  /** Discovers nodes even when a single node is selected. */
  readonly nodes = rxResource({
    params: () => (this.canReadDns() ? this.window() : undefined),
    stream: ({ params }) => this.api.apiStatisticsNodesGet(params),
  });

  /** Omits a stale selection when the node has no statistics in the new window. */
  readonly nodeId = computed(() => {
    const node = this.node();
    return this.nodes.hasValue() && !this.nodes.value().some((item) => item.nodeId === node)
      ? undefined
      : node;
  });

  /** Supplies generated API parameters for statistics filtered by node. */
  readonly range = computed(() => ({ ...this.window(), nodeId: this.nodeId() }));

  /** Supplies time series bucket size along with the same node and range. */
  readonly seriesRange = computed(() => ({
    ...this.range(),
    bucket: this.hours() === 24 ? StatisticsBucket.Minute : StatisticsBucket.Hour,
  }));

  /** Fetches the DNS overview tiles and cancels outdated requests on filter changes. */
  readonly summary = rxResource({
    params: () => (this.canReadDns() ? this.range() : undefined),
    stream: ({ params }) => this.api.apiStatisticsSummaryGet(params),
  });

  /** Fetches stacked DNS query counts for the current range and node. */
  readonly queries = rxResource({
    params: () => (this.canReadDns() ? this.seriesRange() : undefined),
    stream: ({ params }) => this.api.apiStatisticsTimeseriesGet(params),
  });

  /** Selects a 24-hour, seven-day or 30-day range. */
  selectRange(value: string): void {
    const hours = Number(value);
    if ([24, 168, 720].includes(hours)) this.hours.set(hours);
  }

  /** Selects one known node, or combines all nodes when blank. */
  selectNode(value: string): void {
    this.node.set(value || undefined);
  }
}
