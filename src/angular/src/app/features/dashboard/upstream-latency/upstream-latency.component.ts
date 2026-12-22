import { DecimalPipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { rxResource } from '@angular/core/rxjs-interop';
import { ChartjsComponent } from '@coreui/angular-chartjs';
import type { ChartData } from 'chart.js';
import { StatisticsService } from '../../../api-client-legacy';
import { ChartThemeService } from '../../../shared/charts/chart-theme.service';
import { TrafficHistoryService } from '../traffic-history/traffic-history.service';
import { timeAxis } from '../traffic-history/time-series.util';
import { bucketLabel } from '../traffic-history/traffic.model';
import { upstreamRows } from './upstream.model';

/** Shows weighted upstream latency for the current time window and node. */
@Component({
  selector: 'app-upstream-latency',
  imports: [ChartjsComponent, DecimalPipe],
  templateUrl: './upstream-latency.component.html',
  styleUrl: './upstream-latency.component.scss',
})
export class UpstreamLatencyComponent {
  private readonly history = inject(TrafficHistoryService);
  private readonly api = inject(StatisticsService);
  private readonly theme = inject(ChartThemeService);

  protected readonly latency = rxResource({
    params: () => (this.history.canReadDns() ? this.history.seriesRange() : undefined),
    stream: ({ params }) => this.api.apiStatisticsUpstreamsGet(params),
  });
  protected readonly rows = computed(() =>
    this.latency.hasValue() ? upstreamRows(this.latency.value()) : [],
  );
  protected readonly label = bucketLabel;
  protected readonly showPoints = signal(false);

  protected readonly options = computed(() =>
    timeAxis(this.theme.options(), this.theme.colors(), this.history.seriesRange()),
  );

  protected readonly data = computed<ChartData>(() => {
    const { primary, info, danger, success, warning } = this.theme.colors();
    const colors = [primary, info, danger, success, warning];
    const interval = this.history.seriesRange().bucket === 'Minute' ? 60_000 : 3_600_000;
    return {
      datasets: this.rows().map((row, index) => {
        const color = colors[index % colors.length];
        const series = row.series ?? [];
        return {
          label: row.name || 'Unnamed upstream',
          borderColor: color,
          backgroundColor: color,
          borderDash: index >= colors.length ? [6 + Math.floor(index / colors.length) * 2, 3] : [],
          pointRadius: series.length > 120 ? 0 : 2,
          spanGaps: interval,
          data: series.flatMap((point) =>
            point.bucketStartUtc && point.averageLatencyMicroseconds !== undefined
              ? [
                  {
                    x: Date.parse(point.bucketStartUtc),
                    y: point.averageLatencyMicroseconds / 1000,
                  },
                ]
              : [],
          ),
        };
      }),
    };
  });
}
