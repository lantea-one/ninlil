import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { HttpErrorResponse } from '@angular/common/http';
import { of, throwError } from 'rxjs';
import {
  WebhookAuthModeEnum,
  NotificationChannelKindEnum,
  NotificationDeliveryStatusEnum,
  NotificationChannelsService,
} from '../../../api-client-legacy';
import { Clipboard } from '@angular/cdk/clipboard';
import {
  NotificationDeliveriesComponent,
  formatPayload,
} from './notification-deliveries.component';

/** Waits for the initial API promises to update the view. */
function flushMicrotasks(): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, 0));
}

/**
 * These tests cover a notification channel's delivery history: loading and paging, status colors, errors, the
 * payload dialog and copy, and the pretty-print helper. TestBed with a spy-backed
 * `NotificationChannelsService` and a stubbed route.
 */
describe('NotificationDeliveriesComponent', () => {
  let notificationChannelsApiSpy: {
    apiNotificationChannelsIdGet: jasmine.Spy;
    apiNotificationChannelsIdDeliveriesGet: jasmine.Spy;
  };

  /** Creates the delivery page for the requested channel kind. */
  async function createComponent(
    channelId: string | null = 'hook-1',
    kind: NotificationChannelKindEnum = NotificationChannelKindEnum.Webhook,
  ) {
    notificationChannelsApiSpy = jasmine.createSpyObj('NotificationChannelsService', [
      'apiNotificationChannelsIdGet',
      'apiNotificationChannelsIdDeliveriesGet',
    ]);

    notificationChannelsApiSpy.apiNotificationChannelsIdGet.and.returnValue(
      of({
        id: 'hook-1',
        name: 'zone-change-notifier',
        kind,
        targetUrl: 'https://example.com/notification-channels/ninlil',
        eventTypeNames: ['DnsZoneChanged'],
        authMode: WebhookAuthModeEnum.None,
        hasHmacSigningSecret: false,
        maxDeliveryAttempts: 5,
        isDisabled: false,
      }),
    );
    notificationChannelsApiSpy.apiNotificationChannelsIdDeliveriesGet.and.returnValue(
      of({
        items: [
          {
            id: 'attempt-1',
            channelId: 'hook-1',
            channelName: 'zone-change-notifier',
            channelKind: kind,
            eventTypeName: 'DnsZoneChanged',
            status: NotificationDeliveryStatusEnum.Succeeded,
            attemptCount: 1,
            maxAttempts: 5,
            lastAttemptedAtUtc: '2026-09-10T22:03:11+00:00',
            lastHttpStatusCode: 200,
            payload: '{"zoneId":"z-1","changeKind":"Updated"}',
            completedAtUtc: '2026-09-10T22:03:12+00:00',
          },
        ],
        skip: 0,
        take: 25,
        totalCount: 1,
      }),
    );

    await TestBed.configureTestingModule({
      imports: [NotificationDeliveriesComponent],
      providers: [
        provideRouter([]),
        { provide: NotificationChannelsService, useValue: notificationChannelsApiSpy },
        {
          provide: ActivatedRoute,
          useValue: {
            snapshot: {
              paramMap: convertToParamMap(channelId ? { id: channelId } : {}),
            },
          },
        },
      ],
    }).compileComponents();

    const fixture = TestBed.createComponent(NotificationDeliveriesComponent);
    fixture.detectChanges();
    await flushMicrotasks();
    fixture.detectChanges();
    return fixture;
  }

  it('loads the channel name and the first page of delivery attempts on init', async () => {
    const fixture = await createComponent();

    expect(notificationChannelsApiSpy.apiNotificationChannelsIdGet).toHaveBeenCalledWith({
      id: 'hook-1',
    });
    expect(notificationChannelsApiSpy.apiNotificationChannelsIdDeliveriesGet).toHaveBeenCalledWith({
      id: 'hook-1',
      skip: 0,
      take: 25,
    });
    expect(fixture.componentInstance.channel()?.name).toBe('zone-change-notifier');
    expect(fixture.componentInstance.attempts().length).toBe(1);
    expect(fixture.componentInstance.totalCount()).toBe(1);
    expect(fixture.componentInstance.loading()).toBeFalse();
  });

  it('onPageChange() requests the correctly offset skip/take, per the chosen page size', async () => {
    const fixture = await createComponent();

    await fixture.componentInstance.onPageChange({ pageIndex: 1, pageSize: 10 });

    expect(notificationChannelsApiSpy.apiNotificationChannelsIdDeliveriesGet).toHaveBeenCalledWith({
      id: 'hook-1',
      skip: 10,
      take: 10,
    });
  });

  it('statusBadgeColor() maps every real delivery status onto its own severity color', async () => {
    const fixture = await createComponent();

    expect(
      fixture.componentInstance.statusBadgeColor(NotificationDeliveryStatusEnum.Succeeded),
    ).toBe('success');
    expect(
      fixture.componentInstance.statusBadgeColor(NotificationDeliveryStatusEnum.DeadLettered),
    ).toBe('danger');
    expect(fixture.componentInstance.statusBadgeColor(NotificationDeliveryStatusEnum.Pending)).toBe(
      'warning',
    );
  });

  it('shows an error message when loading the delivery history fails', async () => {
    notificationChannelsApiSpy = jasmine.createSpyObj('NotificationChannelsService', [
      'apiNotificationChannelsIdGet',
      'apiNotificationChannelsIdDeliveriesGet',
    ]);
    notificationChannelsApiSpy.apiNotificationChannelsIdGet.and.returnValue(of(null));
    notificationChannelsApiSpy.apiNotificationChannelsIdDeliveriesGet.and.returnValue(
      throwError(() => new HttpErrorResponse({ status: 404, error: 'not found' })),
    );

    await TestBed.configureTestingModule({
      imports: [NotificationDeliveriesComponent],
      providers: [
        provideRouter([]),
        { provide: NotificationChannelsService, useValue: notificationChannelsApiSpy },
        {
          provide: ActivatedRoute,
          useValue: { snapshot: { paramMap: convertToParamMap({ id: 'hook-1' }) } },
        },
      ],
    }).compileComponents();

    const fixture = TestBed.createComponent(NotificationDeliveriesComponent);
    fixture.detectChanges();
    await flushMicrotasks();
    fixture.detectChanges();

    expect(fixture.componentInstance.errorMessage()).toBe('not found');
  });
  it("shows a delivery's payload, pretty-printed, in the payload dialog", async () => {
    const fixture = await createComponent();
    const component = fixture.componentInstance;

    component.showPayload(component.attempts()[0]);
    fixture.detectChanges();

    expect(component.formattedPayload()).toBe(
      JSON.stringify({ zoneId: 'z-1', changeKind: 'Updated' }, null, 2),
    );
    const pre: HTMLElement | null = document.querySelector('pre.payload');
    expect(pre?.textContent).toContain('"changeKind": "Updated"');

    component.closePayload();
    expect(component.payloadAttempt()).toBeNull();
  });

  it('copies the payload exactly as sent, not the pretty-printed form', async () => {
    const fixture = await createComponent();
    const component = fixture.componentInstance;
    const copySpy = spyOn(TestBed.inject(Clipboard), 'copy').and.returnValue(true);

    component.showPayload(component.attempts()[0]);
    component.copyPayload();

    expect(copySpy).toHaveBeenCalledWith('{"zoneId":"z-1","changeKind":"Updated"}');
    expect(component.payloadCopied()).toBeTrue();
  });

  it('shows when each delivery completed', async () => {
    const fixture = await createComponent();
    const text = (fixture.nativeElement as HTMLElement).textContent ?? '';

    expect(fixture.componentInstance.displayedColumns()).toContain('completedAtUtc');
    expect(text).toContain('Completed');
  });

  it('omits the HTTP status column for email deliveries', async () => {
    const fixture = await createComponent('hook-1', NotificationChannelKindEnum.Email);
    const text = (fixture.nativeElement as HTMLElement).textContent ?? '';

    expect(text).toContain('Completed');
    expect(text).not.toContain('Last HTTP status');
  });

  describe('formatPayload', () => {
    it('shows text that is not valid JSON unchanged', () => {
      expect(formatPayload('not json')).toBe('not json');
    });

    it('shows nothing for a missing payload', () => {
      expect(formatPayload(null)).toBe('');
    });
  });
});
