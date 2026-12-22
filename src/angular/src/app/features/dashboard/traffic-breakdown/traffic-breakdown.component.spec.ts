import { ComponentFixture, TestBed } from '@angular/core/testing';
import { signal } from '@angular/core';
import { By } from '@angular/platform-browser';
import { Router, provideRouter } from '@angular/router';
import { ChartjsComponent } from '@coreui/angular-chartjs';
import type { InteractionItem } from 'chart.js';
import { of } from 'rxjs';
import {
  DnsStatisticsTopKind,
  StatisticsService,
  StatisticsServiceInterface,
} from '../../../api-client-legacy';
import { ThemeService } from '../../../core/theme/theme.service';
import { ChartThemeService } from '../../../shared/charts/chart-theme.service';
import { TrafficHistoryService } from '../traffic-history/traffic-history.service';
import { TrafficBreakdownComponent } from './traffic-breakdown.component';

/** Checks drill-down from a plotted row and the fallback when no domains were recorded. */
describe('TrafficBreakdownComponent', () => {
  let fixture: ComponentFixture<TrafficBreakdownComponent>;
  let navigate: jasmine.Spy;

  beforeEach(async () => {
    const api = jasmine.createSpyObj<StatisticsServiceInterface>('StatisticsService', [
      'apiStatisticsTopGet',
      'apiStatisticsMixGet',
    ]);
    api.apiStatisticsTopGet.and.callFake(({ kind }) =>
      of(kind === DnsStatisticsTopKind.BlockedDomain ? [{ key: 'example.com', count: 4 }] : []),
    );
    api.apiStatisticsMixGet.and.returnValue(of({}));
    TestBed.configureTestingModule({
      imports: [TrafficBreakdownComponent],
      providers: [
        provideRouter([]),
        ChartThemeService,
        { provide: StatisticsService, useValue: api },
        {
          provide: ThemeService,
          useValue: { resolvedColorScheme: signal('light'), palette: signal('Default') },
        },
        {
          provide: TrafficHistoryService,
          useValue: { canReadDns: () => true, range: () => ({ fromUtc: 'start', toUtc: 'end' }) },
        },
      ],
    });
    navigate = spyOn(TestBed.inject(Router), 'navigate').and.resolveTo(true);
    fixture = TestBed.createComponent(TrafficBreakdownComponent);
    await fixture.whenStable();
  });

  it('offers the same blocked-domain drill-down from the chart and a keyboard link', () => {
    const chart = fixture.debugElement.query(By.directive(ChartjsComponent))
      .componentInstance as ChartjsComponent;
    chart.getElementAtEvent.emit([{ index: 0, datasetIndex: 0 } as InteractionItem]);
    expect(navigate).toHaveBeenCalledWith(['/query-log'], {
      queryParams: { name: 'example.com', blocked: 'true' },
    });
    const link: HTMLAnchorElement = fixture.nativeElement.querySelector('a');
    const url = new URL(link.href);
    expect(url.pathname).toBe('/query-log');
    expect(url.searchParams.get('blocked')).toBe('true');
    expect(url.searchParams.get('name')).toBe('example.com');
  });

  it('describes the empty domain chart', () => {
    expect(fixture.nativeElement.textContent).toContain('No domain names recorded in this range.');
  });
});
