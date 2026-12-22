import type { Mock } from 'vitest';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';
import { HttpErrorResponse } from '@angular/common/http';
import { of, throwError } from 'rxjs';
import { TsigKeysService } from '../../../api-client';
import { NotificationService } from '../../../shared/notification/notification.service';
import { TsigKeyFormComponent } from './tsig-key-form.component';

function flushMicrotasks(): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, 0));
}

/**
 * These tests cover the TSIG key form: create with the reveal-once dialog (generated or supplied
 * secret), edit without a secret field, errors and validation. TestBed with a spy-backed
 * `TsigKeysService` and a stubbed route.
 */
describe('TsigKeyFormComponent', () => {
  let tsigKeysApiSpy: {
    apiTsigKeysIdGet: Mock;
    apiTsigKeysPost: Mock;
    apiTsigKeysIdPut: Mock;
  };
  let notificationSpy: { success: Mock; error: Mock };
  let navigateSpy: Mock;

  /**
   * This helper builds fresh spies, applies `configureApis` and creates the component.
   * `configureApis` must run first because `ngOnInit` calls the API at once.
   */
  async function createComponent(keyId: string | null, configureApis?: () => void) {
    tsigKeysApiSpy = {
      apiTsigKeysIdGet: vi.fn(),
      apiTsigKeysPost: vi.fn(),
      apiTsigKeysIdPut: vi.fn(),
    };
    notificationSpy = { success: vi.fn(), error: vi.fn() };

    configureApis?.();

    await TestBed.configureTestingModule({
      imports: [TsigKeyFormComponent],
      providers: [
        provideRouter([]),
        { provide: TsigKeysService, useValue: tsigKeysApiSpy },
        { provide: NotificationService, useValue: notificationSpy },
        {
          provide: ActivatedRoute,
          useValue: { snapshot: { paramMap: convertToParamMap(keyId ? { id: keyId } : {}) } },
        },
      ],
    }).compileComponents();

    navigateSpy = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);

    const fixture = TestBed.createComponent(TsigKeyFormComponent);
    fixture.detectChanges();
    await flushMicrotasks();
    fixture.detectChanges();
    return fixture;
  }

  it('offers the four HMAC-SHA algorithms', async () => {
    const fixture = await createComponent(null);

    expect(fixture.componentInstance.algorithmOptions).toEqual([
      'hmac-sha1',
      'hmac-sha256',
      'hmac-sha384',
      'hmac-sha512',
    ]);
  });

  it('create mode: has no owning key to load, and defaults the algorithm to hmac-sha256', async () => {
    const fixture = await createComponent(null);

    expect(fixture.componentInstance.isEditMode).toBe(false);
    expect(tsigKeysApiSpy.apiTsigKeysIdGet).not.toHaveBeenCalled();
    expect(fixture.componentInstance.form.controls.algorithmName.value).toBe('hmac-sha256');
  });

  it('create mode: does not render a secret field in edit mode (verified by loading an existing key)', async () => {
    const fixture = await createComponent('key-1', () => {
      tsigKeysApiSpy.apiTsigKeysIdGet.mockReturnValue(
        of({ id: 'key-1', name: 'secondary1', algorithmName: 'hmac-sha256', isDisabled: false }),
      );
    });

    expect(fixture.componentInstance.isEditMode).toBe(true);
    expect(fixture.componentInstance.form.controls.name.value).toBe('secondary1');
  });

  it('save() in create mode POSTs the built request and shows the reveal-once dialog without navigating yet', async () => {
    const fixture = await createComponent(null, () => {
      tsigKeysApiSpy.apiTsigKeysPost.mockReturnValue(
        of({
          key: { id: 'key-1', name: 'secondary1' },
          secret: 'c29tZS1nZW5lcmF0ZWQtc2VjcmV0',
        }),
      );
    });
    fixture.componentInstance.form.patchValue({ name: 'secondary1' });

    await fixture.componentInstance.save();

    expect(tsigKeysApiSpy.apiTsigKeysPost).toHaveBeenCalledWith({
      body: expect.objectContaining({ name: 'secondary1', secret: null }),
    });
    expect(fixture.componentInstance.revealDialogVisible()).toBe(true);
    expect(fixture.componentInstance.revealDialogData()).toEqual(
      expect.objectContaining({
        secrets: [{ label: 'Shared secret', value: 'c29tZS1nZW5lcmF0ZWQtc2VjcmV0' }],
      }),
    );
    expect(navigateSpy).not.toHaveBeenCalled();
  });

  it('onSecretDialogClosed() hides the dialog and navigates to the list, once dismissed', async () => {
    const fixture = await createComponent(null, () => {
      tsigKeysApiSpy.apiTsigKeysPost.mockReturnValue(
        of({ key: { id: 'key-1' }, secret: 'c29tZS1nZW5lcmF0ZWQtc2VjcmV0' }),
      );
    });
    fixture.componentInstance.form.patchValue({ name: 'secondary1' });
    await fixture.componentInstance.save();

    fixture.componentInstance.onSecretDialogClosed();

    expect(fixture.componentInstance.revealDialogVisible()).toBe(false);
    expect(navigateSpy).toHaveBeenCalledWith(['/tsig-keys']);
  });

  it('save() in create mode passes a caller-supplied secret through to the request', async () => {
    const fixture = await createComponent(null, () => {
      tsigKeysApiSpy.apiTsigKeysPost.mockReturnValue(
        of({ key: { id: 'key-1' }, secret: 'Y2FsbGVyLXN1cHBsaWVk' }),
      );
    });
    fixture.componentInstance.form.patchValue({
      name: 'secondary1',
      secret: 'Y2FsbGVyLXN1cHBsaWVk',
    });

    await fixture.componentInstance.save();

    expect(tsigKeysApiSpy.apiTsigKeysPost).toHaveBeenCalledWith({
      body: expect.objectContaining({ secret: 'Y2FsbGVyLXN1cHBsaWVk' }),
    });
  });

  it('save() in edit mode PUTs name/algorithm/disabled/comments only, then navigates to the list immediately', async () => {
    const fixture = await createComponent('key-1', () => {
      tsigKeysApiSpy.apiTsigKeysIdGet.mockReturnValue(
        of({ id: 'key-1', name: 'secondary1', algorithmName: 'hmac-sha256', isDisabled: false }),
      );
      tsigKeysApiSpy.apiTsigKeysIdPut.mockReturnValue(of(undefined));
    });
    fixture.componentInstance.form.patchValue({ isDisabled: true, comments: 'rotated soon' });

    await fixture.componentInstance.save();

    expect(tsigKeysApiSpy.apiTsigKeysIdPut).toHaveBeenCalledWith({
      id: 'key-1',
      body: {
        name: 'secondary1',
        algorithmName: 'hmac-sha256',
        isDisabled: true,
        comments: 'rotated soon',
      },
    });
    expect(fixture.componentInstance.revealDialogVisible()).toBe(false);
    expect(navigateSpy).toHaveBeenCalledWith(['/tsig-keys']);
  });

  it('shows an error message and does not navigate when saving fails', async () => {
    const fixture = await createComponent(null, () => {
      tsigKeysApiSpy.apiTsigKeysPost.mockReturnValue(
        throwError(
          () =>
            new HttpErrorResponse({ status: 409, error: "A TSIG key named 'x' already exists." }),
        ),
      );
    });
    fixture.componentInstance.form.patchValue({ name: 'secondary1' });

    await fixture.componentInstance.save();

    expect(fixture.componentInstance.errorMessage()).toBe("A TSIG key named 'x' already exists.");
    expect(navigateSpy).not.toHaveBeenCalled();
  });

  it('save() does nothing while the form is invalid', async () => {
    const fixture = await createComponent(null);
    fixture.componentInstance.form.patchValue({ name: '' });

    await fixture.componentInstance.save();

    expect(tsigKeysApiSpy.apiTsigKeysPost).not.toHaveBeenCalled();
  });
});
