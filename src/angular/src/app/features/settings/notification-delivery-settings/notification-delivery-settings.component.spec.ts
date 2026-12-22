import type { Mock } from 'vitest';
import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { of, throwError } from 'rxjs';
import { NotificationDeliverySettingsService } from '../../../api-client';
import { NotificationService } from '../../../shared/notification/notification.service';
import { NotificationDeliverySettingsComponent } from './notification-delivery-settings.component';

/** Lets the settings load settle before assertions run. */
function flushMicrotasks(): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, 0));
}

/**
 * Covers loading and saving on the Notification Delivery page with a stubbed settings API.
 * Verifies that the UI surfaces save notes and errors.
 */
describe('NotificationDeliverySettingsComponent', () => {
  let apiSpy: {
    apiNotificationDeliverySettingsGet: Mock;
    apiNotificationDeliverySettingsPatch: Mock;
  };
  let notificationSpy: { success: Mock; error: Mock };

  /** Starts the page with a stubbed notification settings API. */
  async function createComponent(configureApi?: () => void) {
    apiSpy = {
      apiNotificationDeliverySettingsGet: vi.fn(),
      apiNotificationDeliverySettingsPatch: vi.fn(),
    };
    notificationSpy = { success: vi.fn(), error: vi.fn() };

    apiSpy.apiNotificationDeliverySettingsGet.mockReturnValue(
      of({
        initialRetryDelay: '00:00:01',
        maxRetryDelay: '00:00:30',
        requestTimeout: '00:00:10',
      }),
    );
    configureApi?.();

    await TestBed.configureTestingModule({
      imports: [NotificationDeliverySettingsComponent],
      providers: [
        { provide: NotificationDeliverySettingsService, useValue: apiSpy },
        { provide: NotificationService, useValue: notificationSpy },
      ],
    }).compileComponents();

    const fixture = TestBed.createComponent(NotificationDeliverySettingsComponent);
    fixture.detectChanges();
    await flushMicrotasks();
    fixture.detectChanges();
    return fixture;
  }

  it('loads the current effective settings on init', async () => {
    const fixture = await createComponent();

    expect(apiSpy.apiNotificationDeliverySettingsGet).toHaveBeenCalled();
    expect(fixture.componentInstance.form.controls.requestTimeout.value).toBe('00:00:10');
    expect(fixture.componentInstance.loading()).toBe(false);
  });

  it('save() PATCHes the full form, then surfaces whatever note the backend returns', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiNotificationDeliverySettingsPatch.mockReturnValue(
        of({ note: 'Written to the configuration file. ... not instant.' }),
      );
    });

    fixture.componentInstance.form.patchValue({ requestTimeout: '00:00:20' });
    await fixture.componentInstance.save();

    expect(apiSpy.apiNotificationDeliverySettingsPatch).toHaveBeenCalledWith({
      body: expect.objectContaining({ requestTimeout: '00:00:20' }),
    });
    expect(notificationSpy.success).toHaveBeenCalledWith(expect.stringContaining('not instant'));
  });

  it('shows an error message when saving fails', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiNotificationDeliverySettingsPatch.mockReturnValue(
        throwError(() => new HttpErrorResponse({ status: 400, error: 'bad value' })),
      );
    });

    await fixture.componentInstance.save();

    expect(fixture.componentInstance.errorMessage()).toBe('bad value');
  });
});
