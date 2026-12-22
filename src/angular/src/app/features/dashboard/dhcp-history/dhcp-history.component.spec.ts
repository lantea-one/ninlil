import type { Mocked } from 'vitest';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { signal } from '@angular/core';
import { By } from '@angular/platform-browser';
import { provideRouter } from '@angular/router';
import { ChartjsComponent } from '@coreui/angular-chartjs';
import { of } from 'rxjs';
import {
  DhcpStatisticsMode,
  DhcpStatisticsSummary,
  InternetProtocolVersionEnum,
  StatisticsService,
} from '../../../api-client';
import { AuthService } from '../../../core/auth/auth.service';
import { ThemeService } from '../../../core/theme/theme.service';
import { ChartThemeService } from '../../../shared/charts/chart-theme.service';
import { TrafficHistoryService } from '../traffic-history/traffic-history.service';
import { DhcpHistoryComponent } from './dhcp-history.component';

/** Exercises local pools, relay charts, and switching protocols against the DHCP statistics API. */
describe('DhcpHistoryComponent', () => {
  let fixture: ComponentFixture<DhcpHistoryComponent>;
  let api: Mocked<Pick<StatisticsService, 'apiStatisticsDhcpTimeseriesGet'>>;

  /** Opens the chart panel with configured protocol modes and one bucket of traffic. */
  async function open(summary: DhcpStatisticsSummary, mayWriteScopes = true) {
    const range = {
      fromUtc: '2026-11-01T00:00:00Z',
      toUtc: '2026-11-02T00:00:00Z',
      bucket: 'Hour',
    };
    api = { apiStatisticsDhcpTimeseriesGet: vi.fn() };
    api.apiStatisticsDhcpTimeseriesGet.mockImplementation(({ protocol }) =>
      of([
        {
          bucketStartUtc: '2026-11-01T02:00:00Z',
          received: [{ key: protocol === 'IPv4' ? 'DISCOVER' : 'SOLICIT', count: 4 }],
          activeLeases: 9,
          relayRequestsForwarded: 4,
        },
      ]),
    );
    TestBed.configureTestingModule({
      imports: [DhcpHistoryComponent],
      providers: [
        provideRouter([]),
        { provide: AuthService, useValue: { hasPermission: () => mayWriteScopes } },
        ChartThemeService,
        { provide: StatisticsService, useValue: api },
        {
          provide: ThemeService,
          useValue: { resolvedColorScheme: signal('light'), palette: signal('Default') },
        },
        {
          provide: TrafficHistoryService,
          useValue: {
            dhcp: { hasValue: () => true, value: () => summary },
            seriesRange: () => range,
          },
        },
      ],
    });
    fixture = TestBed.createComponent(DhcpHistoryComponent);
    await fixture.whenStable();
  }

  /** Reads the labels for the protocol's rendered Chart.js datasets. */
  function seriesLabels() {
    return fixture.debugElement
      .queryAll(By.directive(ChartjsComponent))
      .flatMap(
        (entry) =>
          (entry.componentInstance as ChartjsComponent).data()?.datasets.map((set) => set.label) ??
          [],
      );
  }

  it('hides DHCP history and makes no series request when both protocols are off', async () => {
    await open({ dhcpv4Mode: DhcpStatisticsMode.Off, dhcpv6Mode: DhcpStatisticsMode.Off });
    expect(fixture.nativeElement.querySelector('section')).toBeNull();
    expect(api.apiStatisticsDhcpTimeseriesGet).not.toHaveBeenCalled();
  });

  it('surfaces a local pool at 90 percent utilization with the theme warning color', async () => {
    await open({
      dhcpv4Mode: DhcpStatisticsMode.Local,
      scopes: [
        {
          protocolVersion: InternetProtocolVersionEnum.IPv4,
          scopeId: 'pool1',
          scopeName: 'Office',
          utilizationPercent: 90,
          leasedPercent: 50,
          offeredPercent: 20,
          reservedPercent: 15,
          otherOccupiedPercent: 5,
          leasedCount: 50,
          reservedCount: 30,
          availableSlots: '10',
          totalSlots: '100',
        },
      ],
    });
    expect(fixture.nativeElement.textContent).toContain('90% used');
    expect(fixture.nativeElement.querySelector('.pool-meter-warning')).not.toBeNull();
    const widths = Array.from(
      (fixture.nativeElement as HTMLElement).querySelectorAll<HTMLElement>('.pool-segment'),
      (segment) => segment.style.width,
    );
    expect(widths).toEqual(['50%', '20%', '15%', '5%', '10%']);
    expect(
      fixture.nativeElement.querySelector('.pool-details').textContent.replace(/\s+/g, ' '),
    ).toContain('30 recorded');
    expect(fixture.nativeElement.querySelector('a').getAttribute('href')).toBe(
      '/dhcp-scopes/pool1/edit',
    );
  });

  it('opens the read-safe scope reservations page for an operator without scope write access', async () => {
    await open(
      {
        dhcpv4Mode: DhcpStatisticsMode.Local,
        scopes: [
          {
            protocolVersion: InternetProtocolVersionEnum.IPv4,
            scopeId: 'pool1',
            scopeName: 'Office',
          },
        ],
      },
      false,
    );
    expect(fixture.nativeElement.querySelector('a').getAttribute('href')).toBe(
      '/dhcp-scopes/pool1/reservations',
    );
  });

  it('shows forwarded requests in relay mode without a pool chart', async () => {
    await open({ dhcpv4Mode: DhcpStatisticsMode.Relay });
    expect(fixture.nativeElement.textContent).toContain('Relayed traffic');
    expect(fixture.nativeElement.textContent).not.toContain('Pool utilization');
    expect(seriesLabels()).toContain('Requests forwarded');
  });

  it('switches message types and API protocol when IPv6 is selected', async () => {
    await open({ dhcpv4Mode: DhcpStatisticsMode.Local, dhcpv6Mode: DhcpStatisticsMode.Local });
    expect(seriesLabels()).toContain('Received DISCOVER');
    const select: HTMLSelectElement = fixture.nativeElement.querySelector('select');
    select.value = 'IPv6';
    select.dispatchEvent(new Event('change'));
    await fixture.whenStable();
    expect(seriesLabels()).toContain('Received SOLICIT');
    expect(seriesLabels()).not.toContain('Received DISCOVER');
    expect(api.apiStatisticsDhcpTimeseriesGet).toHaveBeenCalledWith(
      expect.objectContaining({ protocol: 'IPv6' }),
    );
  });
});
