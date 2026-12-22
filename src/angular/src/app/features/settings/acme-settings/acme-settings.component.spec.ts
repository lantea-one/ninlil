import type { Mock } from 'vitest';
import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { of, throwError } from 'rxjs';
import { AcmeSettingsService } from '../../../api-client';
import { AuthService } from '../../../core/auth/auth.service';
import { NotificationService } from '../../../shared/notification/notification.service';
import { AcmeSettingsComponent } from './acme-settings.component';

function flushMicrotasks(): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, 0));
}

/**
 * These tests cover the ACME page: loading settings and the certificate list, saving only the
 * changed fields (textareas split into arrays, the nested CAA object sent whole, Save disabled
 * without a change, the baseline moving after a save), errors, issue/renew now and the date display. TestBed with a spy-backed
 * `AcmeSettingsService` and `NotificationService`.
 */
describe('AcmeSettingsComponent', () => {
  let apiSpy: {
    apiAcmeSettingsGet: Mock;
    apiAcmeSettingsPatch: Mock;
    apiAcmeSettingsCertificatesGet: Mock;
    apiAcmeSettingsCertificatesDomainIssuePost: Mock;
  };
  let notificationSpy: { success: Mock; error: Mock };

  async function createComponent(configureApi?: () => void) {
    apiSpy = {
      apiAcmeSettingsGet: vi.fn(),
      apiAcmeSettingsPatch: vi.fn(),
      apiAcmeSettingsCertificatesGet: vi.fn(),
      apiAcmeSettingsCertificatesDomainIssuePost: vi.fn(),
    };
    notificationSpy = { success: vi.fn(), error: vi.fn() };

    apiSpy.apiAcmeSettingsGet.mockReturnValue(
      of({
        enable: false,
        directoryUri: 'https://acme-v02.api.letsencrypt.org/directory',
        contactEmails: [],
        domains: [],
        renewBeforeExpiration: '30.00:00:00',
        pollInterval: '12:00:00',
        accountStateFilePath: '/data/acme-account.json',
        certificateDirectoryPath: '/data/acme-certificates',
        csrOrganization: 'Ninlil',
        caaAutoManagement: { defaultEnabled: true, defaultIssuerDomain: '' },
      }),
    );
    apiSpy.apiAcmeSettingsCertificatesGet.mockReturnValue(of([]));
    configureApi?.();

    await TestBed.configureTestingModule({
      imports: [AcmeSettingsComponent],
      providers: [
        { provide: AcmeSettingsService, useValue: apiSpy },
        { provide: NotificationService, useValue: notificationSpy },
      ],
    }).compileComponents();

    // An administrator's view: every permission held, so the write-only footer renders.
    vi.spyOn(TestBed.inject(AuthService), 'hasPermission').mockReturnValue(true);
    const fixture = TestBed.createComponent(AcmeSettingsComponent);
    fixture.detectChanges();
    await flushMicrotasks();
    fixture.detectChanges();
    return fixture;
  }

  it('loads the current effective settings and certificate inventory on init', async () => {
    const fixture = await createComponent();

    expect(apiSpy.apiAcmeSettingsGet).toHaveBeenCalled();
    expect(apiSpy.apiAcmeSettingsCertificatesGet).toHaveBeenCalled();
    expect(fixture.componentInstance.form.controls.enable.value).toBe(false);
    expect(fixture.componentInstance.form.controls.csrOrganization.value).toBe('Ninlil');
    expect(fixture.componentInstance.loading()).toBe(false);
    expect(fixture.componentInstance.certificatesLoading()).toBe(false);
  });

  it('save() splits the domains/contact-emails textareas into arrays and PATCHes, then surfaces the note', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiAcmeSettingsPatch.mockReturnValue(
        of({
          note: 'Written to the configuration file. This setting is read live, so it takes effect immediately -- no restart required.',
        }),
      );
    });

    fixture.componentInstance.form.patchValue({
      enable: true,
      domainsText: 'dns.example.com\n\ndns2.example.com\n',
      contactEmailsText: 'admin@example.com',
    });
    await fixture.componentInstance.save();

    expect(apiSpy.apiAcmeSettingsPatch).toHaveBeenCalledWith({
      body: {
        enable: true,
        domains: ['dns.example.com', 'dns2.example.com'],
        contactEmails: ['admin@example.com'],
      },
    });
    expect(notificationSpy.success).toHaveBeenCalledWith(
      expect.stringContaining('takes effect immediately'),
    );
  });

  it('save() sends only the hot-reloaded field that changed, so no restart note is asked for', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiAcmeSettingsPatch.mockReturnValue(
        of({ note: 'takes effect immediately -- no restart required.' }),
      );
    });

    fixture.componentInstance.form.patchValue({ csrOrganization: 'Home lab' });
    await fixture.componentInstance.save();

    expect(apiSpy.apiAcmeSettingsPatch).toHaveBeenCalledExactlyOnceWith({
      body: { csrOrganization: 'Home lab' },
    });
    expect(notificationSpy.success).toHaveBeenCalledWith(
      expect.stringContaining('no restart required'),
    );
  });

  it('save() sends the whole nested CAA object when one of its fields changed', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiAcmeSettingsPatch.mockReturnValue(of({ note: 'ok' }));
    });

    fixture.componentInstance.form.patchValue({ caaDefaultIssuerDomain: 'letsencrypt.org' });
    await fixture.componentInstance.save();

    expect(apiSpy.apiAcmeSettingsPatch).toHaveBeenCalledExactlyOnceWith({
      body: { caaAutoManagement: { defaultEnabled: true, defaultIssuerDomain: 'letsencrypt.org' } },
    });
  });

  it('disables Save with a tooltip while nothing changed and does not send an empty patch', async () => {
    const fixture = await createComponent();
    const button = (fixture.nativeElement as HTMLElement).querySelector(
      'c-card-footer button',
    ) as HTMLButtonElement;

    expect(button.disabled).toBe(true);
    expect(button.getAttribute('title')).toBe('No changes to save');

    await fixture.componentInstance.save();
    expect(apiSpy.apiAcmeSettingsPatch).not.toHaveBeenCalled();

    fixture.componentInstance.form.patchValue({ csrOrganization: 'Home lab' });
    fixture.detectChanges();
    expect(button.disabled).toBe(false);
    expect(button.hasAttribute('title')).toBe(false);
  });

  it('save() moves the baseline, so the next save sends only what changed since', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiAcmeSettingsPatch.mockReturnValue(of({ note: 'ok' }));
    });

    fixture.componentInstance.form.patchValue({ csrOrganization: 'Home lab' });
    await fixture.componentInstance.save();
    expect(fixture.componentInstance.hasChanges()).toBe(false);

    fixture.componentInstance.form.patchValue({ pollInterval: '06:00:00' });
    await fixture.componentInstance.save();

    expect(apiSpy.apiAcmeSettingsPatch.mock.lastCall![0]).toEqual({
      body: { pollInterval: '06:00:00' },
    });
  });

  it('shows an error message when saving fails', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiAcmeSettingsPatch.mockReturnValue(
        throwError(() => new HttpErrorResponse({ status: 400, error: 'bad value' })),
      );
    });

    fixture.componentInstance.form.patchValue({ csrOrganization: 'Home lab' });
    await fixture.componentInstance.save();

    expect(fixture.componentInstance.errorMessage()).toBe('bad value');
    // A failed save keeps the edit pending.
    expect(fixture.componentInstance.hasChanges()).toBe(true);
  });

  it('issueOrRenewNow() drives the manual trigger, refreshes the inventory, and reports a real failure', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiAcmeSettingsCertificatesDomainIssuePost.mockReturnValue(
        of({
          domain: 'dns.example.com',
          hasCertificate: false,
          issuedAtUtc: null,
          expiresAtUtc: null,
          isDueForRenewal: true,
          lastFailureAtUtc: '2026-09-02T00:00:00Z',
          lastFailureMessage: 'Connection refused (127.0.0.1:1)',
        }),
      );
    });

    await fixture.componentInstance.issueOrRenewNow('dns.example.com');

    expect(apiSpy.apiAcmeSettingsCertificatesDomainIssuePost).toHaveBeenCalledWith({
      domain: 'dns.example.com',
    });
    expect(notificationSpy.error).toHaveBeenCalledWith(
      expect.stringContaining('Connection refused'),
    );
    expect(apiSpy.apiAcmeSettingsCertificatesGet).toHaveBeenCalledTimes(2);
    expect(fixture.componentInstance.issuingDomain()).toBeNull();
  });

  it('shows an error message when the certificate inventory fails to load', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiAcmeSettingsCertificatesGet.mockReturnValue(
        throwError(() => new HttpErrorResponse({ status: 500, error: 'boom' })),
      );
    });

    expect(fixture.componentInstance.certificatesErrorMessage()).toBe('boom');
  });
  it('shows certificate dates formatted for reading, and when the last failure happened', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiAcmeSettingsCertificatesGet.mockReturnValue(
        of([
          {
            domain: 'dns.example.com',
            hasCertificate: true,
            issuedAtUtc: '2026-06-01T08:00:00Z',
            expiresAtUtc: '2026-08-30T08:00:00Z',
            isDueForRenewal: true,
            lastFailureAtUtc: '2026-08-01T08:00:00Z',
            lastFailureMessage: 'Rate limited by the CA',
          },
        ]),
      );
    });
    fixture.detectChanges();

    const text = (fixture.nativeElement as HTMLElement).textContent ?? '';
    expect(text).toContain('Rate limited by the CA');
    expect(fixture.nativeElement.querySelector('.failure-time')).not.toBeNull();
    expect(text).not.toContain('2026-06-01T08:00:00Z');
    expect(text).not.toContain('2026-08-30T08:00:00Z');
  });
});
