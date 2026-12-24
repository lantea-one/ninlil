import { HttpErrorResponse } from '@angular/common/http';
import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { of, Subject, throwError } from 'rxjs';
import { routes } from '../../../app.routes';
import { LogEntryDetailPagedResult, LogSeverityEnum, LogsService } from '../../../api-client';
import { AuthService } from '../../../core/auth/auth.service';
import { DEFAULT_PAGE_SIZE } from '../../../shared/pagination/default-page-size';

/** A stand-in so the real history route guards can redirect to a forbidden page. */
@Component({ selector: 'app-test-history-forbidden', template: 'Forbidden' })
class ForbiddenStubComponent {}

/** Uses the actual lazy routes and generated service contract with synthetic history responses. */
describe('HistoryListComponent', () => {
  /** A completed administrative request with a stable actor and target. */
  const auditPage: LogEntryDetailPagedResult = {
    items: [
      {
        id: '8a7f8500-9332-4432-aae0-de41e5f60bea',
        timestampUtc: '2026-12-23T15:30:00Z',
        severity: LogSeverityEnum.Information,
        message: 'Zones.Create',
        actorId: '253d3161-5328-408e-8436-601f5b668810',
        targetId: '01e657e9-9b14-415c-83b6-6105f203f92c',
        method: 'POST',
        statusCode: 201,
      },
    ],
    skip: 0,
    take: DEFAULT_PAGE_SIZE,
    totalCount: DEFAULT_PAGE_SIZE + 1,
  };

  let api: {
    apiLogsAuditGet: ReturnType<typeof vi.fn>;
    apiLogsServerGet: ReturnType<typeof vi.fn>;
  };
  let permissions: Set<string>;
  let harness: RouterTestingHarness;

  /** Enters a native local datetime and lets the reactive form take the input. */
  function changeDate(root: HTMLElement, selector: string, value: string): void {
    const input = root.querySelector<HTMLInputElement>(selector)!;
    input.value = value;
    input.dispatchEvent(new Event('input', { bubbles: true }));
  }

  /** Finds a labeled button using the control text exposed to the operator. */
  function button(root: HTMLElement, label: string): HTMLButtonElement {
    return Array.from(root.querySelectorAll('button')).find(
      (element) => element.textContent.trim() === label || element.ariaLabel === label,
    )!;
  }

  beforeEach(async () => {
    api = {
      apiLogsAuditGet: vi.fn().mockReturnValue(of(auditPage)),
      apiLogsServerGet: vi.fn().mockReturnValue(of({ items: [], totalCount: 0 })),
    };
    permissions = new Set(['auditlog:read', 'serverlog:read']);
    const historyRoutes = routes
      .flatMap((route) => route.children ?? [])
      .find((route) => route.path === 'logs')!;
    TestBed.configureTestingModule({
      providers: [
        provideRouter([historyRoutes, { path: 'forbidden', component: ForbiddenStubComponent }]),
        { provide: LogsService, useValue: api },
        {
          provide: AuthService,
          useValue: {
            isAuthenticated: () => true,
            hasPermission: (permission: string) => permissions.has(permission),
          },
        },
      ],
    });
    harness = await RouterTestingHarness.create();
  });

  it.each([
    ['auditlog:read', '/logs/audit', '/logs/server', 'Admin Audit Log'],
    ['serverlog:read', '/logs/server', '/logs/audit', 'Server Log'],
  ])(
    'guards direct history links independently for %s',
    async (permission, allowed, denied, title) => {
      permissions = new Set([permission]);
      await harness.navigateByUrl(allowed);
      expect(harness.routeNativeElement?.querySelector('h1')?.textContent).toBe(title);
      await harness.navigateByUrl(denied);
      expect(TestBed.inject(Router).url).toBe('/forbidden');
      expect(api.apiLogsAuditGet).toHaveBeenCalledTimes(permission === 'auditlog:read' ? 1 : 0);
      expect(api.apiLogsServerGet).toHaveBeenCalledTimes(permission === 'serverlog:read' ? 1 : 0);
    },
  );

  it('shows the recorded actor and outcome on the audit history', async () => {
    await harness.navigateByUrl('/logs/audit');
    await harness.fixture.whenStable();
    const root = harness.routeNativeElement!;
    expect(root.querySelector('tbody')?.textContent).toContain('Zones.Create');
    expect(root.querySelector('tbody')?.textContent).toContain(auditPage.items![0].actorId);
    expect(root.querySelector('tbody')?.textContent).toContain('201');
    expect(root.querySelector('time')?.getAttribute('datetime')).toBe(
      auditPage.items![0].timestampUtc,
    );
  });

  it('submits local dates and severity, then uses those same filters while paging', async () => {
    await harness.navigateByUrl('/logs/audit');
    const root = harness.routeNativeElement!;
    const from = '2026-12-22T09:15';
    const to = '2026-12-23T16:45';
    changeDate(root, '#history-from', from);
    changeDate(root, '#history-to', to);
    const select = root.querySelector<HTMLSelectElement>('#history-severity')!;
    select.value = LogSeverityEnum.Information;
    select.dispatchEvent(new Event('change', { bubbles: true }));

    button(root, 'Search').click();
    await harness.fixture.whenStable();
    const filters = {
      fromUtc: new Date(from).toISOString(),
      toUtc: new Date(to).toISOString(),
      minimumSeverity: LogSeverityEnum.Information,
    };
    expect(api.apiLogsAuditGet).toHaveBeenLastCalledWith({
      ...filters,
      skip: 0,
      take: DEFAULT_PAGE_SIZE,
    });

    changeDate(root, '#history-from', '2026-12-21T09:15');
    button(root, 'Next page').click();
    await harness.fixture.whenStable();
    expect(api.apiLogsAuditGet).toHaveBeenLastCalledWith({
      ...filters,
      skip: DEFAULT_PAGE_SIZE,
      take: DEFAULT_PAGE_SIZE,
    });

    button(root, 'Reset filters').click();
    await harness.fixture.whenStable();
    expect(api.apiLogsAuditGet).toHaveBeenLastCalledWith({
      fromUtc: undefined,
      toUtc: undefined,
      minimumSeverity: undefined,
      skip: 0,
      take: DEFAULT_PAGE_SIZE,
    });
    expect(root.querySelector<HTMLInputElement>('#history-from')?.value).toBe('');
  });

  it('rejects a time range whose end precedes the start', async () => {
    await harness.navigateByUrl('/logs/audit');
    const root = harness.routeNativeElement!;
    changeDate(root, '#history-from', '2026-12-23T09:15');
    changeDate(root, '#history-to', '2026-12-22T16:45');

    button(root, 'Search').click();
    await harness.fixture.whenStable();
    expect(root.querySelector('[role="alert"]')?.textContent).toContain('on or before');
    expect(api.apiLogsAuditGet).toHaveBeenCalledTimes(1);
  });

  it('announces loading and then handles an empty server history', async () => {
    const response = new Subject<LogEntryDetailPagedResult>();
    api.apiLogsServerGet.mockReturnValue(response);
    await harness.navigateByUrl('/logs/server');
    const root = harness.routeNativeElement!;
    expect(root.querySelector('[role="status"]')?.textContent).toContain('Loading entries');
    response.next({ items: [], totalCount: 0 });
    await Promise.resolve();
    await harness.fixture.whenStable();
    expect(root.textContent).toContain('No matching entries');
  });

  it('shows a permission failure with no retained entries', async () => {
    await harness.navigateByUrl('/logs/audit');
    await harness.fixture.whenStable();
    api.apiLogsAuditGet.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 403 })));
    const root = harness.routeNativeElement!;
    button(root, 'Search').click();
    await harness.fixture.whenStable();
    expect(root.querySelector('[role="alert"]')?.textContent).toContain('403');
    expect(root.querySelector('tbody')).toBeNull();
  });
});
