import type { Mock } from 'vitest';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { AuthService } from '../../../core/auth/auth.service';
import { SetNewPasswordComponent } from './set-new-password.component';

/**
 * These tests cover the set-new-password page: links missing `userId` or `token`, validation,
 * a successful reset and backend errors. TestBed with a spy `AuthService` and a stubbed route.
 */
describe('SetNewPasswordComponent', () => {
  let fixture: ComponentFixture<SetNewPasswordComponent>;
  let authServiceSpy: { resetPassword: Mock };

  async function createWith(queryParams: Record<string, string>): Promise<void> {
    authServiceSpy = { resetPassword: vi.fn() };

    await TestBed.configureTestingModule({
      imports: [SetNewPasswordComponent],
      providers: [
        provideRouter([]),
        { provide: AuthService, useValue: authServiceSpy },
        {
          provide: ActivatedRoute,
          useValue: { snapshot: { queryParamMap: convertToParamMap(queryParams) } },
        },
      ],
    }).compileComponents();

    fixture = TestBed.createComponent(SetNewPasswordComponent);
    fixture.detectChanges();
  }

  it('reports a valid link, and shows the form, when both userId and token are present', async () => {
    await createWith({ userId: '11111111-1111-1111-1111-111111111111', token: 'abc123' });

    expect(fixture.componentInstance.hasValidLink).toBe(true);
  });

  it('reports an invalid link when userId is missing', async () => {
    await createWith({ token: 'abc123' });

    expect(fixture.componentInstance.hasValidLink).toBe(false);
  });

  it('reports an invalid link when token is missing', async () => {
    await createWith({ userId: '11111111-1111-1111-1111-111111111111' });

    expect(fixture.componentInstance.hasValidLink).toBe(false);
  });

  it('reports an invalid link when neither query param is present', async () => {
    await createWith({});

    expect(fixture.componentInstance.hasValidLink).toBe(false);
  });

  it('submit() resets the password with the link-supplied userId/token and marks the flow completed', async () => {
    await createWith({ userId: '11111111-1111-1111-1111-111111111111', token: 'abc123' });
    authServiceSpy.resetPassword.mockReturnValue(Promise.resolve());
    fixture.componentInstance.form.setValue({
      newPassword: 'Brand-New-Password-5678!',
      confirmNewPassword: 'Brand-New-Password-5678!',
    });

    await fixture.componentInstance.submit();

    expect(authServiceSpy.resetPassword).toHaveBeenCalledWith(
      '11111111-1111-1111-1111-111111111111',
      'abc123',
      'Brand-New-Password-5678!',
    );
    expect(fixture.componentInstance.completed()).toBe(true);
  });

  it('submit() shows an error message on failure -- e.g. an expired/invalid token', async () => {
    await createWith({ userId: '11111111-1111-1111-1111-111111111111', token: 'abc123' });
    authServiceSpy.resetPassword.mockReturnValue(Promise.reject(new Error('rejected')));
    fixture.componentInstance.form.setValue({
      newPassword: 'Brand-New-Password-5678!',
      confirmNewPassword: 'Brand-New-Password-5678!',
    });

    await fixture.componentInstance.submit();

    expect(fixture.componentInstance.errorMessage()).toBe(
      'This password reset link is no longer valid. Request a new one.',
    );
    expect(fixture.componentInstance.completed()).toBe(false);
    expect(fixture.componentInstance.submitting()).toBe(false);
  });

  it('submit() does nothing while the new password and confirmation do not match', async () => {
    await createWith({ userId: '11111111-1111-1111-1111-111111111111', token: 'abc123' });
    fixture.componentInstance.form.setValue({
      newPassword: 'Brand-New-Password-5678!',
      confirmNewPassword: 'Something-Else-9999!',
    });

    expect(fixture.componentInstance.form.invalid).toBe(true);

    await fixture.componentInstance.submit();

    expect(authServiceSpy.resetPassword).not.toHaveBeenCalled();
  });

  it('submit() does nothing when the link is missing userId/token, even if the form is somehow valid', async () => {
    await createWith({});
    fixture.componentInstance.form.setValue({
      newPassword: 'Brand-New-Password-5678!',
      confirmNewPassword: 'Brand-New-Password-5678!',
    });

    await fixture.componentInstance.submit();

    expect(authServiceSpy.resetPassword).not.toHaveBeenCalled();
  });
});
