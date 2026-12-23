import type { Mock } from 'vitest';
import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { of, throwError } from 'rxjs';
import { TransportSettingsService } from '../../../api-client';
import { AuthService } from '../../../core/auth/auth.service';
import { NotificationService } from '../../../shared/notification/notification.service';
import { TransportSettingsComponent } from './transport-settings.component';

/** Wait for the transport GET calls to populate the cards. */
function flushMicrotasks(): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, 0));
}

/**
 * These tests cover the Transports page: loading every card, each card's PATCH and note, the
 * certificate fields and PFX password, listen addresses and errors. TestBed with a spy-backed
 * `TransportSettingsService` and `NotificationService`.
 */
describe('TransportSettingsComponent', () => {
  let apiSpy: {
    apiTransportSettingsPlainGet: Mock;
    apiTransportSettingsPlainPatch: Mock;
    apiTransportSettingsDnsOverTlsGet: Mock;
    apiTransportSettingsDnsOverTlsPatch: Mock;
    apiTransportSettingsDnsOverHttpsGet: Mock;
    apiTransportSettingsDnsOverHttpsPatch: Mock;
    apiTransportSettingsDnsOverQuicGet: Mock;
    apiTransportSettingsDnsOverQuicPatch: Mock;
    apiTransportSettingsDnscryptGet: Mock;
    apiTransportSettingsDnscryptPatch: Mock;
  };
  let notificationSpy: { success: Mock; error: Mock };

  /** Prepare an administrator view with optional transport responses. */
  async function createComponent(configureApi?: () => void) {
    apiSpy = {
      apiTransportSettingsPlainGet: vi.fn(),
      apiTransportSettingsPlainPatch: vi.fn(),
      apiTransportSettingsDnsOverTlsGet: vi.fn(),
      apiTransportSettingsDnsOverTlsPatch: vi.fn(),
      apiTransportSettingsDnsOverHttpsGet: vi.fn(),
      apiTransportSettingsDnsOverHttpsPatch: vi.fn(),
      apiTransportSettingsDnsOverQuicGet: vi.fn(),
      apiTransportSettingsDnsOverQuicPatch: vi.fn(),
      apiTransportSettingsDnscryptGet: vi.fn(),
      apiTransportSettingsDnscryptPatch: vi.fn(),
    };
    notificationSpy = { success: vi.fn(), error: vi.fn() };

    apiSpy.apiTransportSettingsPlainGet.mockReturnValue(
      of({
        port: 53,
        listenAddresses: ['127.0.0.1', '::1'],
        tcpIdleTimeout: '00:00:30',
        maxConcurrentTcpConnections: 512,
      }),
    );
    apiSpy.apiTransportSettingsDnsOverTlsGet.mockReturnValue(
      of({
        enable: false,
        port: 853,
        idleTimeout: '00:00:30',
        maxConcurrentConnections: 512,
        certificate: {
          pfxPath: '',
          pfxPasswordConfigured: false,
          selfSignedSubjectAlternativeNames: ['localhost'],
          certificateReloadPollInterval: '00:05:00',
          allowedProtocols: [],
        },
      }),
    );
    apiSpy.apiTransportSettingsDnsOverHttpsGet.mockReturnValue(
      of({ enable: false, path: '/dns-query', maxMessageSizeBytes: 65535 }),
    );
    apiSpy.apiTransportSettingsDnsOverQuicGet.mockReturnValue(
      of({
        enable: false,
        port: 853,
        idleTimeout: '00:00:30',
        maxConcurrentBidirectionalStreams: 100,
        maxConcurrentConnections: 512,
        certificate: {
          pfxPath: '',
          pfxPasswordConfigured: false,
          selfSignedSubjectAlternativeNames: ['localhost'],
          certificateReloadPollInterval: '00:05:00',
          allowedProtocols: [],
        },
      }),
    );
    apiSpy.apiTransportSettingsDnscryptGet.mockReturnValue(
      of({
        enable: false,
        port: 5443,
        providerName: '',
        tcpIdleTimeout: '00:00:30',
        maxConcurrentTcpConnections: 512,
        enabledEsVersions: ['XChaCha20Poly1305', 'XSalsa20Poly1305'],
        certificateRotationInterval: '1.00:00:00',
        certificateValidityDuration: '2.00:00:00',
        certificateClockSkewTolerance: '00:05:00',
      }),
    );
    configureApi?.();

    await TestBed.configureTestingModule({
      imports: [TransportSettingsComponent],
      providers: [
        { provide: TransportSettingsService, useValue: apiSpy },
        { provide: NotificationService, useValue: notificationSpy },
      ],
    }).compileComponents();

    // The write footer sits behind `*appIfPermission`, so the specs that read the Save button need
    // the permission granted before the first render.
    vi.spyOn(TestBed.inject(AuthService), 'hasPermission').mockReturnValue(true);

    const fixture = TestBed.createComponent(TransportSettingsComponent);
    fixture.detectChanges();
    await flushMicrotasks();
    fixture.detectChanges();
    return fixture;
  }

  it('loads every transport on init', async () => {
    const fixture = await createComponent();

    expect(apiSpy.apiTransportSettingsPlainGet).toHaveBeenCalled();
    expect(apiSpy.apiTransportSettingsDnsOverTlsGet).toHaveBeenCalled();
    expect(apiSpy.apiTransportSettingsDnsOverHttpsGet).toHaveBeenCalled();
    expect(apiSpy.apiTransportSettingsDnsOverQuicGet).toHaveBeenCalled();
    expect(apiSpy.apiTransportSettingsDnscryptGet).toHaveBeenCalled();
    expect(fixture.componentInstance.plainForm.controls.port.value).toBe(53);
    expect(fixture.componentInstance.dnsOverTlsForm.controls.enable.value).toBe(false);
    expect(fixture.componentInstance.loading()).toBe(false);
  });

  it('savePlain() PATCHes the restart-required fields, then surfaces the note', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiTransportSettingsPlainPatch.mockReturnValue(
        of({
          note: 'Written to the configuration file. This setting is read once, at startup, so a restart is required before this change takes effect.',
        }),
      );
    });

    fixture.componentInstance.plainForm.patchValue({ maxConcurrentTcpConnections: 256 });
    await fixture.componentInstance.savePlain();

    expect(apiSpy.apiTransportSettingsPlainPatch).toHaveBeenCalledWith({
      body: expect.objectContaining({ port: 53, maxConcurrentTcpConnections: 256 }),
    });
    expect(notificationSpy.success).toHaveBeenCalledWith(
      expect.stringContaining('restart is required'),
    );
  });

  it('starts with ClientID labels off and saves each base name on its own card', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiTransportSettingsDnsOverTlsPatch.mockReturnValue(of({ note: 'saved' }));
      apiSpy.apiTransportSettingsDnsOverQuicPatch.mockReturnValue(of({ note: 'saved' }));
    });
    const page: HTMLElement = fixture.nativeElement;
    const tls = page.querySelector<HTMLInputElement>('#dot-client-id-base-name')!;
    const quic = page.querySelector<HTMLInputElement>('#doq-client-id-base-name')!;
    expect(tls?.value).toBe('');
    expect(quic?.value).toBe('');
    tls.value = '  Dot.Example  ';
    tls.dispatchEvent(new Event('input', { bubbles: true }));
    quic.value = 'doq-1.example.';
    quic.dispatchEvent(new Event('input', { bubbles: true }));

    await fixture.componentInstance.saveDnsOverTls();
    expect(apiSpy.apiTransportSettingsDnsOverTlsPatch).toHaveBeenCalledExactlyOnceWith({
      body: { clientIdBaseName: 'Dot.Example' },
    });
    expect(fixture.componentInstance.dnsOverTlsHasChanges()).toBe(false);
    expect(fixture.componentInstance.dnsOverQuicHasChanges()).toBe(true);

    await fixture.componentInstance.saveDnsOverQuic();
    expect(apiSpy.apiTransportSettingsDnsOverQuicPatch).toHaveBeenCalledExactlyOnceWith({
      body: { clientIdBaseName: 'doq-1.example.' },
    });
    expect(fixture.componentInstance.dnsOverQuicHasChanges()).toBe(false);
  });

  it('loads existing ClientID base names and sends an empty value to disable them', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiTransportSettingsDnsOverTlsGet.mockReturnValue(
        of({ clientIdBaseName: 'tls.example' }),
      );
      apiSpy.apiTransportSettingsDnsOverQuicGet.mockReturnValue(
        of({ clientIdBaseName: 'quic.example' }),
      );
      apiSpy.apiTransportSettingsDnsOverTlsPatch.mockReturnValue(of({ note: 'saved' }));
      apiSpy.apiTransportSettingsDnsOverQuicPatch.mockReturnValue(of({ note: 'saved' }));
    });
    const page: HTMLElement = fixture.nativeElement;
    for (const [id, name] of [
      ['dot', 'tls.example'],
      ['doq', 'quic.example'],
    ]) {
      const input = page.querySelector<HTMLInputElement>('#' + id + '-client-id-base-name')!;
      expect(input?.value).toBe(name);
      input.value = '';
      input.dispatchEvent(new Event('input', { bubbles: true }));
    }

    await fixture.componentInstance.saveDnsOverTls();
    await fixture.componentInstance.saveDnsOverQuic();
    const patch = { body: { clientIdBaseName: '' } };
    expect(apiSpy.apiTransportSettingsDnsOverTlsPatch).toHaveBeenCalledExactlyOnceWith(patch);
    expect(apiSpy.apiTransportSettingsDnsOverQuicPatch).toHaveBeenCalledExactlyOnceWith(patch);
  });

  it('blocks invalid ClientID base names on both cards', async () => {
    const fixture = await createComponent();
    const page: HTMLElement = fixture.nativeElement;
    for (const id of ['dot', 'doq']) {
      const input = page.querySelector<HTMLInputElement>('#' + id + '-client-id-base-name')!;
      expect(input?.labels?.length).toBe(1);
      const longest = ['a'.repeat(63), 'a'.repeat(63), 'a'.repeat(63), 'a'.repeat(59)].join('.');
      input.value = longest + '.';
      input.dispatchEvent(new Event('input', { bubbles: true }));
      fixture.detectChanges();
      expect(input.getAttribute('aria-invalid')).toBe('false');

      for (const name of [
        '*.example',
        '192.0.2.1',
        '127.1.',
        '0x7f000001',
        '::1',
        'é.example',
        'a..b',
        '-a.b',
        'a.b-',
        'a.b..',
        'a'.repeat(64),
        longest + 'z',
      ]) {
        input.value = name;
        input.dispatchEvent(new Event('input', { bubbles: true }));
        fixture.detectChanges();
        expect(input.getAttribute('aria-invalid'), name).toBe('true');
      }
    }

    await fixture.componentInstance.saveDnsOverTls();
    await fixture.componentInstance.saveDnsOverQuic();
    expect(apiSpy.apiTransportSettingsDnsOverTlsPatch).not.toHaveBeenCalled();
    expect(apiSpy.apiTransportSettingsDnsOverQuicPatch).not.toHaveBeenCalled();
  });

  it('saveDnsOverTls() PATCHes only enable when it alone changed, and shows the hot note', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiTransportSettingsDnsOverTlsPatch.mockReturnValue(
        of({
          note: "Written to the configuration file, and the underlying transport listener was started or stopped to match -- this transport's enabled/disabled state took effect immediately, no restart required.",
        }),
      );
    });

    fixture.componentInstance.dnsOverTlsForm.patchValue({ enable: true });
    await fixture.componentInstance.saveDnsOverTls();

    // The controller names a restart whenever a restart-requiring field is present, so the
    // untouched port, limits and certificate must stay out of the body.
    expect(apiSpy.apiTransportSettingsDnsOverTlsPatch).toHaveBeenCalledWith({
      body: { enable: true },
    });
    expect(notificationSpy.success).toHaveBeenCalledWith(
      expect.stringContaining('took effect immediately'),
    );
  });

  it('saveDnsOverTls() sends the whole certificate when one certificate field changed, without a blank pfxPassword', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiTransportSettingsDnsOverTlsPatch.mockReturnValue(of({ note: 'ok' }));
    });

    fixture.componentInstance.dnsOverTlsForm.patchValue({
      allowedProtocolTls12: true,
      allowedProtocolTls13: true,
    });
    await fixture.componentInstance.saveDnsOverTls();

    expect(apiSpy.apiTransportSettingsDnsOverTlsPatch).toHaveBeenCalledWith({
      body: {
        certificate: {
          pfxPath: '',
          selfSignedSubjectAlternativeNames: ['localhost'],
          certificateReloadPollInterval: '00:05:00',
          allowedProtocols: ['Tls12', 'Tls13'],
        },
      },
    });

    // The blank pfxPassword is left out of the certificate, not sent as an empty string that
    // would clear the stored password.
    const body = apiSpy.apiTransportSettingsDnsOverTlsPatch.mock.lastCall![0].body;
    expect('pfxPassword' in body.certificate).toBe(false);
  });

  it('saveDnsOverTls() includes pfxPassword when the operator actually typed one', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiTransportSettingsDnsOverTlsPatch.mockReturnValue(of({ note: 'ok' }));
    });

    fixture.componentInstance.dnsOverTlsForm.patchValue({ pfxPassword: 'a-real-password' });
    await fixture.componentInstance.saveDnsOverTls();

    const body = apiSpy.apiTransportSettingsDnsOverTlsPatch.mock.lastCall![0].body;
    expect(Object.keys(body)).toEqual(['certificate']);
    expect(body.certificate.pfxPassword).toBe('a-real-password');
  });

  it('saveDnsOverTls() clears the typed password and moves the baseline, so it is not sent again', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiTransportSettingsDnsOverTlsPatch.mockReturnValue(of({ note: 'ok' }));
    });
    const component = fixture.componentInstance;

    component.dnsOverTlsForm.patchValue({ pfxPassword: 'a-real-password' });
    expect(component.hasUnsavedSettings()).toBe(true);
    await component.saveDnsOverTls();

    expect(component.dnsOverTlsForm.controls.pfxPassword.value).toBe('');
    expect(component.dnsOverTlsHasChanges()).toBe(false);
    expect(component.hasUnsavedSettings()).toBe(false);

    component.dnsOverTlsForm.patchValue({ port: 8853 });
    await component.saveDnsOverTls();

    expect(apiSpy.apiTransportSettingsDnsOverTlsPatch.mock.lastCall![0]).toEqual({
      body: { port: 8853 },
    });
  });

  it('saveDnsOverHttps() PATCHes only the edited field', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiTransportSettingsDnsOverHttpsPatch.mockReturnValue(of({ note: 'ok' }));
    });

    fixture.componentInstance.dnsOverHttpsForm.patchValue({ path: '/doh' });
    await fixture.componentInstance.saveDnsOverHttps();

    expect(apiSpy.apiTransportSettingsDnsOverHttpsPatch).toHaveBeenCalledWith({
      body: { path: '/doh' },
    });
    expect(fixture.componentInstance.dnsOverHttpsHasChanges()).toBe(false);
  });

  it('saveDnsOverQuic() loads the connection limit and sends only an edited value, and rejects 0', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiTransportSettingsDnsOverQuicPatch.mockReturnValue(of({ note: 'ok' }));
    });

    expect(fixture.componentInstance.dnsOverQuicForm.controls.maxConcurrentConnections.value).toBe(
      512,
    );

    fixture.componentInstance.dnsOverQuicForm.patchValue({ maxConcurrentConnections: 0 });
    expect(fixture.componentInstance.dnsOverQuicForm.invalid).toBe(true);

    fixture.componentInstance.dnsOverQuicForm.patchValue({ maxConcurrentConnections: 64 });
    await fixture.componentInstance.saveDnsOverQuic();

    expect(apiSpy.apiTransportSettingsDnsOverQuicPatch).toHaveBeenCalledWith({
      body: { maxConcurrentConnections: 64 },
    });
  });

  it('saveDnsOverQuic() sends enable alone so the note is the hot one', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiTransportSettingsDnsOverQuicPatch.mockReturnValue(of({ note: 'ok' }));
    });

    fixture.componentInstance.dnsOverQuicForm.patchValue({ enable: true });
    await fixture.componentInstance.saveDnsOverQuic();

    expect(apiSpy.apiTransportSettingsDnsOverQuicPatch).toHaveBeenCalledWith({
      body: { enable: true },
    });
  });

  it('saveDnsCrypt() sends the whole cipher list when one checkbox changed', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiTransportSettingsDnscryptPatch.mockReturnValue(of({ note: 'ok' }));
    });

    fixture.componentInstance.dnsCryptForm.patchValue({ esVersionXSalsa20Poly1305: false });
    await fixture.componentInstance.saveDnsCrypt();

    // A merge patch replaces an array as one value (RFC 7396 section 2).
    expect(apiSpy.apiTransportSettingsDnscryptPatch).toHaveBeenCalledWith({
      body: { enabledEsVersions: ['XChaCha20Poly1305'] },
    });
  });

  it('saveDnsCrypt() sends a scalar edit alone', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiTransportSettingsDnscryptPatch.mockReturnValue(of({ note: 'ok' }));
    });

    fixture.componentInstance.dnsCryptForm.patchValue({ providerName: '2.dnscrypt-cert.example' });
    await fixture.componentInstance.saveDnsCrypt();

    expect(apiSpy.apiTransportSettingsDnscryptPatch).toHaveBeenCalledWith({
      body: { providerName: '2.dnscrypt-cert.example' },
    });
  });

  it('the four changed-only cards do nothing and disable Save while nothing changed', async () => {
    const fixture = await createComponent();
    const component = fixture.componentInstance;
    const saveButton = (id: string): HTMLButtonElement =>
      (fixture.nativeElement as HTMLElement)
        .querySelector(`#${id}`)!
        .closest('c-card')!
        .querySelector('c-card-footer button')!;

    await component.saveDnsOverTls();
    await component.saveDnsOverHttps();
    await component.saveDnsOverQuic();
    await component.saveDnsCrypt();

    expect(apiSpy.apiTransportSettingsDnsOverTlsPatch).not.toHaveBeenCalled();
    expect(apiSpy.apiTransportSettingsDnsOverHttpsPatch).not.toHaveBeenCalled();
    expect(apiSpy.apiTransportSettingsDnsOverQuicPatch).not.toHaveBeenCalled();
    expect(apiSpy.apiTransportSettingsDnscryptPatch).not.toHaveBeenCalled();

    for (const id of ['dot-port', 'doh-path', 'doq-port', 'dnscrypt-port']) {
      const button = saveButton(id);
      expect(button.disabled, id).toBe(true);
      expect(button.title, id).toBe('No changes to save');
    }

    component.dnsCryptForm.patchValue({ port: 5444 });
    fixture.detectChanges();
    expect(saveButton('dnscrypt-port').disabled).toBe(false);
    expect(saveButton('doh-path').disabled).toBe(true);
  });

  it('shows an error message when loading fails', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiTransportSettingsPlainGet.mockReturnValue(
        throwError(() => new HttpErrorResponse({ status: 500, error: 'boom' })),
      );
    });

    expect(fixture.componentInstance.loadErrorMessage()).toBe('boom');
  });

  it('shows a per-card error message when saving DNSCrypt fails', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiTransportSettingsDnscryptPatch.mockReturnValue(
        throwError(() => new HttpErrorResponse({ status: 400, error: 'bad provider name' })),
      );
    });

    fixture.componentInstance.dnsCryptForm.patchValue({ providerName: 'bad' });
    await fixture.componentInstance.saveDnsCrypt();

    expect(fixture.componentInstance.dnsCryptErrorMessage()).toBe('bad provider name');
  });
  it("loads each transport's listen addresses one per line, and sends them back as an array", async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiTransportSettingsPlainPatch.mockReturnValue(of({ note: 'Saved.' }));
    });
    const component = fixture.componentInstance;

    expect(component.plainForm.controls.listenAddresses.value).toBe('127.0.0.1\n::1');

    component.plainForm.patchValue({ listenAddresses: '192.168.1.1, ::1\n\n' });
    await component.savePlain();

    expect(apiSpy.apiTransportSettingsPlainPatch).toHaveBeenCalledWith({
      body: expect.objectContaining({ listenAddresses: ['192.168.1.1', '::1'] }),
    });
  });

  it('sends an empty list, meaning every address, when the field is cleared', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiTransportSettingsDnsOverTlsGet.mockReturnValue(
        of({ enable: false, port: 853, listenAddresses: ['192.0.2.1'] }),
      );
      apiSpy.apiTransportSettingsDnsOverTlsPatch.mockReturnValue(of({ note: 'Saved.' }));
    });

    fixture.componentInstance.dnsOverTlsForm.patchValue({ listenAddresses: '   ' });
    await fixture.componentInstance.saveDnsOverTls();

    expect(apiSpy.apiTransportSettingsDnsOverTlsPatch).toHaveBeenCalledWith({
      body: { listenAddresses: [] },
    });
  });
});
