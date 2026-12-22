import type { Mocked } from 'vitest';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { signal } from '@angular/core';
import { By } from '@angular/platform-browser';
import { ChartjsComponent } from '@coreui/angular-chartjs';
import { of } from 'rxjs';
import { StatisticsNode, StatisticsService } from '../../../api-client';
import { AuthService } from '../../../core/auth/auth.service';
import { ThemeService } from '../../../core/theme/theme.service';
import { TrafficHistoryComponent } from './traffic-history.component';

/** Verifies dashboard filters, chart datasets and the colors sent to Chart.js. */
describe('TrafficHistoryComponent', () => {
  const mode = signal<'light' | 'dark'>('light');
  let api: Mocked<
    Pick<
      StatisticsService,
      | 'apiStatisticsNodesGet'
      | 'apiStatisticsSummaryGet'
      | 'apiStatisticsTimeseriesGet'
      | 'apiStatisticsTopGet'
      | 'apiStatisticsMixGet'
      | 'apiStatisticsDhcpSummaryGet'
      | 'apiStatisticsUpstreamsGet'
    >
  >;
  let fixture: ComponentFixture<TrafficHistoryComponent>;

  /** Opens the history panel with a controlled statistics response. */
  async function open(nodes: StatisticsNode[], permitted = true, upstreams = false) {
    mode.set('light');
    api = {
      apiStatisticsNodesGet: vi.fn(),
      apiStatisticsSummaryGet: vi.fn(),
      apiStatisticsTimeseriesGet: vi.fn(),
      apiStatisticsTopGet: vi.fn(),
      apiStatisticsMixGet: vi.fn(),
      apiStatisticsDhcpSummaryGet: vi.fn(),
      apiStatisticsUpstreamsGet: vi.fn(),
    };
    api.apiStatisticsNodesGet.mockReturnValue(of(nodes));
    api.apiStatisticsTopGet.mockReturnValue(of([]));
    api.apiStatisticsMixGet.mockReturnValue(of({}));
    api.apiStatisticsDhcpSummaryGet.mockReturnValue(of({}));
    api.apiStatisticsUpstreamsGet.mockReturnValue(
      of(
        upstreams
          ? [
              { name: 'west', count: 2 },
              { name: 'east', count: 1 },
            ]
          : [],
      ),
    );
    api.apiStatisticsSummaryGet.mockReturnValue(of({ totalQueries: 4, blockedQueries: 1 }));
    api.apiStatisticsTimeseriesGet.mockReturnValue(
      of([{ bucketStartUtc: new Date().toISOString(), total: 10, blocked: 3, cached: 4 }]),
    );
    const actualGetStyle = window.getComputedStyle.bind(window);
    vi.spyOn(window, 'getComputedStyle').mockImplementation((element, pseudoElement) => {
      const style = actualGetStyle(element, pseudoElement);
      if (element !== document.documentElement) return style;
      const actualPropertyValue = style.getPropertyValue.bind(style);
      vi.spyOn(style, 'getPropertyValue').mockImplementation((name) =>
        name === '--cui-body-color'
          ? mode() === 'light'
            ? '#222222'
            : '#eeeeee'
          : actualPropertyValue(name),
      );
      return style;
    });
    TestBed.configureTestingModule({
      imports: [TrafficHistoryComponent],
      providers: [
        { provide: StatisticsService, useValue: api },
        { provide: AuthService, useValue: { hasPermission: () => permitted } },
        {
          provide: ThemeService,
          useValue: { resolvedColorScheme: mode, palette: signal('Default') },
        },
      ],
    });
    fixture = TestBed.createComponent(TrafficHistoryComponent);
    await fixture.whenStable();
  }

  it('shows the blocked percentage and all three query outcomes', async () => {
    await open([{ nodeId: 'one' }]);
    expect(fixture.nativeElement.textContent).toContain('25 %');
    expect(fixture.nativeElement.querySelectorAll('select').length).toBe(1);
    const chart = fixture.debugElement.query(By.directive(ChartjsComponent))
      .componentInstance as ChartjsComponent;
    expect(chart.data()?.datasets.map((dataset) => (dataset.data[0] as { y: number }).y)).toEqual([
      3, 4, 3,
    ]);
  });

  it('includes the selected node in both the summary and query requests', async () => {
    await open([
      { nodeId: 'one', name: 'Local' },
      { nodeId: 'two', name: 'Peer' },
    ]);
    const node = fixture.nativeElement.querySelectorAll('select')[1] as HTMLSelectElement;
    node.value = 'two';
    node.dispatchEvent(new Event('change'));
    await fixture.whenStable();
    expect(api.apiStatisticsSummaryGet).toHaveBeenCalledWith(
      expect.objectContaining({ nodeId: 'two' }),
    );
    expect(api.apiStatisticsTimeseriesGet).toHaveBeenCalledWith(
      expect.objectContaining({ nodeId: 'two' }),
    );
  });

  it('keeps the complete first bucket visible when the window begins mid-minute', async () => {
    await open([]);
    const chart = fixture.debugElement.query(By.directive(ChartjsComponent))
      .componentInstance as ChartjsComponent;
    const request = api.apiStatisticsTimeseriesGet.mock.lastCall![0];
    const min = Math.floor(Date.parse(request.fromUtc) / 60_000) * 60_000;
    expect(chart.optionsInput()?.scales?.['x']?.min).toBe(min);
    expect(chart.optionsInput()?.interaction?.mode).toBe('index');
  });

  it('uses the dark theme body color for chart ticks when the theme changes', async () => {
    await open([]);
    const chart = fixture.debugElement.query(By.directive(ChartjsComponent))
      .componentInstance as ChartjsComponent;
    expect(chart.optionsInput()?.scales?.['x']?.ticks?.color).toBe('#222222');
    mode.set('dark');
    await fixture.whenStable();
    expect(chart.optionsInput()?.scales?.['x']?.ticks?.color).toBe('#eeeeee');
  });

  it('draws two ordered latency series and lists both upstreams in the summary', async () => {
    await open([], true, true);
    const panel = fixture.debugElement.query(By.css('app-upstream-latency'));
    const chart = panel.query(By.directive(ChartjsComponent)).componentInstance as ChartjsComponent;
    expect(chart.data()?.datasets.map((dataset) => dataset.label)).toEqual(['east', 'west']);
    const entries = [...(panel.nativeElement as HTMLElement).querySelectorAll('tbody th')];
    expect(entries.map((entry) => entry.textContent)).toEqual(['east', 'west']);
  });

  it('does not ask for DNS history without the read permission', async () => {
    await open([], false);
    expect(fixture.nativeElement.textContent).toContain('query log read permission');
    expect(api.apiStatisticsNodesGet).not.toHaveBeenCalled();
    expect(api.apiStatisticsSummaryGet).not.toHaveBeenCalled();
    expect(api.apiStatisticsTimeseriesGet).not.toHaveBeenCalled();
  });
});
