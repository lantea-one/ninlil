import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { HttpErrorResponse } from '@angular/common/http';
import { of, throwError } from 'rxjs';
import {
  NotificationChannelKindEnum,
  WebhookAuthModeEnum,
  NotificationChannelsService,
} from '../../../api-client-legacy';
import { AuthService } from '../../../core/auth/auth.service';
import { NotificationService } from '../../../shared/notification/notification.service';
import { NotificationChannelListComponent } from './notification-channel-list.component';

/** Waits for the initial API promises to update the view. */
function flushMicrotasks(): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, 0));
}

/**
 * These tests cover the notification channel list: loading and paging, the toggle and delete with its
 * confirmation. TestBed with spy-backed `NotificationChannelsService` and `NotificationService`.
 */
describe('NotificationChannelListComponent', () => {
  let notificationChannelsApiSpy: {
    apiNotificationChannelsGet: jasmine.Spy;
    apiNotificationChannelsIdPatch: jasmine.Spy;
    apiNotificationChannelsIdDelete: jasmine.Spy;
  };
  let notificationSpy: { success: jasmine.Spy; error: jasmine.Spy };

  /** Creates the list with sample channels of both kinds. */
  async function createComponent(canWrite = false) {
    notificationChannelsApiSpy = jasmine.createSpyObj('NotificationChannelsService', [
      'apiNotificationChannelsGet',
      'apiNotificationChannelsIdPatch',
      'apiNotificationChannelsIdDelete',
    ]);
    notificationSpy = jasmine.createSpyObj('NotificationService', ['success', 'error']);

    notificationChannelsApiSpy.apiNotificationChannelsGet.and.returnValue(
      of({
        items: [
          {
            id: 'hook-1',
            kind: NotificationChannelKindEnum.Webhook,
            name: 'alert-zone-changes',
            targetUrl: 'https://example.com/notification-channels/ninlil',
            eventTypeNames: ['DnsZoneChanged'],
            authMode: WebhookAuthModeEnum.None,
            hasHmacSigningSecret: false,
            maxDeliveryAttempts: 5,
            isDisabled: false,
          },
          {
            id: 'mail-1',
            kind: NotificationChannelKindEnum.Email,
            name: 'alert-operator',
            emailRecipients: ['operator@example.test', 'backup@example.test'],
            eventTypeNames: ['DnsZoneChanged'],
            maxDeliveryAttempts: 2,
            isDisabled: false,
          },
        ],
        skip: 0,
        take: 25,
        totalCount: 2,
      }),
    );

    await TestBed.configureTestingModule({
      imports: [NotificationChannelListComponent],
      providers: [
        provideRouter([]),
        {
          provide: AuthService,
          useValue: {
            hasPermission: (permission: string) => canWrite && permission === 'notifications:write',
          },
        },
        { provide: NotificationChannelsService, useValue: notificationChannelsApiSpy },
        { provide: NotificationService, useValue: notificationSpy },
      ],
    }).compileComponents();

    const fixture = TestBed.createComponent(NotificationChannelListComponent);
    fixture.detectChanges();
    await flushMicrotasks();
    fixture.detectChanges();
    return fixture;
  }

  it('loads the first page of channels on init', async () => {
    const fixture = await createComponent();

    expect(notificationChannelsApiSpy.apiNotificationChannelsGet).toHaveBeenCalledWith({
      skip: 0,
      take: 25,
    });
    expect(fixture.componentInstance.channels().length).toBe(2);
    expect(fixture.componentInstance.totalCount()).toBe(2);
    expect(fixture.componentInstance.loading()).toBeFalse();
  });

  it('shows the destination for both webhook and email channels', async () => {
    const fixture = await createComponent();
    const content = (fixture.nativeElement as HTMLElement).textContent;

    expect(content).toContain('Webhook');
    expect(content).toContain('https://example.com/notification-channels/ninlil');
    expect(content).toContain('Email');
    expect(content).toContain('operator@example.test, backup@example.test');
  });

  it('keeps delivery history available and disables changes for a reader', async () => {
    const fixture = await createComponent();
    const root: HTMLElement = fixture.nativeElement;

    expect(root.textContent).not.toContain('New channel');
    expect(root.querySelector('[aria-label="Edit channel"]')).toBeNull();
    expect(root.querySelector('[aria-label="Delete channel"]')).toBeNull();
    expect(root.querySelector('[aria-label="View delivery history"]')).not.toBeNull();
    expect(root.querySelector('button[disabled]')?.textContent).toContain('Enabled');
  });

  it('offers channel actions to users with write permission', async () => {
    const fixture = await createComponent(true);
    const root: HTMLElement = fixture.nativeElement;

    expect(root.textContent).toContain('New channel');
    expect(root.querySelector('[aria-label="Edit channel"]')).not.toBeNull();
    expect(root.querySelector('[aria-label="Delete channel"]')).not.toBeNull();
  });

  it('onPageChange() requests the correctly offset skip/take, per the chosen page size', async () => {
    const fixture = await createComponent();

    await fixture.componentInstance.onPageChange({ pageIndex: 1, pageSize: 10 });

    expect(notificationChannelsApiSpy.apiNotificationChannelsGet).toHaveBeenCalledWith({
      skip: 10,
      take: 10,
    });
  });

  it('toggleDisabled() sends a single-field merge patch, then reloads the page', async () => {
    const fixture = await createComponent();
    notificationChannelsApiSpy.apiNotificationChannelsIdPatch.and.returnValue(of(undefined));

    await fixture.componentInstance.toggleDisabled(fixture.componentInstance.channels()[0]);

    expect(notificationChannelsApiSpy.apiNotificationChannelsIdPatch).toHaveBeenCalledWith({
      id: 'hook-1',
      body: { isDisabled: true },
    });
    expect(notificationChannelsApiSpy.apiNotificationChannelsGet).toHaveBeenCalledTimes(2);
    expect(notificationSpy.success).toHaveBeenCalled();
  });

  it('deleteChannel() does nothing when the confirmation dialog is dismissed', async () => {
    const fixture = await createComponent();

    const deletePromise = fixture.componentInstance.deleteChannel(
      fixture.componentInstance.channels()[0],
    );
    fixture.componentInstance.onConfirmDialogResolved(false);
    await deletePromise;

    expect(notificationChannelsApiSpy.apiNotificationChannelsIdDelete).not.toHaveBeenCalled();
  });

  it('deleteChannel() deletes and reloads the page once the confirmation dialog is accepted', async () => {
    const fixture = await createComponent();
    notificationChannelsApiSpy.apiNotificationChannelsIdDelete.and.returnValue(of(undefined));

    const deletePromise = fixture.componentInstance.deleteChannel(
      fixture.componentInstance.channels()[0],
    );
    fixture.componentInstance.onConfirmDialogResolved(true);
    await deletePromise;

    expect(notificationChannelsApiSpy.apiNotificationChannelsIdDelete).toHaveBeenCalledWith({
      id: 'hook-1',
    });
    expect(notificationSpy.success).toHaveBeenCalled();
    expect(notificationChannelsApiSpy.apiNotificationChannelsGet).toHaveBeenCalledTimes(2);
  });

  it('shows an error notification when delete fails', async () => {
    const fixture = await createComponent();
    notificationChannelsApiSpy.apiNotificationChannelsIdDelete.and.returnValue(
      throwError(() => new HttpErrorResponse({ status: 409, error: 'in use' })),
    );

    const deletePromise = fixture.componentInstance.deleteChannel(
      fixture.componentInstance.channels()[0],
    );
    fixture.componentInstance.onConfirmDialogResolved(true);
    await deletePromise;

    expect(notificationSpy.error).toHaveBeenCalledWith('in use');
  });
});
