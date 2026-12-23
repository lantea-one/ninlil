import type { Mock } from 'vitest';
import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import { FilterListEntriesService, QueryLogService } from '../../../api-client';
import { AuthService } from '../../../core/auth/auth.service';
import { NotificationService } from '../../../shared/notification/notification.service';
import { QueryLogListComponent } from './query-log-list.component';

/** Waits for the page's initial query to update its signals before checking the rendered table. */
function flushMicrotasks(): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, 0));
}

/** A standard query returned by the log API when no test-specific response is needed. */
const SAMPLE_ENTRY = {
  id: 'e1',
  occurredAtUtc: '2026-08-30T12:00:00Z',
  clientAddress: '192.0.2.10',
  protocol: 'Udp',
  queriedName: 'example.com.',
  queriedType: 'A',
  responseCode: 'NOERROR',
  answerCount: 1,
  opcode: 'Query',
};

/** Denied query with the resolution details written by the log subscriber. */
const BLOCKED_ENTRY = {
  ...SAMPLE_ENTRY,
  answerSource: 'Blocked',
  blockKind: 'DomainList',
  blockListId: '772ca134-dd99-4d87-9bbe-a13a6ca5902e',
  blockListName: 'Advertising',
  blockRule: 'example.com',
  elapsedMicroseconds: 1250,
  isAuthenticData: false,
  answerSummary: 'example.com. 60 IN A 0.0.0.0',
};

/**
 * These tests cover the Query Log page: searching, resetting and paging, the "Clear log" action
 * with and without `querylog:write`, request outcomes, accessible row details and filters. TestBed
 * with spy-backed `QueryLogService`, `AuthService` and `NotificationService`.
 */
describe('QueryLogListComponent', () => {
  let apiSpy: { apiQueryLogGet: Mock; apiQueryLogDelete: Mock };
  let customEntryPost: Mock;
  let authServiceSpy: { hasPermission: Mock };
  let notificationSpy: { success: Mock; error: Mock };

  /** Sets up the log with a fake API and the query parameters of the route opening it. */
  async function createComponent(
    configureApis?: () => void,
    queryParams: Record<string, string> = {},
  ) {
    apiSpy = { apiQueryLogGet: vi.fn(), apiQueryLogDelete: vi.fn() };
    customEntryPost = vi.fn().mockReturnValue(of({ listName: 'Custom block' }));
    authServiceSpy = { hasPermission: vi.fn() };
    notificationSpy = { success: vi.fn(), error: vi.fn() };

    apiSpy.apiQueryLogGet.mockReturnValue(
      of({ items: [SAMPLE_ENTRY], skip: 0, take: 25, totalCount: 1 }),
    );
    authServiceSpy.hasPermission.mockReturnValue(true);
    configureApis?.();

    await TestBed.configureTestingModule({
      imports: [QueryLogListComponent],
      providers: [
        { provide: QueryLogService, useValue: apiSpy },
        provideRouter([]),
        {
          provide: FilterListEntriesService,
          useValue: { apiFilterListsCustomEntriesPost: customEntryPost },
        },
        {
          provide: ActivatedRoute,
          useValue: { snapshot: { queryParamMap: convertToParamMap(queryParams) } },
        },
        { provide: AuthService, useValue: authServiceSpy },
        { provide: NotificationService, useValue: notificationSpy },
      ],
    }).compileComponents();

    const fixture = TestBed.createComponent(QueryLogListComponent);
    fixture.detectChanges();
    await flushMicrotasks();
    fixture.detectChanges();
    return fixture;
  }

  it('posts a Block entry for the domain from an expanded row', async () => {
    const fixture = await createComponent();
    const page: HTMLElement = fixture.nativeElement;
    page.querySelector<HTMLButtonElement>('button[aria-expanded="false"]')?.click();
    fixture.detectChanges();
    const action = Array.from(page.querySelectorAll('button')).find(
      (button) => button.textContent?.trim() === 'Block',
    );
    expect(action).toBeDefined();
    action?.click();
    await flushMicrotasks();
    expect(customEntryPost).toHaveBeenCalledExactlyOnceWith({
      body: { domain: SAMPLE_ENTRY.queriedName, action: 'Block' },
    });
    expect(notificationSpy.success).toHaveBeenCalledWith('Rule saved in Custom block.');
  });

  it('opens Test with the recorded name and shows a warning when the allow list is disabled', async () => {
    const fixture = await createComponent(() => {
      customEntryPost.mockReturnValue(of({ listName: 'Custom allow', isDisabled: true }));
    });
    const page: HTMLElement = fixture.nativeElement;
    page.querySelector<HTMLButtonElement>('button[aria-expanded="false"]')?.click();
    fixture.detectChanges();

    const test = Array.from(page.querySelectorAll('a')).find(
      (link) => link.textContent?.trim() === 'Test',
    );
    expect(test?.getAttribute('href')).toBe('/filter-check?domain=example.com.');
    Array.from(page.querySelectorAll('button'))
      .find((button) => button.textContent?.trim() === 'Allow')
      ?.click();
    await flushMicrotasks();
    fixture.detectChanges();
    expect(customEntryPost).toHaveBeenCalledExactlyOnceWith({
      body: { domain: SAMPLE_ENTRY.queriedName, action: 'Allow' },
    });
    expect(notificationSpy.success).toHaveBeenCalledWith('Rule saved in Custom allow.');
    expect(page.querySelector('.alert-warning')?.textContent).toContain(
      'Custom allow is disabled.',
    );
  });

  it('hides filter actions without filterlists:write, even with permission to test domains', async () => {
    const fixture = await createComponent(() => {
      authServiceSpy.hasPermission.mockImplementation(
        (permission: string) => permission !== 'filterlists:write',
      );
    });
    const page: HTMLElement = fixture.nativeElement;
    page.querySelector<HTMLButtonElement>('button[aria-expanded="false"]')?.click();
    fixture.detectChanges();
    expect(page.querySelector('[aria-label="Domain filter actions"]')).toBeNull();
  });

  it('allows list writers to save rules and hides the Test link without read access', async () => {
    const fixture = await createComponent(() => {
      authServiceSpy.hasPermission.mockImplementation(
        (permission: string) => permission !== 'filterlists:read',
      );
    });
    const page: HTMLElement = fixture.nativeElement;
    page.querySelector<HTMLButtonElement>('button[aria-expanded="false"]')?.click();
    fixture.detectChanges();
    const actions = page.querySelector('[aria-label="Domain filter actions"]');
    expect(actions?.querySelector('a')).toBeNull();
    expect(actions?.textContent).toContain('Allow');
    expect(actions?.textContent).toContain('Block');
  });

  it('hides filter actions when the log has no recorded domain', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiQueryLogGet.mockReturnValue(
        of({ items: [{ ...SAMPLE_ENTRY, queriedName: null }], totalCount: 1 }),
      );
    });
    const page: HTMLElement = fixture.nativeElement;
    page.querySelector<HTMLButtonElement>('button[aria-expanded="false"]')?.click();
    fixture.detectChanges();
    expect(page.querySelector('[aria-label="Domain filter actions"]')).toBeNull();
  });

  it('searches on init using an empty filter set and the first page', async () => {
    const fixture = await createComponent();

    expect(apiSpy.apiQueryLogGet).toHaveBeenCalledWith({ skip: 0, take: 25 });
    expect(fixture.componentInstance.entries().length).toBe(1);
    expect(fixture.componentInstance.totalCount()).toBe(1);
    expect(fixture.componentInstance.loading()).toBe(false);
  });

  it('scrolls the table sideways inside its card on a narrow screen', async () => {
    const fixture = await createComponent();

    // CoreUI adds this wrapper only when `[responsive]="true"` reaches the table.
    expect(
      (fixture.nativeElement as HTMLElement).querySelector('.table-responsive > table'),
    ).not.toBeNull();
  });

  it('identifies a query type block in the expanded policy details', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiQueryLogGet.mockReturnValue(
        of({
          items: [
            { ...SAMPLE_ENTRY, answerSource: 'Blocked', blockKind: 'QueryType', answerCount: 0 },
          ],
          totalCount: 1,
        }),
      );
    });
    const page: HTMLElement = fixture.nativeElement;
    page.querySelector<HTMLButtonElement>('button[aria-expanded="false"]')!.click();
    fixture.detectChanges();

    expect(page.querySelector('.query-details dd')?.textContent).toBe('Query type');
  });

  it('shows a blocked badge and reveals the matched list and rule when the row is expanded', async () => {
    const fixture = await createComponent(() => {
      authServiceSpy.hasPermission.mockImplementation(
        (permission: string) => permission === 'querylog:read',
      );
      apiSpy.apiQueryLogGet.mockReturnValue(of({ items: [BLOCKED_ENTRY], totalCount: 1 }));
    });
    const page: HTMLElement = fixture.nativeElement;
    const status = page.querySelector('td.cdk-column-answerSource c-badge');
    const toggle = page.querySelector<HTMLButtonElement>('button[aria-expanded="false"]');
    expect(status?.textContent).toContain('Blocked');
    expect(page.textContent).not.toContain('Advertising');
    expect(toggle).not.toBeNull();
    if (!toggle) return;

    toggle.click();
    fixture.detectChanges();

    const detail = page.querySelector<HTMLElement>('#' + toggle.getAttribute('aria-controls'));
    expect(toggle.getAttribute('aria-expanded')).toBe('true');
    expect(detail?.textContent).toContain('Advertising');
    expect(detail?.textContent).toContain('example.com');
    expect(detail?.textContent).toContain('AD flag');
    expect(detail?.textContent).toContain('Clear');
    expect(detail?.querySelector('pre')?.textContent).toBe(BLOCKED_ENTRY.answerSummary);
    expect(page.querySelector('td.cdk-column-elapsedMicroseconds')?.textContent).toContain(
      '1.25 ms',
    );

    toggle.click();
    fixture.detectChanges();

    expect(toggle.getAttribute('aria-expanded')).toBe('false');
    expect(page.textContent).not.toContain('Advertising');
  });

  it('shows an UPDATE badge and sends the selected opcode as a server filter', async () => {
    const fixture = await createComponent(() =>
      apiSpy.apiQueryLogGet.mockReturnValue(
        of({
          items: [
            { ...SAMPLE_ENTRY, opcode: 'Update', queriedType: 'SOA' },
            { ...SAMPLE_ENTRY, id: 'e2' },
          ],
          totalCount: 2,
        }),
      ),
    );
    const page: HTMLElement = fixture.nativeElement;
    const opcode = page.querySelector<HTMLSelectElement>('#query-log-opcode');
    const badges = Array.from(page.querySelectorAll<HTMLElement>('td c-badge'));
    expect(badges.filter((badge) => badge.textContent?.trim() === 'UPDATE').length).toBe(1);
    expect(badges.some((badge) => badge.textContent?.trim() === 'QUERY')).toBe(false);
    expect(opcode).not.toBeNull();
    if (!opcode) return;

    opcode.value = 'Update';
    opcode.dispatchEvent(new Event('change'));
    await fixture.componentInstance.search();

    expect(apiSpy.apiQueryLogGet).toHaveBeenCalledWith({ skip: 0, take: 25, opcode: 'Update' });
  });

  it('applies dashboard link filters on the initial request and clears them with the form', async () => {
    const fixture = await createComponent(undefined, {
      name: 'example.com',
      blocked: 'true',
      answerSource: 'Blocked',
      blockListId: BLOCKED_ENTRY.blockListId,
      opcode: 'QUERY',
    });

    expect(apiSpy.apiQueryLogGet).toHaveBeenCalledExactlyOnceWith({
      skip: 0,
      take: 25,
      domain: 'example.com',
      blocked: true,
      answerSource: 'Blocked',
      blockListId: BLOCKED_ENTRY.blockListId,
      opcode: 'Query',
    });
    const page: HTMLElement = fixture.nativeElement;
    expect(page.querySelector<HTMLInputElement>('#query-log-domain')?.value).toBe('example.com');
    expect(page.querySelector<HTMLSelectElement>('#query-log-blocked')?.value).toBe('true');
    expect(page.querySelector<HTMLSelectElement>('#query-log-answer-source')?.value).toBe(
      'Blocked',
    );

    await fixture.componentInstance.resetFilters();

    expect(apiSpy.apiQueryLogGet).toHaveBeenCalledWith({ skip: 0, take: 25 });
  });

  it('can filter by the matched list from a row without loading the filter list resource', async () => {
    const fixture = await createComponent(() =>
      apiSpy.apiQueryLogGet.mockReturnValue(of({ items: [BLOCKED_ENTRY], totalCount: 1 })),
    );
    const page: HTMLElement = fixture.nativeElement;
    page.querySelector<HTMLButtonElement>('button[aria-expanded="false"]')?.click();
    fixture.detectChanges();
    const filterButton = Array.from(page.querySelectorAll<HTMLButtonElement>('button')).find(
      (button) => button.textContent?.trim() === 'Filter by this list',
    );
    expect(filterButton).toBeDefined();
    filterButton?.click();

    expect(apiSpy.apiQueryLogGet).toHaveBeenCalledWith({
      skip: 0,
      take: 25,
      blockListId: BLOCKED_ENTRY.blockListId,
    });
  });

  it('shows an upstream and preserves literal answer text when blocked replies are excluded', async () => {
    const summary = '<b>first record</b>\nsecond record';
    const fixture = await createComponent(
      () =>
        apiSpy.apiQueryLogGet.mockReturnValue(
          of({
            items: [
              {
                ...SAMPLE_ENTRY,
                answerSource: 'Forwarder',
                upstream: 'Office DNS',
                answerSummary: summary,
                isAuthenticData: true,
              },
            ],
            totalCount: 1,
          }),
        ),
      { blocked: 'false', domain: 'example.com', fromUtc: '2026-08-30T12:00:00-04:00' },
    );
    const page: HTMLElement = fixture.nativeElement;
    expect(apiSpy.apiQueryLogGet).toHaveBeenCalledWith({
      skip: 0,
      take: 25,
      blocked: false,
      domain: 'example.com',
      fromUtc: '2026-08-30T16:00:00.000Z',
    });
    expect(page.querySelector('td.cdk-column-answerSource')?.textContent).toContain('Forwarded');

    page.querySelector<HTMLButtonElement>('button[aria-expanded="false"]')?.click();
    fixture.detectChanges();

    expect(page.querySelector('.query-details')?.textContent).toContain('Office DNS');
    expect(page.querySelector('.query-details')?.textContent).toContain('Set');
    expect(page.querySelector('.query-details pre')?.textContent).toBe(summary);
    expect(page.querySelector('.query-details pre b')).toBeNull();
  });

  it('hides the clear-log action when the session lacks querylog:write', async () => {
    const fixture = await createComponent(() =>
      authServiceSpy.hasPermission.mockReturnValue(false),
    );

    expect(fixture.componentInstance.canClear).toBe(false);
  });

  it('shows the clear-log action when the session holds querylog:write', async () => {
    const fixture = await createComponent();

    expect(fixture.componentInstance.canClear).toBe(true);
  });

  it('search() re-issues the search from the first page using the current filter values', async () => {
    const fixture = await createComponent();

    fixture.componentInstance.pageIndex.set(3);
    fixture.componentInstance.filterForm.patchValue({ domain: 'example.com' });
    await fixture.componentInstance.search();

    expect(fixture.componentInstance.pageIndex()).toBe(0);
    expect(apiSpy.apiQueryLogGet).toHaveBeenCalledWith({
      skip: 0,
      take: 25,
      domain: 'example.com',
    });
  });

  it('resetFilters() clears every field, then re-searches with no filters', async () => {
    const fixture = await createComponent();

    fixture.componentInstance.filterForm.patchValue({ domain: 'example.com' });
    await fixture.componentInstance.resetFilters();

    expect(fixture.componentInstance.filterForm.getRawValue().domain).toBe('');
    expect(apiSpy.apiQueryLogGet).toHaveBeenCalledWith({ skip: 0, take: 25 });
  });

  it('onPageChange() re-searches at the new page/size', async () => {
    const fixture = await createComponent();

    await fixture.componentInstance.onPageChange({ pageIndex: 2, pageSize: 10 });

    expect(apiSpy.apiQueryLogGet).toHaveBeenCalledWith({ skip: 20, take: 10 });
  });

  it('shows an error message when the search fails', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiQueryLogGet.mockReturnValue(
        throwError(() => new HttpErrorResponse({ status: 400, error: 'bad filter' })),
      );
    });

    expect(fixture.componentInstance.errorMessage()).toBe('bad filter');
  });

  it('clearLog() does nothing when the confirmation dialog is dismissed', async () => {
    const fixture = await createComponent();

    const clearPromise = fixture.componentInstance.clearLog();
    fixture.componentInstance.onConfirmDialogResolved(false);
    await clearPromise;

    expect(apiSpy.apiQueryLogDelete).not.toHaveBeenCalled();
  });

  it('clearLog() deletes every entry and re-searches after confirmation', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiQueryLogDelete.mockReturnValue(of({ deletedCount: 7 }));
    });

    const clearPromise = fixture.componentInstance.clearLog();
    fixture.componentInstance.onConfirmDialogResolved(true);
    await clearPromise;

    expect(apiSpy.apiQueryLogDelete).toHaveBeenCalled();
    expect(notificationSpy.success).toHaveBeenCalledWith('Deleted 7 log entries.');
    expect(apiSpy.apiQueryLogGet).toHaveBeenCalledTimes(2);
  });

  it('clearLog() shows an error notification when the delete fails', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiQueryLogDelete.mockReturnValue(
        throwError(() => new HttpErrorResponse({ status: 403, error: 'forbidden' })),
      );
    });

    const clearPromise = fixture.componentInstance.clearLog();
    fixture.componentInstance.onConfirmDialogResolved(true);
    await clearPromise;

    expect(notificationSpy.error).toHaveBeenCalledWith('forbidden');
    expect(fixture.componentInstance.clearing()).toBe(false);
  });

  it('labels a row with the MAC or DUID its client was resolved to', async () => {
    const fixture = await createComponent(() =>
      apiSpy.apiQueryLogGet.mockReturnValue(
        of({
          items: [
            {
              ...SAMPLE_ENTRY,
              clientIdentifier: 'aa:bb:cc:dd:ee:ff',
              clientProtocolVersion: 'IPv4',
            },
            {
              ...SAMPLE_ENTRY,
              id: 'e2',
              clientIdentifier: '00:01:00:01:2c:aa',
              clientProtocolVersion: 'IPv6',
            },
          ],
          skip: 0,
          take: 25,
          totalCount: 2,
        }),
      ),
    );

    const cells: HTMLElement[] = Array.from(
      fixture.nativeElement.querySelectorAll('td.cdk-column-clientIdentifier'),
    );
    expect(cells[0].textContent).toContain('MAC');
    expect(cells[0].textContent).toContain('aa:bb:cc:dd:ee:ff');
    expect(cells[1].textContent).toContain('DUID');
  });

  it('clicking a client ID filters the log to that client', async () => {
    const fixture = await createComponent();
    apiSpy.apiQueryLogGet.mockClear();

    await fixture.componentInstance.filterByClientIdentifier({
      ...SAMPLE_ENTRY,
      clientIdentifier: 'aa:bb:cc:dd:ee:ff',
      clientProtocolVersion: 'IPv4',
    } as never);

    expect(apiSpy.apiQueryLogGet).toHaveBeenCalledWith({
      skip: 0,
      take: 25,
      clientIdentifier: 'aa:bb:cc:dd:ee:ff',
      clientProtocolVersion: 'IPv4',
    });
  });
});
