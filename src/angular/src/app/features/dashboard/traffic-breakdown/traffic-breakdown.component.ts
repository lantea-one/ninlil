import { DecimalPipe } from '@angular/common';
import { Component, computed, inject } from '@angular/core';
import { rxResource } from '@angular/core/rxjs-interop';
import { Router, RouterLink } from '@angular/router';
import { ChartjsComponent } from '@coreui/angular-chartjs';
import type { ChartData, ChartOptions, InteractionItem } from 'chart.js';
import {
  DnsStatisticsTopKind,
  StatisticsCount,
  StatisticsService,
} from '../../../api-client-legacy';
import { ChartThemeService } from '../../../shared/charts/chart-theme.service';
import { TrafficHistoryService } from '../traffic-history/traffic-history.service';
import { compactRankLabel, foldSmallSlices, queryLogParams } from './breakdown.model';

/** Shows heaviest DNS traffic and the distribution of answers within the dashboard filters. */
@Component({
  selector: 'app-traffic-breakdown',
  imports: [ChartjsComponent, DecimalPipe, RouterLink],
  templateUrl: './traffic-breakdown.component.html',
  styleUrl: './traffic-breakdown.component.scss',
})
export class TrafficBreakdownComponent {
  private readonly api = inject(StatisticsService);
  private readonly history = inject(TrafficHistoryService);
  private readonly router = inject(Router);
  protected readonly theme = inject(ChartThemeService);
  protected readonly logParams = queryLogParams;

  protected readonly rankings = [
    this.ranking(
      DnsStatisticsTopKind.Domain,
      'Top domains',
      'No domain names recorded in this range.',
    ),
    this.ranking(
      DnsStatisticsTopKind.BlockedDomain,
      'Top blocked domains',
      'No blocked domain names recorded in this range.',
    ),
    this.ranking(
      DnsStatisticsTopKind.Client,
      'Top clients',
      'No client addresses recorded in this range.',
    ),
  ];

  protected readonly mix = rxResource({
    params: () => (this.history.canReadDns() ? this.history.range() : undefined),
    stream: ({ params }) => this.api.apiStatisticsMixGet(params),
  });

  protected readonly bars = computed<ChartOptions>(() => {
    const colors = this.theme.colors();
    return {
      ...this.theme.options(),
      indexAxis: 'y',
      scales: {
        x: {
          beginAtZero: true,
          grid: { color: colors.grid },
          ticks: { color: colors.text, precision: 0 },
        },
        y: {
          grid: { display: false },
          ticks: {
            color: colors.text,
            callback(value) {
              const label = this.getLabelForValue(Number(value));
              return compactRankLabel(label, this.chart.width);
            },
          },
        },
      },
      plugins: { legend: { display: false } },
    };
  });

  protected readonly rings = computed<ChartOptions>(() => ({
    ...this.theme.options(),
    plugins: { legend: { display: false } },
  }));

  protected readonly mixes = computed(() => {
    if (!this.mix.hasValue()) return [];
    const mix = this.mix.value();
    return [
      this.distribution('Query types', mix.queryTypes),
      this.distribution('Response codes', mix.responseCodes),
      this.distribution('Answer sources', mix.answerSources),
    ];
  });

  protected openBar(
    items: InteractionItem[],
    rows: StatisticsCount[],
    kind: DnsStatisticsTopKind,
  ): void {
    const hit = items[0];
    const key = hit ? rows[hit.index]?.key : undefined;
    const queryParams = queryLogParams(kind, key ?? '');
    if (queryParams) void this.router.navigate(['/query-log'], { queryParams });
  }

  private ranking(kind: DnsStatisticsTopKind, title: string, empty: string) {
    const result = rxResource({
      params: () =>
        this.history.canReadDns() ? { ...this.history.range(), kind, take: 10 } : undefined,
      stream: ({ params }) => this.api.apiStatisticsTopGet(params),
    });
    const rows = computed(() => (result.hasValue() ? result.value() : []));
    const chart = computed<ChartData>(() => ({
      labels: rows().map((item) => (item.key === ':other:' ? 'Other' : item.key)),
      datasets: [
        {
          data: rows().map((item) => item.count ?? 0),
          backgroundColor:
            kind === DnsStatisticsTopKind.BlockedDomain
              ? this.theme.colors().danger
              : this.theme.colors().primary,
        },
      ],
    }));
    return { kind, title, empty, result, rows, chart };
  }

  private distribution(title: string, counts: StatisticsCount[] | null | undefined) {
    const values = foldSmallSlices(counts ?? []);
    const { primary, success, warning, info, danger, grid } = this.theme.colors();
    const colors = [primary, info, success, warning, danger];
    const rows = values.map((row, i) => ({ ...row, color: colors[i % colors.length] }));
    const chart: ChartData = {
      labels: rows.map((row) => row.key),
      datasets: [
        {
          data: rows.map((row) => row.count ?? 0),
          backgroundColor: rows.map((row) => row.color),
          borderColor: grid,
        },
      ],
    };
    return { title, rows, chart };
  }
}
