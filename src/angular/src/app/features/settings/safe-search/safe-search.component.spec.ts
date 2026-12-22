import type { Mock } from 'vitest';
import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { HttpErrorResponse } from '@angular/common/http';
import { SafeSearchService } from '../../../api-client';
import { NotificationService } from '../../../shared/notification/notification.service';
import { SafeSearchComponent } from './safe-search.component';

function flushMicrotasks(): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, 0));
}

/**
 * These tests cover the safe search panel: loading the catalog, enabling (with the rewrite-switch
 * notice) and disabling an entry, errors, and scoping to a client group. TestBed with a spy-backed
 * `SafeSearchService` and `NotificationService`.
 */
describe('SafeSearchComponent', () => {
  let apiSpy: {
    apiSafeSearchGet: Mock;
    apiSafeSearchKeyPost: Mock;
    apiSafeSearchKeyDelete: Mock;
  };
  let notificationSpy: { success: Mock; error: Mock };

  async function createComponent() {
    apiSpy = {
      apiSafeSearchGet: vi.fn(),
      apiSafeSearchKeyPost: vi.fn(),
      apiSafeSearchKeyDelete: vi.fn(),
    };
    notificationSpy = { success: vi.fn(), error: vi.fn() };

    apiSpy.apiSafeSearchGet.mockReturnValue(
      of([
        {
          key: 'google',
          displayName: 'Google Search',
          description: "Forces Google's own SafeSearch filtering.",
          sourceDocumentationUrl: 'https://support.google.com/websearch/answer/186669',
          hostnameCount: 2,
          isEnabled: false,
        },
      ]),
    );

    await TestBed.configureTestingModule({
      imports: [SafeSearchComponent],
      providers: [
        { provide: SafeSearchService, useValue: apiSpy },
        { provide: NotificationService, useValue: notificationSpy },
      ],
    }).compileComponents();

    const fixture = TestBed.createComponent(SafeSearchComponent);
    fixture.detectChanges();
    await flushMicrotasks();
    fixture.detectChanges();
    return fixture;
  }

  it('loads the catalog on init', async () => {
    const fixture = await createComponent();

    expect(apiSpy.apiSafeSearchGet).toHaveBeenCalled();
    expect(fixture.componentInstance.engines().length).toBe(1);
    expect(fixture.componentInstance.loading()).toBe(false);
  });

  it('toggle() enables a disabled entry and mentions the rewrite-toggle side effect', async () => {
    const fixture = await createComponent();
    apiSpy.apiSafeSearchKeyPost.mockReturnValue(
      of({ key: 'google', displayName: 'Google Search', isEnabled: true }),
    );
    apiSpy.apiSafeSearchGet.mockReturnValue(
      of([{ key: 'google', displayName: 'Google Search', isEnabled: true }]),
    );

    await fixture.componentInstance.toggle(fixture.componentInstance.engines()[0]);

    expect(apiSpy.apiSafeSearchKeyPost).toHaveBeenCalledWith(
      expect.objectContaining({ key: 'google' }),
    );
    expect(notificationSpy.success).toHaveBeenCalledWith(
      expect.stringContaining('turned on network-wide'),
    );
  });

  it('toggle() disables an already-enabled entry', async () => {
    const fixture = await createComponent();
    fixture.componentInstance.engines.set([
      { key: 'google', displayName: 'Google Search', isEnabled: true },
    ]);
    apiSpy.apiSafeSearchKeyDelete.mockReturnValue(of(undefined));
    apiSpy.apiSafeSearchGet.mockReturnValue(
      of([{ key: 'google', displayName: 'Google Search', isEnabled: false }]),
    );

    await fixture.componentInstance.toggle(fixture.componentInstance.engines()[0]);

    expect(apiSpy.apiSafeSearchKeyDelete).toHaveBeenCalledWith(
      expect.objectContaining({ key: 'google' }),
    );
    expect(notificationSpy.success).toHaveBeenCalledWith(expect.stringContaining('disabled'));
  });

  it('shows an error message when a toggle fails', async () => {
    const fixture = await createComponent();
    apiSpy.apiSafeSearchKeyPost.mockReturnValue(
      throwError(() => new HttpErrorResponse({ status: 409, error: 'conflict' })),
    );

    await fixture.componentInstance.toggle(fixture.componentInstance.engines()[0]);

    expect(fixture.componentInstance.errorMessage()).toBeTruthy();
  });

  it('forwards an optional clientGroupId input on every load and toggle call', async () => {
    apiSpy = {
      apiSafeSearchGet: vi.fn(),
      apiSafeSearchKeyPost: vi.fn(),
      apiSafeSearchKeyDelete: vi.fn(),
    };
    notificationSpy = { success: vi.fn(), error: vi.fn() };
    apiSpy.apiSafeSearchGet.mockReturnValue(
      of([{ key: 'google', displayName: 'Google Search', isEnabled: false }]),
    );

    await TestBed.configureTestingModule({
      imports: [SafeSearchComponent],
      providers: [
        { provide: SafeSearchService, useValue: apiSpy },
        { provide: NotificationService, useValue: notificationSpy },
      ],
    }).compileComponents();

    const fixture = TestBed.createComponent(SafeSearchComponent);
    fixture.componentInstance.clientGroupId = 'group-456';
    fixture.detectChanges();
    await flushMicrotasks();
    fixture.detectChanges();

    expect(apiSpy.apiSafeSearchGet).toHaveBeenCalledWith(
      expect.objectContaining({ clientGroupId: 'group-456' }),
    );

    apiSpy.apiSafeSearchKeyPost.mockReturnValue(
      of({ key: 'google', displayName: 'Google Search', isEnabled: true }),
    );
    await fixture.componentInstance.toggle(fixture.componentInstance.engines()[0]);

    expect(apiSpy.apiSafeSearchKeyPost).toHaveBeenCalledWith(
      expect.objectContaining({ key: 'google', clientGroupId: 'group-456' }),
    );
  });
});
