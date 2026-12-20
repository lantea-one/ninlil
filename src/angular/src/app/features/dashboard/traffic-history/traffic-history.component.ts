import { Component, computed, inject, signal } from '@angular/core';
import { DecimalPipe } from '@angular/common';
import { ChartjsComponent } from '@coreui/angular-chartjs';
import type { ChartData, ChartOptions } from 'chart.js';
import { ChartThemeService } from '../../../shared/charts/chart-theme.service';
import { TrafficHistoryService } from './traffic-history.service';
import { TrafficBreakdownComponent } from '../traffic-breakdown/traffic-breakdown.component';
import { UpstreamLatencyComponent } from '../upstream-latency/upstream-latency.component';
import { DhcpHistoryComponent } from '../dhcp-history/dhcp-history.component';
import { bucketLabel, queryOutcomes, queryShare } from './traffic.model';
import { timeAxis } from './time-series.util';

/** Shows DNS traffic statistics and sets the dashboard filters for all history panels. */
@Component({
  selector: 'app-traffic-history',
  imports: [
    ChartjsComponent,
    DecimalPipe,
    TrafficBreakdownComponent,
    UpstreamLatencyComponent,
    DhcpHistoryComponent,
  ],
  providers: [TrafficHistoryService, ChartThemeService],
  templateUrl: './traffic-history.component.html',
  styleUrl: './traffic-history.component.scss',
})
export class TrafficHistoryComponent {
  protected readonly history = inject(TrafficHistoryService);
  protected readonly theme = inject(ChartThemeService);
  protected readonly share = queryShare;
  protected readonly label = bucketLabel;
  protected readonly showData = signal(false);
  protected readonly rows = computed(() =>
    this.history.queries.hasValue()
      ? this.history.queries
          .value()
          .flatMap((item) =>
            item.bucketStartUtc
              ? [{ time: Date.parse(item.bucketStartUtc), ...queryOutcomes(item) }]
              : [],
          )
      : [],
  );

  protected readonly chartData = computed<ChartData>(() => {
    const colors = this.theme.colors();
    const rows = this.rows();
    return {
      datasets: [
        {
          label: 'Allowed',
          backgroundColor: colors.success,
          data: rows.map((row) => ({ x: row.time, y: row.allowed })),
        },
        {
          label: 'Cached',
          backgroundColor: colors.info,
          data: rows.map((row) => ({ x: row.time, y: row.cached })),
        },
        {
          label: 'Blocked',
          backgroundColor: colors.danger,
          data: rows.map((row) => ({ x: row.time, y: row.blocked })),
        },
      ],
    };
  });

  protected readonly chartOptions = computed<ChartOptions>(() => ({
    ...timeAxis(this.theme.options(), this.theme.colors(), this.history.seriesRange(), true, true),
    interaction: { mode: 'index', intersect: false },
  }));
}
