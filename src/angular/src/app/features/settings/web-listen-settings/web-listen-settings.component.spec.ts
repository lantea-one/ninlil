import type { Mock } from 'vitest';
import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { of, throwError } from 'rxjs';
import { WebListenSettingsService } from '../../../api-client';
import { AuthService } from '../../../core/auth/auth.service';
import { NotificationService } from '../../../shared/notification/notification.service';
import { WebListenSettingsComponent } from './web-listen-settings.component';

/** Waits for the service promise and the resulting settings form update. */
function flushMicrotasks(): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, 0));
}

/**
 * These tests cover the Web Listener page: loading, the confirmation before saving, the PATCH with
 * and without a PFX password, and a save error. TestBed with a spy-backed settings service and
 * `NotificationService`.
 */
describe('WebListenSettingsComponent', () => {
  let apiSpy: {
    apiWebListenSettingsGet: Mock;
    apiWebListenSettingsPatch: Mock;
  };
  let notificationSpy: { success: Mock; error: Mock };

  /** Sets up the form with isolated API responses and an explicit write permission. */
  async function createComponent(configureApi?: () => void, canWrite = true) {
    apiSpy = { apiWebListenSettingsGet: vi.fn(), apiWebListenSettingsPatch: vi.fn() };
    notificationSpy = { success: vi.fn(), error: vi.fn() };

    apiSpy.apiWebListenSettingsGet.mockReturnValue(
      of({
        httpPort: 80,
        httpsPort: 443,
        listenAddresses: ['192.168.1.10'],
        certificate: {
          pfxPath: '',
          pfxPasswordConfigured: false,
          selfSignedSubjectAlternativeNames: ['localhost'],
          certificateReloadPollInterval: '00:05:00',
          allowedProtocols: [],
        },
      }),
    );
    configureApi?.();

    await TestBed.configureTestingModule({
      imports: [WebListenSettingsComponent],
      providers: [
        { provide: WebListenSettingsService, useValue: apiSpy },
        { provide: NotificationService, useValue: notificationSpy },
        {
          provide: AuthService,
          useValue: {
            hasPermission: (permission: string) =>
              permission === 'weblistensettings:read' ||
              (permission === 'weblistensettings:write' && canWrite),
          },
        },
      ],
    }).compileComponents();

    const fixture = TestBed.createComponent(WebListenSettingsComponent);
    fixture.detectChanges();
    await flushMicrotasks();
    fixture.detectChanges();
    return fixture;
  }

  it('loads the current effective settings on init', async () => {
    const fixture = await createComponent();

    expect(apiSpy.apiWebListenSettingsGet).toHaveBeenCalled();
    expect(fixture.componentInstance.form.controls.httpPort.value).toBe(80);
    expect(fixture.componentInstance.form.controls.selfSignedSubjectAlternativeNames.value).toBe(
      'localhost',
    );
    expect(fixture.componentInstance.loading()).toBe(false);
  });

  it('shows HTTP/3 off when the API omits the setting', async () => {
    const fixture = await createComponent();

    const toggle = (fixture.nativeElement as HTMLElement).querySelector<HTMLInputElement>(
      '#weblisten-http3',
    );
    expect(toggle).not.toBeNull();
    expect(toggle?.checked).toBe(false);
  });

  it('preserves the current HTTP/3 setting and saves the switch change after confirmation', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiWebListenSettingsGet.mockReturnValue(of({ enableHttp3: true }));
      apiSpy.apiWebListenSettingsPatch.mockReturnValue(of({ note: 'Restart required.' }));
    });

    const toggle = (fixture.nativeElement as HTMLElement).querySelector<HTMLInputElement>(
      '#weblisten-http3',
    );
    expect(toggle?.checked).toBe(true);
    toggle?.click();
    const savePromise = fixture.componentInstance.save();

    expect(fixture.componentInstance.confirmDialogVisible()).toBe(true);
    expect(apiSpy.apiWebListenSettingsPatch).not.toHaveBeenCalled();

    fixture.componentInstance.onConfirmDialogResolved(true);
    await savePromise;

    expect(apiSpy.apiWebListenSettingsPatch).toHaveBeenCalledWith({
      body: expect.objectContaining({ enableHttp3: false }),
    });
  });

  it('shows the HTTP/3 configuration without an editable switch to read-only operators', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiWebListenSettingsGet.mockReturnValue(of({ enableHttp3: true }));
    }, false);

    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('#weblisten-http3')).toBeNull();
    expect(element.textContent).toContain('HTTP/3 is configured');
  });

  it('save() shows the confirmation dialog and does nothing when dismissed', async () => {
    const fixture = await createComponent();

    const savePromise = fixture.componentInstance.save();
    expect(fixture.componentInstance.confirmDialogVisible()).toBe(true);

    fixture.componentInstance.onConfirmDialogResolved(false);
    await savePromise;

    expect(fixture.componentInstance.confirmDialogVisible()).toBe(false);
    expect(apiSpy.apiWebListenSettingsPatch).not.toHaveBeenCalled();
  });

  it('save() PATCHes the form and surfaces the restart-required note once confirmed', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiWebListenSettingsPatch.mockReturnValue(
        of({
          note: 'Written to the configuration file. ... a full process restart is required before this change takes effect.',
        }),
      );
    });

    expect(fixture.componentInstance.form.controls.listenAddresses.value).toBe('192.168.1.10');
    fixture.componentInstance.form.patchValue({
      httpPort: 8080,
      allowedProtocolTls12: true,
      listenAddresses: '192.168.1.10\n127.0.0.1',
    });
    const savePromise = fixture.componentInstance.save();
    fixture.componentInstance.onConfirmDialogResolved(true);
    await savePromise;

    expect(apiSpy.apiWebListenSettingsPatch).toHaveBeenCalledWith({
      body: expect.objectContaining({
        httpPort: 8080,
        listenAddresses: ['192.168.1.10', '127.0.0.1'],
        certificate: expect.objectContaining({
          allowedProtocols: ['Tls12'],
        }),
      }),
    });
    expect(notificationSpy.success).toHaveBeenCalledWith(
      expect.stringContaining('restart is required'),
    );
  });

  it('omits pfxPassword from the PATCH body when left blank', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiWebListenSettingsPatch.mockReturnValue(of({ note: 'ok' }));
    });

    const savePromise = fixture.componentInstance.save();
    fixture.componentInstance.onConfirmDialogResolved(true);
    await savePromise;

    const body = apiSpy.apiWebListenSettingsPatch.mock.lastCall![0].body;
    expect(body.certificate.pfxPassword).toBeUndefined();
  });

  it('shows an error message when saving fails', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiWebListenSettingsPatch.mockReturnValue(
        throwError(() => new HttpErrorResponse({ status: 400, error: 'bad value' })),
      );
    });

    const savePromise = fixture.componentInstance.save();
    fixture.componentInstance.onConfirmDialogResolved(true);
    await savePromise;

    expect(fixture.componentInstance.errorMessage()).toBe('bad value');
  });
});
