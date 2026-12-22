import { DecimalPipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { rxResource } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { ChartjsComponent } from '@coreui/angular-chartjs';
import type { ChartData } from 'chart.js';
import {
  DhcpStatisticsMode,
  DhcpStatisticsPoint,
  InternetProtocolVersionEnum,
  StatisticsService,
} from '../../../api-client-legacy';
import { ChartThemeService } from '../../../shared/charts/chart-theme.service';
import { AuthService } from '../../../core/auth/auth.service';
import { TrafficHistoryService } from '../traffic-history/traffic-history.service';
import { timeAxis } from '../traffic-history/time-series.util';
import { bucketLabel } from '../traffic-history/traffic.model';
import {
  busyPool,
  dhcpMode,
  enabledProtocols,
  messageLabel,
  poolSegments,
} from './dhcp-history.model';

/** Shows live DHCP pool utilization and range-filtered local or relayed traffic. */
@Component({
  selector: 'app-dhcp-history',
  imports: [ChartjsComponent, DecimalPipe, RouterLink],
  templateUrl: './dhcp-history.component.html',
  styleUrl: './dhcp-history.component.scss',
})
export class DhcpHistoryComponent {
  private readonly auth = inject(AuthService);
  private readonly api = inject(StatisticsService);
  private readonly history = inject(TrafficHistoryService);
  protected readonly theme = inject(ChartThemeService);
  private readonly preference = signal<InternetProtocolVersionEnum>(
    InternetProtocolVersionEnum.Ipv4,
  );

  protected readonly scopePage = computed(() =>
    this.auth.hasPermission('dhcpscopes:write') ? 'edit' : 'reservations',
  );
  protected readonly summary = this.history.dhcp;
  protected readonly protocols = computed(() =>
    this.summary.hasValue() ? enabledProtocols(this.summary.value()) : [],
  );
  protected readonly protocol = computed(
    () => this.protocols().find((value) => value === this.preference()) ?? this.protocols()[0],
  );
  protected readonly local = computed(
    () =>
      this.summary.hasValue() &&
      this.protocol() !== undefined &&
      dhcpMode(this.summary.value(), this.protocol()) === DhcpStatisticsMode.Local,
  );
  protected readonly scopes = computed(() =>
    this.local() && this.summary.hasValue()
      ? (this.summary.value().scopes ?? []).filter((row) => row.protocolVersion === this.protocol())
      : [],
  );

  protected readonly series = rxResource({
    params: () =>
      this.protocol() ? { ...this.history.seriesRange(), protocol: this.protocol() } : undefined,
    stream: ({ params }) => this.api.apiStatisticsDhcpTimeseriesGet(params),
  });
  protected readonly rows = computed(() => (this.series.hasValue() ? this.series.value() : []));
  protected readonly label = bucketLabel;
  protected readonly messageLabel = messageLabel;
  protected readonly busyPool = busyPool;
  protected readonly poolSegments = poolSegments;
  protected readonly showData = signal(false);

  protected readonly stacked = computed(() =>
    timeAxis(this.theme.options(), this.theme.colors(), this.history.seriesRange(), true, true),
  );
  protected readonly line = computed(() =>
    timeAxis(this.theme.options(), this.theme.colors(), this.history.seriesRange(), false, true),
  );

  protected readonly messages = computed<ChartData>(() => {
    const rows = this.rows();
    const { primary, success, info, warning, danger } = this.theme.colors();
    const colors = [primary, info, success, warning, danger];
    const received = this.counts(rows, 'received');
    const sent = this.counts(rows, 'sent');
    return {
      datasets: [...received.keys(), ...sent.keys()].map((key, i) => {
        const incoming = i < received.size;
        const counts = (incoming ? received : sent).get(key);
        const label =
          key === 'NONE'
            ? messageLabel(key)
            : `${incoming ? 'Received' : 'Sent'} ${messageLabel(key)}`;
        return {
          label,
          backgroundColor: key === 'NONE' ? danger : colors[i % colors.length],
          data: this.points((row) => counts?.get(row.bucketStartUtc ?? '') ?? 0),
        };
      }),
    };
  });

  protected readonly leases = computed<ChartData>(() => ({
    datasets: [
      {
        label: 'Active leases',
        borderColor: this.theme.colors().primary,
        backgroundColor: this.theme.colors().primary,
        pointRadius: 2,
        spanGaps: this.history.seriesRange().bucket === 'Minute' ? 60_000 : 3_600_000,
        data: this.points((row) => row.activeLeases ?? null),
      },
    ],
  }));
  protected readonly relay = computed<ChartData>(() => {
    const colors = this.theme.colors();
    return {
      datasets: [
        {
          label: 'Requests forwarded',
          backgroundColor: colors.primary,
          data: this.points((row) => row.relayRequestsForwarded ?? 0),
        },
        {
          label: 'Replies forwarded',
          backgroundColor: colors.success,
          data: this.points((row) => row.relayRepliesForwarded ?? 0),
        },
        {
          label: 'Dropped',
          backgroundColor: colors.danger,
          data: this.points((row) => row.relayDropped ?? 0),
        },
      ],
    };
  });

  protected selectProtocol(value: string): void {
    const protocol = this.protocols().find((protocol) => protocol === value);
    if (protocol) this.preference.set(protocol);
  }

  private points(value: (row: DhcpStatisticsPoint) => number | null) {
    return this.rows().flatMap((row) => {
      const y = value(row);
      return row.bucketStartUtc && y !== null ? [{ x: Date.parse(row.bucketStartUtc), y }] : [];
    });
  }

  private counts(rows: DhcpStatisticsPoint[], direction: 'received' | 'sent') {
    const byType = new Map<string, Map<string, number>>();
    for (const row of rows) {
      if (!row.bucketStartUtc) continue;
      for (const { key, count } of row[direction] ?? []) {
        if (!key || !count) continue;
        let values = byType.get(key);
        if (!values) {
          values = new Map();
          byType.set(key, values);
        }
        values.set(row.bucketStartUtc, count);
      }
    }
    return new Map([...byType].sort(([a], [b]) => a.localeCompare(b)));
  }
}
