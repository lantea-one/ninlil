import type { Mock } from 'vitest';
import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { of, throwError } from 'rxjs';
import { ClientPresenceSettingsService } from '../../../api-client';
import { NotificationService } from '../../../shared/notification/notification.service';
import { ClientPresenceSettingsComponent } from './client-presence-settings.component';

function flushMicrotasks(): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, 0));
}

/**
 * These tests cover the client presence page: loading, saving with the backend note, a malformed
 * duration and a backend rejection. TestBed with a spy-backed settings service and
 * `NotificationService`.
 */
describe('ClientPresenceSettingsComponent', () => {
  let apiSpy: {
    apiClientPresenceSettingsGet: Mock;
    apiClientPresenceSettingsPatch: Mock;
  };
  let notificationSpy: { success: Mock; error: Mock };

  async function createComponent(configureApi?: () => void) {
    apiSpy = { apiClientPresenceSettingsGet: vi.fn(), apiClientPresenceSettingsPatch: vi.fn() };
    notificationSpy = { success: vi.fn(), error: vi.fn() };

    apiSpy.apiClientPresenceSettingsGet.mockReturnValue(
      of({
        onlineWindow: '00:05:00',
        flushInterval: '00:00:30',
        enableNeighborTableSignal: false,
        neighborTablePollInterval: '00:00:15',
      }),
    );
    configureApi?.();

    await TestBed.configureTestingModule({
      imports: [ClientPresenceSettingsComponent],
      providers: [
        { provide: ClientPresenceSettingsService, useValue: apiSpy },
        { provide: NotificationService, useValue: notificationSpy },
      ],
    }).compileComponents();

    const fixture = TestBed.createComponent(ClientPresenceSettingsComponent);
    fixture.detectChanges();
    await flushMicrotasks();
    fixture.detectChanges();
    return fixture;
  }

  it('loads the current effective settings on init', async () => {
    const fixture = await createComponent();
    const form = fixture.componentInstance.form;

    expect(apiSpy.apiClientPresenceSettingsGet).toHaveBeenCalled();
    expect(form.controls.onlineWindow.value).toBe('00:05:00');
    expect(form.controls.enableNeighborTableSignal.value).toBe(false);
    expect(fixture.componentInstance.loading()).toBe(false);
  });

  it('PATCHes every field and shows the backend note on save', async () => {
    const fixture = await createComponent(() =>
      apiSpy.apiClientPresenceSettingsPatch.mockReturnValue(of({ note: 'Applied live.' })),
    );
    fixture.componentInstance.form.controls.onlineWindow.setValue('00:30:00');

    await fixture.componentInstance.save();

    expect(apiSpy.apiClientPresenceSettingsPatch).toHaveBeenCalledWith({
      body: {
        onlineWindow: '00:30:00',
        flushInterval: '00:00:30',
        enableNeighborTableSignal: false,
        neighborTablePollInterval: '00:00:15',
      },
    });
    expect(notificationSpy.success).toHaveBeenCalledWith('Applied live.');
  });

  it('treats a malformed duration as invalid and never PATCHes it', async () => {
    const fixture = await createComponent();
    fixture.componentInstance.form.controls.flushInterval.setValue('thirty seconds');

    await fixture.componentInstance.save();

    expect(fixture.componentInstance.form.invalid).toBe(true);
    expect(apiSpy.apiClientPresenceSettingsPatch).not.toHaveBeenCalled();
  });

  it('surfaces a backend rejection as an error banner', async () => {
    const fixture = await createComponent(() =>
      apiSpy.apiClientPresenceSettingsPatch.mockReturnValue(
        throwError(
          () =>
            new HttpErrorResponse({
              status: 400,
              error: { detail: "'onlineWindow' must be a valid, positive TimeSpan." },
            }),
        ),
      ),
    );

    await fixture.componentInstance.save();
    fixture.detectChanges();

    expect(fixture.componentInstance.errorMessage()).toContain('positive TimeSpan');
    expect(fixture.nativeElement.textContent).toContain('positive TimeSpan');
  });
});
