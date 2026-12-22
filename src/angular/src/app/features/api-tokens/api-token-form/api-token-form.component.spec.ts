import type { Mock } from 'vitest';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { HttpErrorResponse } from '@angular/common/http';
import { of, throwError } from 'rxjs';
import { ApiTokensService } from '../../../api-client';
import { NotificationService } from '../../../shared/notification/notification.service';
import { ApiTokenFormComponent } from './api-token-form.component';

/**
 * These tests cover the New API Token form: validation, the request (including the expiry
 * conversion), the reveal-once dialog before navigating, and errors. TestBed with a spy-backed
 * `ApiTokensService` and a spied `Router.navigate`.
 */
describe('ApiTokenFormComponent', () => {
  let apiTokensApiSpy: { apiApiTokensPost: Mock };
  let notificationSpy: { success: Mock; error: Mock };
  let navigateSpy: Mock;

  async function createComponent() {
    apiTokensApiSpy = { apiApiTokensPost: vi.fn() };
    notificationSpy = { success: vi.fn(), error: vi.fn() };

    await TestBed.configureTestingModule({
      imports: [ApiTokenFormComponent],
      providers: [
        provideRouter([]),
        { provide: ApiTokensService, useValue: apiTokensApiSpy },
        { provide: NotificationService, useValue: notificationSpy },
      ],
    }).compileComponents();

    navigateSpy = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);

    const fixture = TestBed.createComponent(ApiTokenFormComponent);
    fixture.detectChanges();
    return fixture;
  }

  it('save() does nothing while the form is invalid', async () => {
    const fixture = await createComponent();
    fixture.componentInstance.form.patchValue({ name: '' });

    await fixture.componentInstance.save();

    expect(apiTokensApiSpy.apiApiTokensPost).not.toHaveBeenCalled();
  });

  it('save() POSTs the request with a null expiry when left blank and shows the reveal-once dialog without navigating yet', async () => {
    const fixture = await createComponent();
    apiTokensApiSpy.apiApiTokensPost.mockReturnValue(
      of({ rawToken: 'raw-token-value', token: { id: 'token-1', name: 'CI pipeline' } }),
    );
    fixture.componentInstance.form.patchValue({ name: 'CI pipeline' });

    await fixture.componentInstance.save();

    expect(apiTokensApiSpy.apiApiTokensPost).toHaveBeenCalledWith({
      body: { name: 'CI pipeline', oneTime: false, expiresAtUtc: null },
    });
    expect(fixture.componentInstance.revealDialogVisible()).toBe(true);
    expect(fixture.componentInstance.revealDialogData()).toEqual(
      expect.objectContaining({
        secrets: [{ label: 'Token', value: 'raw-token-value' }],
      }),
    );
    expect(navigateSpy).not.toHaveBeenCalled();
  });

  it('onSecretDialogClosed() hides the dialog and navigates to the list, once dismissed', async () => {
    const fixture = await createComponent();
    apiTokensApiSpy.apiApiTokensPost.mockReturnValue(
      of({ rawToken: 'raw-token-value', token: { id: 'token-1' } }),
    );
    fixture.componentInstance.form.patchValue({ name: 'CI pipeline' });
    await fixture.componentInstance.save();

    fixture.componentInstance.onSecretDialogClosed();

    expect(fixture.componentInstance.revealDialogVisible()).toBe(false);
    expect(navigateSpy).toHaveBeenCalledWith(['/api-tokens']);
  });

  it('save() converts a supplied local expiry into an ISO string', async () => {
    const fixture = await createComponent();
    apiTokensApiSpy.apiApiTokensPost.mockReturnValue(
      of({ rawToken: 'raw-token-value', token: { id: 'token-1' } }),
    );
    fixture.componentInstance.form.patchValue({
      name: 'CI pipeline',
      oneTime: true,
      expiresAtUtc: '2030-01-01T00:00',
    });

    await fixture.componentInstance.save();

    const request = apiTokensApiSpy.apiApiTokensPost.mock.lastCall![0] as {
      body: { oneTime: boolean; expiresAtUtc: string | null };
    };
    expect(request.body.oneTime).toBe(true);
    expect(request.body.expiresAtUtc).toBe(new Date('2030-01-01T00:00').toISOString());
  });

  it('shows an error message and does not navigate when creation fails', async () => {
    const fixture = await createComponent();
    apiTokensApiSpy.apiApiTokensPost.mockReturnValue(
      throwError(() => new HttpErrorResponse({ status: 500 })),
    );
    fixture.componentInstance.form.patchValue({ name: 'CI pipeline' });

    await fixture.componentInstance.save();

    expect(fixture.componentInstance.errorMessage()).toContain('Could not create this token.');
    expect(navigateSpy).not.toHaveBeenCalled();
  });
});
