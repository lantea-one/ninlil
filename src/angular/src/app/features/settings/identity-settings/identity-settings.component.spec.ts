import type { Mock } from 'vitest';
import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import { type IdentitySettingsDetail, IdentitySettingsService } from '../../../api-client';
import { AuthService } from '../../../core/auth/auth.service';
import { NotificationService } from '../../../shared/notification/notification.service';
import { IdentitySettingsComponent } from './identity-settings.component';

function flushMicrotasks(): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, 0));
}

/**
 * These tests cover the Identity page: loading, saving with the backend note and a save error, and the absence of the lockout fields
 * (inputs and PATCH body) with the note that links the admin login rate limit page.
 * TestBed with a spy-backed settings service and `NotificationService`.
 */
describe('IdentitySettingsComponent', () => {
  let apiSpy: {
    apiIdentitySettingsGet: Mock;
    apiIdentitySettingsPatch: Mock;
  };
  let notificationSpy: { success: Mock; error: Mock };

  async function createComponent(configureApi?: () => void, canOpenRateLimitPage = true) {
    apiSpy = { apiIdentitySettingsGet: vi.fn(), apiIdentitySettingsPatch: vi.fn() };
    notificationSpy = { success: vi.fn(), error: vi.fn() };

    apiSpy.apiIdentitySettingsGet.mockReturnValue(
      of({
        requiredLength: 12,
        requiredUniqueChars: 1,
        requireDigit: true,
        requireLowercase: true,
        requireUppercase: true,
        requireNonAlphanumeric: true,
        requireEmailChangeConfirmation: true,
      } satisfies Required<IdentitySettingsDetail>),
    );
    configureApi?.();

    await TestBed.configureTestingModule({
      imports: [IdentitySettingsComponent],
      providers: [
        provideRouter([]),
        {
          provide: AuthService,
          useValue: { hasPermission: () => canOpenRateLimitPage },
        },
        { provide: IdentitySettingsService, useValue: apiSpy },
        { provide: NotificationService, useValue: notificationSpy },
      ],
    }).compileComponents();

    const fixture = TestBed.createComponent(IdentitySettingsComponent);
    fixture.detectChanges();
    await flushMicrotasks();
    fixture.detectChanges();
    return fixture;
  }

  it('loads the current effective settings on init', async () => {
    const fixture = await createComponent();

    expect(apiSpy.apiIdentitySettingsGet).toHaveBeenCalled();
    expect(fixture.componentInstance.form.controls.requiredLength.value).toBe(12);
    expect(fixture.componentInstance.loading()).toBe(false);
  });

  it('save() PATCHes the full form, then surfaces the "next request" note', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiIdentitySettingsPatch.mockReturnValue(
        of({
          note: 'Written to the configuration file. ... takes effect immediately -- no restart required.',
        }),
      );
    });

    fixture.componentInstance.form.patchValue({ requiredLength: 16 });
    await fixture.componentInstance.save();

    expect(apiSpy.apiIdentitySettingsPatch).toHaveBeenCalledWith({
      body: expect.objectContaining({ requiredLength: 16 }),
    });
    expect(notificationSpy.success).toHaveBeenCalledWith(
      expect.stringContaining('no restart required'),
    );
  });

  it('save() leaves the lockout fields out of the PATCH body', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiIdentitySettingsPatch.mockReturnValue(of({ note: 'saved' }));
    });

    await fixture.componentInstance.save();

    const body = apiSpy.apiIdentitySettingsPatch.mock.lastCall![0].body;
    expect(Object.keys(body)).not.toContain('defaultLockoutTimeSpan');
    expect(Object.keys(body)).not.toContain('maxFailedAccessAttempts');
    expect(Object.keys(body)).not.toContain('allowedForNewUsers');
    expect(body).toEqual({
      requiredLength: 12,
      requiredUniqueChars: 1,
      requireDigit: true,
      requireLowercase: true,
      requireUppercase: true,
      requireNonAlphanumeric: true,
      requireEmailChangeConfirmation: true,
    });
  });

  it('shows the require e-mail confirmation switch on, as loaded, and saves a switch-off', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiIdentitySettingsPatch.mockReturnValue(of({ note: 'saved' }));
    });
    const root = fixture.nativeElement as HTMLElement;
    const toggle = root.querySelector<HTMLInputElement>(
      '#identity-require-email-change-confirmation',
    );

    expect(toggle?.checked).toBe(true);

    toggle!.click();
    fixture.detectChanges();
    await fixture.componentInstance.save();

    const body = apiSpy.apiIdentitySettingsPatch.mock.lastCall![0].body;
    expect(body.requireEmailChangeConfirmation).toBe(false);
  });

  it('offers no lockout inputs and links the admin login rate limit page', async () => {
    const fixture = await createComponent();
    const root = fixture.nativeElement as HTMLElement;

    expect(root.querySelector('#identity-lockout-timespan')).toBeNull();
    expect(root.querySelector('#identity-max-failed-attempts')).toBeNull();
    expect(root.querySelector('#identity-allowed-for-new-users')).toBeNull();
    expect(root.textContent).toContain('Sign-in does not lock accounts');
    expect(root.querySelector('a[href="/settings/admin-login-rate-limit"]')).not.toBeNull();
  });

  it('names the admin login rate limit page without a link when the user may not open it', async () => {
    const fixture = await createComponent(undefined, false);
    const root = fixture.nativeElement as HTMLElement;

    expect(root.textContent).toContain('admin login rate limit');
    expect(root.querySelector('a[href="/settings/admin-login-rate-limit"]')).toBeNull();
  });

  it('shows an error message when saving fails', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiIdentitySettingsPatch.mockReturnValue(
        throwError(() => new HttpErrorResponse({ status: 400, error: 'bad value' })),
      );
    });

    await fixture.componentInstance.save();

    expect(fixture.componentInstance.errorMessage()).toBe('bad value');
  });

  it('rejects a minimum length above 128 and a unique count above 64', async () => {
    const fixture = await createComponent();
    const form = fixture.componentInstance.form;

    form.patchValue({ requiredLength: 129 });
    expect(form.controls.requiredLength.valid).toBe(false);
    form.patchValue({ requiredLength: 128, requiredUniqueChars: 65 });
    expect(form.controls.requiredUniqueChars.valid).toBe(false);
    form.patchValue({ requiredLength: 128, requiredUniqueChars: 64 });
    expect(form.valid).toBe(true);
  });

  it('rejects unique characters above the length with the API message', async () => {
    const fixture = await createComponent();
    const form = fixture.componentInstance.form;

    form.patchValue({ requiredLength: 8, requiredUniqueChars: 9 });
    fixture.detectChanges();

    expect(form.invalid).toBe(true);
    expect(form.errors?.['uniqueExceedsLength']).toBe(
      "'requiredUniqueChars' (9) must not exceed 'requiredLength' (8).",
    );
    expect(fixture.nativeElement.textContent).toContain('must not exceed');

    form.patchValue({ requiredUniqueChars: 8 });
    expect(form.valid).toBe(true);
  });

  it('save() sends nothing when unique characters exceed the length', async () => {
    const fixture = await createComponent();

    fixture.componentInstance.form.patchValue({ requiredLength: 8, requiredUniqueChars: 9 });
    await fixture.componentInstance.save();

    expect(apiSpy.apiIdentitySettingsPatch).not.toHaveBeenCalled();
  });
});
