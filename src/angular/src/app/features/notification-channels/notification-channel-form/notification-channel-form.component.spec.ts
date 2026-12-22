import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';
import { HttpErrorResponse } from '@angular/common/http';
import { of, throwError } from 'rxjs';
import {
  NotificationChannelKindEnum,
  NotificationChannelsService,
  SmtpSettingsService,
  WebhookAuthModeEnum,
} from '../../../api-client-legacy';
import { AuthService } from '../../../core/auth/auth.service';
import { NotificationService } from '../../../shared/notification/notification.service';
import { NotificationChannelFormComponent } from './notification-channel-form.component';

/** Waits for observable results to reach the form. */
function flushMicrotasks(): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, 0));
}

/**
 * Uses a stubbed API to check channel editing, event choices, SMTP hints, webhook presets,
 * credential rotation, one-time secret display and the result of a test send.
 */
describe('NotificationChannelFormComponent', () => {
  let channelsApiSpy: {
    apiNotificationChannelsEventTypesGet: jasmine.Spy;
    apiNotificationChannelsIdTestPost: jasmine.Spy;
    apiNotificationChannelsIdGet: jasmine.Spy;
    apiNotificationChannelsPost: jasmine.Spy;
    apiNotificationChannelsIdPatch: jasmine.Spy;
  };
  let notificationSpy: { success: jasmine.Spy; error: jasmine.Spy };
  let navigateSpy: jasmine.Spy;
  let canReadSmtp: boolean;
  let getSmtp: jasmine.Spy;

  /** Starts the form with controllable notification and SMTP APIs. */
  async function createComponent(channelId: string | null, configureApis?: () => void) {
    channelsApiSpy = jasmine.createSpyObj('NotificationChannelsService', [
      'apiNotificationChannelsIdGet',
      'apiNotificationChannelsEventTypesGet',
      'apiNotificationChannelsIdTestPost',
      'apiNotificationChannelsPost',
      'apiNotificationChannelsIdPatch',
    ]);
    notificationSpy = jasmine.createSpyObj('NotificationService', ['success', 'error']);

    channelsApiSpy.apiNotificationChannelsEventTypesGet.and.returnValue(of(['DnsZoneChanged']));
    canReadSmtp = false;
    getSmtp = jasmine.createSpy('apiSmtpSettingsGet').and.returnValue(of({}));
    configureApis?.();

    await TestBed.configureTestingModule({
      imports: [NotificationChannelFormComponent],
      providers: [
        provideRouter([]),
        {
          provide: AuthService,
          useValue: {
            hasPermission: (permission: string) =>
              permission === 'smtpsettings:read' && canReadSmtp,
          },
        },
        { provide: SmtpSettingsService, useValue: { apiSmtpSettingsGet: getSmtp } },
        { provide: NotificationChannelsService, useValue: channelsApiSpy },
        { provide: NotificationService, useValue: notificationSpy },
        {
          provide: ActivatedRoute,
          useValue: {
            snapshot: { paramMap: convertToParamMap(channelId ? { id: channelId } : {}) },
          },
        },
      ],
    }).compileComponents();

    navigateSpy = spyOn(TestBed.inject(Router), 'navigate').and.resolveTo(true);

    const fixture = TestBed.createComponent(NotificationChannelFormComponent);
    fixture.detectChanges();
    await flushMicrotasks();
    fixture.detectChanges();
    return fixture;
  }

  it('create mode: has no owning subscription to load, and defaults the auth mode to None', async () => {
    const fixture = await createComponent(null);

    expect(fixture.componentInstance.isEditMode).toBeFalse();
    expect(channelsApiSpy.apiNotificationChannelsIdGet).not.toHaveBeenCalled();
    expect(fixture.componentInstance.form.controls.authMode.value).toBe(WebhookAuthModeEnum.None);
  });

  it('requires a channel name before saving a new channel', async () => {
    const fixture = await createComponent(null);
    const component = fixture.componentInstance;
    component.form.patchValue({
      targetUrl: 'https://example.org',
      eventTypeNames: ['DnsZoneChanged'],
    });
    expect(component.form.controls.name.value).toBe('');
    expect(component.form.controls.name.hasError('required')).toBeTrue();
    await component.save();
    expect(channelsApiSpy.apiNotificationChannelsPost).not.toHaveBeenCalled();
  });

  it('loads its event choices from the server catalog', async () => {
    const fixture = await createComponent(null);
    const picker: HTMLElement = fixture.nativeElement.querySelector('#webhook-event-types');

    expect(channelsApiSpy.apiNotificationChannelsEventTypesGet).toHaveBeenCalled();
    expect(Array.from(picker.querySelectorAll('input'), (option) => option.value)).toEqual([
      'DnsZoneChanged',
    ]);
  });

  it('groups the catalog’s device and DHCP events under readable labels', async () => {
    const fixture = await createComponent(null, () => {
      channelsApiSpy.apiNotificationChannelsEventTypesGet.and.returnValue(
        of(['ClientDiscovered', 'DhcpLeaseChanged', 'FutureEvent']),
      );
    });
    const picker: HTMLElement = fixture.nativeElement.querySelector('#webhook-event-types');

    expect(
      Array.from(
        picker.querySelectorAll(':scope fieldset > legend'),
        (legend) => legend.textContent,
      ),
    ).toEqual(['Devices', 'DHCP', 'Other events']);
    const discovery = picker.querySelector<HTMLInputElement>('input[value="ClientDiscovered"]');
    const lease = picker.querySelector<HTMLInputElement>('input[value="DhcpLeaseChanged"]');
    expect(discovery?.labels?.[0].textContent).toBe('Device discovered');
    expect(lease?.labels?.[0].textContent).toBe('DHCP lease changed');
    expect(picker.textContent).toContain('Ninlil finds a new device after establishing');
    expect(picker.textContent).toContain('FutureEvent');
    expect(picker.textContent).not.toContain('Device went offline');
  });

  it('saves the event names from the checked boxes and clears unchecked choices', async () => {
    const fixture = await createComponent(null, () => {
      channelsApiSpy.apiNotificationChannelsEventTypesGet.and.returnValue(
        of(['ClientDiscovered', 'DhcpLeaseChanged', 'FutureEvent']),
      );
      channelsApiSpy.apiNotificationChannelsPost.and.returnValue(of({ channel: { id: 'alerts' } }));
    });
    const component = fixture.componentInstance;
    component.form.patchValue({ name: 'Alerts', targetUrl: 'https://example.org' });
    const picker: HTMLElement = fixture.nativeElement.querySelector('#webhook-event-types');
    const discovery = picker.querySelector<HTMLInputElement>('input[value="ClientDiscovered"]');
    const lease = picker.querySelector<HTMLInputElement>('input[value="DhcpLeaseChanged"]');
    const future = picker.querySelector<HTMLInputElement>('input[value="FutureEvent"]');

    discovery?.click();
    lease?.click();
    discovery?.click();
    future?.click();
    await component.save();

    expect(channelsApiSpy.apiNotificationChannelsPost).toHaveBeenCalledWith({
      notificationChannelCreateRequest: jasmine.objectContaining({
        eventTypeNames: ['DhcpLeaseChanged', 'FutureEvent'],
      }),
    });
  });

  it('shows e-mail fields and saves recipients without webhook settings', async () => {
    const fixture = await createComponent(null, () => {
      channelsApiSpy.apiNotificationChannelsPost.and.returnValue(of({ channel: { id: 'mail' } }));
    });
    const component = fixture.componentInstance;
    expect(fixture.nativeElement.querySelector('#webhook-target-url')).not.toBeNull();
    expect(fixture.nativeElement.querySelector('#notification-email-recipients')).toBeNull();

    component.form.patchValue({
      kind: NotificationChannelKindEnum.Email,
      name: 'Mail alerts',
      targetUrl: 'https://stale.example.org/',
      eventTypeNames: ['DnsZoneChanged'],
      emailRecipients: 'owner@example.org, admin@example.org',
      emailSubjectTemplate: '{{eventType}}',
      emailBodyTemplate: '{{server.hostName}}',
    });
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelector('#webhook-target-url')).toBeNull();
    expect(fixture.nativeElement.querySelector('#notification-email-recipients')).not.toBeNull();
    await component.save();

    const request =
      channelsApiSpy.apiNotificationChannelsPost.calls.mostRecent().args[0]
        .notificationChannelCreateRequest;
    expect(request).toEqual(
      jasmine.objectContaining({
        kind: 'Email',
        emailRecipients: ['owner@example.org', 'admin@example.org'],
        maxDeliveryAttempts: 2,
      }),
    );
    expect(request.targetUrl).toBeUndefined();
    expect(request.authMode).toBeUndefined();
    expect(getSmtp).not.toHaveBeenCalled();
  });

  it('warns when SMTP is unconfigured and the operator can read its settings', async () => {
    const fixture = await createComponent(null, () => {
      canReadSmtp = true;
    });
    fixture.componentInstance.form.controls.kind.setValue(NotificationChannelKindEnum.Email);
    await flushMicrotasks();
    fixture.detectChanges();

    expect(getSmtp).toHaveBeenCalled();
    expect(fixture.nativeElement.querySelector('c-alert')?.textContent).toContain(
      'Set an SMTP host',
    );
  });

  it('fills the JSON template and URL hint when the operator selects ntfy', async () => {
    const fixture = await createComponent(null);
    const picker: HTMLSelectElement = fixture.nativeElement.querySelector('#webhook-preset');
    picker.value = 'ntfy';
    picker.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    const { payloadTemplate, payloadContentType } = fixture.componentInstance.form.getRawValue();
    expect(JSON.parse(payloadTemplate)).toEqual(
      jasmine.objectContaining({ topic: 'ninlil-alerts', title: '{{eventType}}' }),
    );
    expect(payloadContentType).toBe('application/json');
    expect(fixture.nativeElement.querySelector('#webhook-target-url').placeholder).toBe(
      'https://ntfy.example.com/',
    );
  });

  it('sends a test for the saved channel ID and displays the delivery outcome', async () => {
    const fixture = await createComponent('saved', () => {
      channelsApiSpy.apiNotificationChannelsIdGet.and.returnValue(
        of({ id: 'saved', kind: NotificationChannelKindEnum.Webhook }),
      );
      channelsApiSpy.apiNotificationChannelsIdTestPost.and.returnValue(
        of({ success: false, statusCode: 503, errorMessage: 'Receiver unavailable' }),
      );
    });
    fixture.componentInstance.form.controls.targetUrl.setValue('https://unsaved.example.org/');
    const button: HTMLButtonElement = fixture.nativeElement.querySelector(
      'button[title="Uses the saved channel settings"]',
    );
    button.click();
    await flushMicrotasks();
    fixture.detectChanges();

    expect(channelsApiSpy.apiNotificationChannelsIdTestPost).toHaveBeenCalledOnceWith({
      id: 'saved',
    });
    expect(channelsApiSpy.apiNotificationChannelsIdPatch).not.toHaveBeenCalled();
    expect(
      fixture.nativeElement.querySelector('[data-testid="notification-test-outcome"]').textContent,
    ).toContain('HTTP 503');
    expect(
      fixture.nativeElement.querySelector('[data-testid="notification-test-outcome"]').textContent,
    ).toContain('Receiver unavailable');
  });

  it('keeps the saved e-mail kind locked and confirms a successful test send', async () => {
    const fixture = await createComponent('saved-mail', () => {
      channelsApiSpy.apiNotificationChannelsIdGet.and.returnValue(
        of({
          id: 'saved-mail',
          kind: NotificationChannelKindEnum.Email,
          emailRecipients: ['owner@example.org'],
        }),
      );
      channelsApiSpy.apiNotificationChannelsIdTestPost.and.returnValue(of({ success: true }));
    });

    expect(fixture.componentInstance.form.controls.kind.disabled).toBeTrue();
    expect(fixture.nativeElement.querySelector('#notification-email-recipients').value).toBe(
      'owner@example.org',
    );
    await fixture.componentInstance.sendTest();
    fixture.detectChanges();

    expect(channelsApiSpy.apiNotificationChannelsIdTestPost).toHaveBeenCalledOnceWith({
      id: 'saved-mail',
    });
    expect(
      fixture.nativeElement.querySelector('[data-testid="notification-test-outcome"]').textContent,
    ).toContain('Test notification sent.');
  });

  it('save() in create mode with Bearer auth and HMAC signing shows the reveal-once dialog with both secrets, without navigating yet', async () => {
    const fixture = await createComponent(null, () => {
      channelsApiSpy.apiNotificationChannelsPost.and.returnValue(
        of({
          channel: { id: 'hook-1', name: 'alert-zone-changes' },
          authCredentials: { BearerToken: 'c29tZS10b2tlbg==' },
          hmacSigningSecret: 'c29tZS1obWFjLXNlY3JldA==',
        }),
      );
    });

    fixture.componentInstance.form.patchValue({
      name: 'alert-zone-changes',
      targetUrl: 'https://example.com/webhooks/ninlil',
      eventTypeNames: ['DnsZoneChanged'],
      authMode: WebhookAuthModeEnum.Bearer,
      bearerToken: 'plaintext-token',
      enableHmacSigning: true,
    });

    await fixture.componentInstance.save();

    expect(channelsApiSpy.apiNotificationChannelsPost).toHaveBeenCalledWith({
      notificationChannelCreateRequest: jasmine.objectContaining({
        name: 'alert-zone-changes',
        authMode: WebhookAuthModeEnum.Bearer,
        authCredentials: { BearerToken: 'plaintext-token' },
        enableHmacSigning: true,
      }),
    });
    expect(fixture.componentInstance.revealDialogVisible()).toBeTrue();
    expect(fixture.componentInstance.revealDialogData()).toEqual(
      jasmine.objectContaining({
        secrets: [
          { label: 'Bearer token', value: 'c29tZS10b2tlbg==' },
          { label: 'HMAC signing secret', value: 'c29tZS1obWFjLXNlY3JldA==' },
        ],
      }),
    );
    expect(navigateSpy).not.toHaveBeenCalled();
  });

  it('onSecretDialogClosed() hides the dialog and navigates to the list, once dismissed', async () => {
    const fixture = await createComponent(null, () => {
      channelsApiSpy.apiNotificationChannelsPost.and.returnValue(
        of({
          channel: { id: 'hook-1', name: 'alert-zone-changes' },
          authCredentials: { BearerToken: 'c29tZS10b2tlbg==' },
        }),
      );
    });
    fixture.componentInstance.form.patchValue({
      name: 'alert-zone-changes',
      targetUrl: 'https://example.com/webhooks/ninlil',
      eventTypeNames: ['DnsZoneChanged'],
      authMode: WebhookAuthModeEnum.Bearer,
      bearerToken: 'plaintext-token',
    });
    await fixture.componentInstance.save();

    fixture.componentInstance.onSecretDialogClosed();

    expect(fixture.componentInstance.revealDialogVisible()).toBeFalse();
    expect(navigateSpy).toHaveBeenCalledWith(['/notification-channels']);
  });

  it('save() in create mode with no secrets to reveal (auth None, signing off) navigates to the list immediately', async () => {
    const fixture = await createComponent(null, () => {
      channelsApiSpy.apiNotificationChannelsPost.and.returnValue(
        of({ channel: { id: 'hook-1', name: 'alert-zone-changes' } }),
      );
    });
    fixture.componentInstance.form.patchValue({
      name: 'alert-zone-changes',
      targetUrl: 'https://example.com/webhooks/ninlil',
      eventTypeNames: ['DnsZoneChanged'],
    });

    await fixture.componentInstance.save();

    expect(fixture.componentInstance.revealDialogVisible()).toBeFalse();
    expect(navigateSpy).toHaveBeenCalledWith(['/notification-channels']);
  });

  it('save() in create mode requires every credential field to be filled in before submitting', async () => {
    const fixture = await createComponent(null);

    fixture.componentInstance.form.patchValue({
      name: 'alert-zone-changes',
      targetUrl: 'https://example.com/webhooks/ninlil',
      eventTypeNames: ['DnsZoneChanged'],
      authMode: WebhookAuthModeEnum.Bearer,
      bearerToken: '',
    });

    await fixture.componentInstance.save();

    expect(channelsApiSpy.apiNotificationChannelsPost).not.toHaveBeenCalled();
    expect(fixture.componentInstance.errorMessage()).toContain('every credential field');
  });

  it('edit mode: loads the existing subscription, disables credential fields, and never re-opens the reveal dialog on save', async () => {
    const fixture = await createComponent('hook-1', () => {
      channelsApiSpy.apiNotificationChannelsIdGet.and.returnValue(
        of({
          id: 'hook-1',
          name: 'alert-zone-changes',
          targetUrl: 'https://example.com/webhooks/ninlil',
          eventTypeNames: ['DnsZoneChanged'],
          authMode: WebhookAuthModeEnum.None,
          hasHmacSigningSecret: true,
          maxDeliveryAttempts: 5,
          isDisabled: false,
        }),
      );
      channelsApiSpy.apiNotificationChannelsIdPatch.and.returnValue(of(undefined));
    });

    expect(fixture.componentInstance.isEditMode).toBeTrue();
    expect(fixture.componentInstance.hasHmacSigningSecret()).toBeTrue();
    expect(fixture.componentInstance.form.controls.authMode.disabled).toBeTrue();

    fixture.componentInstance.form.patchValue({ comments: 'rotated soon' });
    await fixture.componentInstance.save();

    expect(channelsApiSpy.apiNotificationChannelsIdPatch).toHaveBeenCalledWith({
      id: 'hook-1',
      body: jasmine.objectContaining({
        name: 'alert-zone-changes',
        comments: 'rotated soon',
      }),
    });
    const patchBody = channelsApiSpy.apiNotificationChannelsIdPatch.calls.mostRecent().args[0].body;
    expect(patchBody.authMode).toBeUndefined();
    expect(patchBody.authCredentials).toBeUndefined();
    expect(fixture.componentInstance.revealDialogVisible()).toBeFalse();
    expect(navigateSpy).toHaveBeenCalledWith(['/notification-channels']);
  });

  it('edit mode: rotating credentials includes authMode/authCredentials in the same patch', async () => {
    const fixture = await createComponent('hook-1', () => {
      channelsApiSpy.apiNotificationChannelsIdGet.and.returnValue(
        of({
          id: 'hook-1',
          name: 'alert-zone-changes',
          targetUrl: 'https://example.com/webhooks/ninlil',
          eventTypeNames: ['DnsZoneChanged'],
          authMode: WebhookAuthModeEnum.None,
          hasHmacSigningSecret: false,
          maxDeliveryAttempts: 5,
          isDisabled: false,
        }),
      );
      channelsApiSpy.apiNotificationChannelsIdPatch.and.returnValue(of(undefined));
    });

    fixture.componentInstance.startRotatingCredentials();
    fixture.componentInstance.form.patchValue({
      authMode: WebhookAuthModeEnum.Basic,
      username: 'operator',
      password: 'hunter2',
    });

    await fixture.componentInstance.save();

    expect(channelsApiSpy.apiNotificationChannelsIdPatch).toHaveBeenCalledWith({
      id: 'hook-1',
      body: jasmine.objectContaining({
        authMode: WebhookAuthModeEnum.Basic,
        authCredentials: { Username: 'operator', Password: 'hunter2' },
      }),
    });
  });

  it('shows an error message and does not navigate when saving fails', async () => {
    const fixture = await createComponent(null, () => {
      channelsApiSpy.apiNotificationChannelsPost.and.returnValue(
        throwError(
          () =>
            new HttpErrorResponse({
              status: 409,
              error: "A notification channel named 'x' already exists.",
            }),
        ),
      );
    });
    fixture.componentInstance.form.patchValue({
      name: 'alert-zone-changes',
      targetUrl: 'https://example.com/webhooks/ninlil',
      eventTypeNames: ['DnsZoneChanged'],
    });

    await fixture.componentInstance.save();

    expect(fixture.componentInstance.errorMessage()).toBe(
      "A notification channel named 'x' already exists.",
    );
    expect(navigateSpy).not.toHaveBeenCalled();
  });

  it('save() does nothing while the form is invalid', async () => {
    const fixture = await createComponent(null);
    fixture.componentInstance.form.patchValue({ name: '' });

    await fixture.componentInstance.save();

    expect(channelsApiSpy.apiNotificationChannelsPost).not.toHaveBeenCalled();
  });
});
