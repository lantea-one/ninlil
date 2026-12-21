import { TestBed } from '@angular/core/testing';
import { of } from 'rxjs';
import { DhcpSettingsService } from '../../../api-client';
import { AuthService } from '../../../core/auth/auth.service';
import { NotificationService } from '../../../shared/notification/notification.service';
import { DhcpSettingsComponent } from './dhcp-settings.component';

function flushMicrotasks(): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, 0));
}

/**
 * These tests cover the DHCP settings page: loading every card, each card's PATCH and restart
 * note, the relay address lists, and the Router Advertisement routes and interface overrides
 * (including blank fields inheriting). TestBed with a spy-backed `DhcpSettingsService` and
 * `NotificationService`.
 */
describe('DhcpSettingsComponent', () => {
  let dhcpSettingsApiSpy: {
    apiDhcpSettingsCoreGet: jasmine.Spy;
    apiDhcpSettingsCorePatch: jasmine.Spy;
    apiDhcpSettingsProtocolGet: jasmine.Spy;
    apiDhcpSettingsProtocolPatch: jasmine.Spy;
    apiDhcpSettingsDhcpv6ProtocolGet: jasmine.Spy;
    apiDhcpSettingsDhcpv6ProtocolPatch: jasmine.Spy;
    apiDhcpSettingsRelayGet: jasmine.Spy;
    apiDhcpSettingsRelayPatch: jasmine.Spy;
    apiDhcpSettingsDhcpv6RelayGet: jasmine.Spy;
    apiDhcpSettingsDhcpv6RelayPatch: jasmine.Spy;
    apiDhcpSettingsTftpGet: jasmine.Spy;
    apiDhcpSettingsTftpPatch: jasmine.Spy;
    apiDhcpSettingsRaProtocolGet: jasmine.Spy;
    apiDhcpSettingsRaProtocolPatch: jasmine.Spy;
    apiDhcpSettingsRaGet: jasmine.Spy;
    apiDhcpSettingsRaPatch: jasmine.Spy;
  };
  let notificationSpy: { success: jasmine.Spy; error: jasmine.Spy };

  async function createComponent(raGetResponse?: object, coreGetResponse?: object) {
    dhcpSettingsApiSpy = jasmine.createSpyObj('DhcpSettingsService', [
      'apiDhcpSettingsCoreGet',
      'apiDhcpSettingsCorePatch',
      'apiDhcpSettingsProtocolGet',
      'apiDhcpSettingsProtocolPatch',
      'apiDhcpSettingsDhcpv6ProtocolGet',
      'apiDhcpSettingsDhcpv6ProtocolPatch',
      'apiDhcpSettingsRelayGet',
      'apiDhcpSettingsRelayPatch',
      'apiDhcpSettingsDhcpv6RelayGet',
      'apiDhcpSettingsDhcpv6RelayPatch',
      'apiDhcpSettingsTftpGet',
      'apiDhcpSettingsTftpPatch',
      'apiDhcpSettingsRaProtocolGet',
      'apiDhcpSettingsRaProtocolPatch',
      'apiDhcpSettingsRaGet',
      'apiDhcpSettingsRaPatch',
    ]);
    notificationSpy = jasmine.createSpyObj('NotificationService', ['success', 'error']);

    dhcpSettingsApiSpy.apiDhcpSettingsCoreGet.and.returnValue(
      of(
        coreGetResponse ?? {
          serverIdentifierAddress: null,
          offerHoldDuration: '00:02:00',
          declinedAddressQuarantineDuration: '00:15:00',
        },
      ),
    );
    dhcpSettingsApiSpy.apiDhcpSettingsProtocolGet.and.returnValue(
      of({ enable: true, serverPort: 67, clientPort: 68 }),
    );
    dhcpSettingsApiSpy.apiDhcpSettingsDhcpv6ProtocolGet.and.returnValue(
      of({ enable: false, serverPort: 547, clientPort: 546 }),
    );
    dhcpSettingsApiSpy.apiDhcpSettingsRelayGet.and.returnValue(
      of({
        enable: false,
        upstreamServerAddresses: [],
        upstreamServerPort: 67,
        relayAgentAddress: null,
        relayAgentCircuitId: null,
        relayAgentRemoteId: null,
      }),
    );
    dhcpSettingsApiSpy.apiDhcpSettingsDhcpv6RelayGet.and.returnValue(
      of({
        enable: false,
        upstreamServerAddresses: [],
        upstreamServerPort: 547,
        relayLinkAddress: null,
        interfaceId: null,
      }),
    );
    dhcpSettingsApiSpy.apiDhcpSettingsTftpGet.and.returnValue(
      of({
        enable: false,
        port: 69,
        rootDirectory: null,
        retransmitTimeoutSeconds: 2,
        maxRetransmissions: 5,
        maxConcurrentTransfers: 50,
      }),
    );
    dhcpSettingsApiSpy.apiDhcpSettingsRaProtocolGet.and.returnValue(
      of({
        enable: false,
        minRouterAdvertisementInterval: '00:03:18',
        maxRouterAdvertisementInterval: '00:10:00',
      }),
    );
    dhcpSettingsApiSpy.apiDhcpSettingsRaGet.and.returnValue(
      of(
        raGetResponse ?? {
          managedAddressConfiguration: false,
          otherConfiguration: false,
          routerLifetime: '00:00:00',
          currentHopLimit: 64,
          reachableTime: '00:00:00',
          retransTimer: '00:00:00',
          linkMtu: null,
          recursiveDnsServers: [],
          recursiveDnsServerLifetime: '00:30:00',
          dnsSearchListDomains: [],
          dnsSearchListLifetime: '00:30:00',
          routes: [],
        },
      ),
    );

    await TestBed.configureTestingModule({
      imports: [DhcpSettingsComponent],
      providers: [
        { provide: DhcpSettingsService, useValue: dhcpSettingsApiSpy },
        { provide: NotificationService, useValue: notificationSpy },
      ],
    }).compileComponents();

    // The write footer sits behind `*appIfPermission`, so the specs that read the Save button need
    // the permission granted before the first render.
    spyOn(TestBed.inject(AuthService), 'hasPermission').and.returnValue(true);

    const fixture = TestBed.createComponent(DhcpSettingsComponent);
    fixture.detectChanges();
    await flushMicrotasks();
    fixture.detectChanges();
    return fixture;
  }

  it('loads every section on init', async () => {
    const fixture = await createComponent();

    expect(dhcpSettingsApiSpy.apiDhcpSettingsCoreGet).toHaveBeenCalled();
    expect(dhcpSettingsApiSpy.apiDhcpSettingsProtocolGet).toHaveBeenCalled();
    expect(dhcpSettingsApiSpy.apiDhcpSettingsDhcpv6ProtocolGet).toHaveBeenCalled();
    expect(dhcpSettingsApiSpy.apiDhcpSettingsRelayGet).toHaveBeenCalled();
    expect(dhcpSettingsApiSpy.apiDhcpSettingsDhcpv6RelayGet).toHaveBeenCalled();
    expect(dhcpSettingsApiSpy.apiDhcpSettingsTftpGet).toHaveBeenCalled();
    expect(dhcpSettingsApiSpy.apiDhcpSettingsRaProtocolGet).toHaveBeenCalled();
    expect(dhcpSettingsApiSpy.apiDhcpSettingsRaGet).toHaveBeenCalled();
    expect(fixture.componentInstance.protocolForm.controls.serverPort.value).toBe(67);
    expect(fixture.componentInstance.dhcpv6ProtocolForm.controls.serverPort.value).toBe(547);
    expect(fixture.componentInstance.tftpForm.controls.port.value).toBe(69);
    expect(fixture.componentInstance.tftpForm.controls.maxConcurrentTransfers.value).toBe(50);
    expect(
      fixture.componentInstance.raProtocolForm.controls.minRouterAdvertisementInterval.value,
    ).toBe('00:03:18');
    expect(fixture.componentInstance.raForm.controls.currentHopLimit.value).toBe(64);
  });

  it('saveCore() PATCHes only the edited field and surfaces the restart-required note', async () => {
    const fixture = await createComponent();
    dhcpSettingsApiSpy.apiDhcpSettingsCorePatch.and.returnValue(
      of({ note: 'Saved. A restart is required for this change to take effect.' }),
    );

    fixture.componentInstance.coreForm.patchValue({ offerHoldDuration: '00:03:00' });
    await fixture.componentInstance.saveCore();

    expect(dhcpSettingsApiSpy.apiDhcpSettingsCorePatch).toHaveBeenCalledWith({
      body: { offerHoldDuration: '00:03:00' },
    });
    expect(notificationSpy.success).toHaveBeenCalledWith(
      'Saved. A restart is required for this change to take effect.',
    );
  });

  it('saveCore() sends leaseExpirySweepInterval alone, and rejects zero and unparsable values', async () => {
    const fixture = await createComponent();
    dhcpSettingsApiSpy.apiDhcpSettingsCorePatch.and.returnValue(of({ note: 'Applied.' }));
    const control = fixture.componentInstance.coreForm.controls.leaseExpirySweepInterval;

    expect(control.value).toBe('00:01:00');
    control.setValue('00:00:00');
    expect(control.hasError('positiveDuration')).toBeTrue();
    control.setValue('soon');
    expect(control.hasError('positiveDuration')).toBeTrue();
    control.setValue('00:00:30');
    expect(control.valid).toBeTrue();

    await fixture.componentInstance.saveCore();

    // Alone, the sweep interval is the one field that applies at once, so the server answers
    // with the hot-reload note instead of the restart note.
    expect(dhcpSettingsApiSpy.apiDhcpSettingsCorePatch).toHaveBeenCalledWith({
      body: { leaseExpirySweepInterval: '00:00:30' },
    });
  });

  it('loads the DHCPv4 conflict settings and saves a fractional timeout with a restart note', async () => {
    const fixture = await createComponent(undefined, {
      enableAddressConflictDetection: false,
      addressConflictProbeTimeout: '00:00:00.3750000',
    });
    const toggle: HTMLInputElement | null = fixture.nativeElement.querySelector(
      '#dhcp-core-enable-address-conflict-detection',
    );
    const timeout: HTMLInputElement | null = fixture.nativeElement.querySelector(
      '#dhcp-core-address-conflict-probe-timeout',
    );
    expect(toggle?.checked).toBeFalse();
    expect(timeout?.value).toBe('00:00:00.3750000');
    if (!toggle || !timeout) return;

    dhcpSettingsApiSpy.apiDhcpSettingsCorePatch.and.returnValue(
      of({ note: 'Saved. A restart is required for this change to take effect.' }),
    );
    toggle.click();
    timeout.value = '00:00:00.625';
    timeout.dispatchEvent(new Event('input'));
    await fixture.componentInstance.saveCore();

    expect(dhcpSettingsApiSpy.apiDhcpSettingsCorePatch).toHaveBeenCalledWith({
      body: { enableAddressConflictDetection: true, addressConflictProbeTimeout: '00:00:00.625' },
    });
    expect(notificationSpy.success).toHaveBeenCalledWith(
      'Saved. A restart is required for this change to take effect.',
    );
  });

  it('rejects probe timeouts outside the server range and keeps both boundary values valid', async () => {
    const fixture = await createComponent();
    const toggle: HTMLInputElement | null = fixture.nativeElement.querySelector(
      '#dhcp-core-enable-address-conflict-detection',
    );
    const timeout: HTMLInputElement | null = fixture.nativeElement.querySelector(
      '#dhcp-core-address-conflict-probe-timeout',
    );
    expect(toggle?.checked).toBeTrue();
    expect(timeout?.value).toBe('00:00:00.500');
    if (!timeout) return;

    for (const invalid of ['', 'soon', '00:00:00', '00:00:00.0009999', '24.20:31:23.6470001']) {
      timeout.value = invalid;
      timeout.dispatchEvent(new Event('input'));
      expect(fixture.componentInstance.coreForm.invalid).withContext(invalid).toBeTrue();
      await fixture.componentInstance.saveCore();
    }
    expect(dhcpSettingsApiSpy.apiDhcpSettingsCorePatch).not.toHaveBeenCalled();

    for (const valid of ['00:00:00.001', '24.20:31:23.647']) {
      timeout.value = valid;
      timeout.dispatchEvent(new Event('input'));
      expect(fixture.componentInstance.coreForm.valid).withContext(valid).toBeTrue();
    }
  });

  it('saveCore() sends a cleared server identifier as null', async () => {
    const fixture = await createComponent(undefined, {
      serverIdentifierAddress: '192.0.2.1',
      offerHoldDuration: '00:02:00',
      declinedAddressQuarantineDuration: '00:15:00',
    });
    dhcpSettingsApiSpy.apiDhcpSettingsCorePatch.and.returnValue(of({ note: 'Saved.' }));

    fixture.componentInstance.coreForm.patchValue({ serverIdentifierAddress: '' });
    await fixture.componentInstance.saveCore();

    expect(dhcpSettingsApiSpy.apiDhcpSettingsCorePatch).toHaveBeenCalledWith({
      body: { serverIdentifierAddress: null },
    });
  });

  it('saveCore() does nothing when no core field changed, and the Save button is disabled', async () => {
    const fixture = await createComponent();
    const button: HTMLButtonElement = fixture.nativeElement
      .querySelector('#dhcp-core-server-identifier')
      .closest('c-card')
      .querySelector('c-card-footer button');

    expect(fixture.componentInstance.coreHasChanges()).toBeFalse();
    expect(button.disabled).toBeTrue();
    expect(button.title).toBe('No changes to save');

    await fixture.componentInstance.saveCore();
    expect(dhcpSettingsApiSpy.apiDhcpSettingsCorePatch).not.toHaveBeenCalled();

    fixture.componentInstance.coreForm.patchValue({ offerHoldDuration: '00:03:00' });
    fixture.detectChanges();
    expect(button.disabled).toBeFalse();
  });

  it('saveCore() moves the baseline, so a second save sends only the next edit', async () => {
    const fixture = await createComponent();
    dhcpSettingsApiSpy.apiDhcpSettingsCorePatch.and.returnValue(of({ note: 'Saved.' }));

    fixture.componentInstance.coreForm.patchValue({ offerHoldDuration: '00:03:00' });
    await fixture.componentInstance.saveCore();
    expect(fixture.componentInstance.coreHasChanges()).toBeFalse();

    fixture.componentInstance.coreForm.patchValue({
      declinedAddressQuarantineDuration: '00:20:00',
    });
    await fixture.componentInstance.saveCore();

    expect(dhcpSettingsApiSpy.apiDhcpSettingsCorePatch.calls.mostRecent().args[0]).toEqual({
      body: { declinedAddressQuarantineDuration: '00:20:00' },
    });
  });

  it('the RDNSS textarea accepts 75 addresses and rejects 76', async () => {
    const fixture = await createComponent();
    const control = fixture.componentInstance.raForm.controls.recursiveDnsServers;
    const lines = (count: number) =>
      Array.from({ length: count }, (_, i) => `2001:db8::${i + 1}`).join('\n');

    control.setValue(lines(75));
    expect(control.valid).toBeTrue();
    control.setValue(lines(76));
    expect(control.hasError('maxEntries')).toBeTrue();
  });

  it('saveProtocol() PATCHes protocol settings', async () => {
    const fixture = await createComponent();
    dhcpSettingsApiSpy.apiDhcpSettingsProtocolPatch.and.returnValue(of({ note: 'Saved.' }));

    await fixture.componentInstance.saveProtocol();

    expect(dhcpSettingsApiSpy.apiDhcpSettingsProtocolPatch).toHaveBeenCalledWith({
      body: { enable: true, serverPort: 67, clientPort: 68 },
    });
    expect(notificationSpy.success).toHaveBeenCalled();
  });

  it('saveDhcpv6Protocol() PATCHes DHCPv6 protocol settings', async () => {
    const fixture = await createComponent();
    dhcpSettingsApiSpy.apiDhcpSettingsDhcpv6ProtocolPatch.and.returnValue(of({ note: 'Saved.' }));
    fixture.componentInstance.dhcpv6ProtocolForm.patchValue({ enable: true });

    await fixture.componentInstance.saveDhcpv6Protocol();

    expect(dhcpSettingsApiSpy.apiDhcpSettingsDhcpv6ProtocolPatch).toHaveBeenCalledWith({
      body: { enable: true, serverPort: 547, clientPort: 546 },
    });
    expect(notificationSpy.success).toHaveBeenCalled();
  });

  it('saveRelay() splits the upstream addresses textarea into an array', async () => {
    const fixture = await createComponent();
    dhcpSettingsApiSpy.apiDhcpSettingsRelayPatch.and.returnValue(of({ note: 'Saved.' }));
    fixture.componentInstance.relayForm.patchValue({
      upstreamServerAddresses: '192.168.1.1\n192.168.1.2',
    });

    await fixture.componentInstance.saveRelay();

    expect(dhcpSettingsApiSpy.apiDhcpSettingsRelayPatch).toHaveBeenCalledWith(
      jasmine.objectContaining({
        body: jasmine.objectContaining({
          upstreamServerAddresses: ['192.168.1.1', '192.168.1.2'],
        }),
      }),
    );
    expect(notificationSpy.success).toHaveBeenCalled();
  });

  it('saveDhcpv6Relay() splits the upstream addresses textarea into an array', async () => {
    const fixture = await createComponent();
    dhcpSettingsApiSpy.apiDhcpSettingsDhcpv6RelayPatch.and.returnValue(of({ note: 'Saved.' }));
    fixture.componentInstance.dhcpv6RelayForm.patchValue({
      upstreamServerAddresses: '2001:db8::1\n2001:db8::2',
    });

    await fixture.componentInstance.saveDhcpv6Relay();

    expect(dhcpSettingsApiSpy.apiDhcpSettingsDhcpv6RelayPatch).toHaveBeenCalledWith(
      jasmine.objectContaining({
        body: jasmine.objectContaining({
          upstreamServerAddresses: ['2001:db8::1', '2001:db8::2'],
        }),
      }),
    );
    expect(notificationSpy.success).toHaveBeenCalled();
  });

  it('saveTftp() PATCHes TFTP settings and surfaces the restart-required note', async () => {
    const fixture = await createComponent();
    dhcpSettingsApiSpy.apiDhcpSettingsTftpPatch.and.returnValue(
      of({ note: 'Saved. A restart is required for this change to take effect.' }),
    );
    fixture.componentInstance.tftpForm.patchValue({
      enable: true,
      rootDirectory: '/var/lib/ninlil/tftp',
    });

    await fixture.componentInstance.saveTftp();

    expect(dhcpSettingsApiSpy.apiDhcpSettingsTftpPatch).toHaveBeenCalledWith(
      jasmine.objectContaining({
        body: jasmine.objectContaining({
          enable: true,
          rootDirectory: '/var/lib/ninlil/tftp',
        }),
      }),
    );
    expect(notificationSpy.success).toHaveBeenCalledWith(
      'Saved. A restart is required for this change to take effect.',
    );
  });

  it('saveTftp() sends maxConcurrentTransfers and the form rejects 0', async () => {
    const fixture = await createComponent();
    dhcpSettingsApiSpy.apiDhcpSettingsTftpPatch.and.returnValue(of({ note: 'Saved.' }));

    fixture.componentInstance.tftpForm.patchValue({ maxConcurrentTransfers: 0 });
    expect(fixture.componentInstance.tftpForm.controls.maxConcurrentTransfers.valid).toBeFalse();
    await fixture.componentInstance.saveTftp();
    expect(dhcpSettingsApiSpy.apiDhcpSettingsTftpPatch).not.toHaveBeenCalled();

    fixture.componentInstance.tftpForm.patchValue({ maxConcurrentTransfers: 10 });
    await fixture.componentInstance.saveTftp();
    expect(dhcpSettingsApiSpy.apiDhcpSettingsTftpPatch).toHaveBeenCalledWith(
      jasmine.objectContaining({
        body: jasmine.objectContaining({ maxConcurrentTransfers: 10 }),
      }),
    );
  });

  it('saveRaProtocol() PATCHes Router Advertisement protocol settings', async () => {
    const fixture = await createComponent();
    dhcpSettingsApiSpy.apiDhcpSettingsRaProtocolPatch.and.returnValue(
      of({ note: 'Saved. A restart is required for this change to take effect.' }),
    );
    fixture.componentInstance.raProtocolForm.patchValue({ enable: true });

    await fixture.componentInstance.saveRaProtocol();

    expect(dhcpSettingsApiSpy.apiDhcpSettingsRaProtocolPatch).toHaveBeenCalledWith(
      jasmine.objectContaining({
        body: jasmine.objectContaining({ enable: true }),
      }),
    );
    expect(notificationSpy.success).toHaveBeenCalledWith(
      'Saved. A restart is required for this change to take effect.',
    );
  });

  it('saveRa() splits the Recursive DNS Server and DNS Search List textareas into arrays', async () => {
    const fixture = await createComponent();
    dhcpSettingsApiSpy.apiDhcpSettingsRaPatch.and.returnValue(of({ note: 'Saved.' }));
    fixture.componentInstance.raForm.patchValue({
      recursiveDnsServers: '2001:db8::1\n2001:db8::2',
      dnsSearchListDomains: 'homelab.internal\nexample.com',
    });

    await fixture.componentInstance.saveRa();

    expect(dhcpSettingsApiSpy.apiDhcpSettingsRaPatch).toHaveBeenCalledWith(
      jasmine.objectContaining({
        body: jasmine.objectContaining({
          recursiveDnsServers: ['2001:db8::1', '2001:db8::2'],
          dnsSearchListDomains: ['homelab.internal', 'example.com'],
        }),
      }),
    );
    expect(notificationSpy.success).toHaveBeenCalled();
  });

  it('loading a route from GetRa populates the routes FormArray', async () => {
    const fixture = await createComponent({
      managedAddressConfiguration: false,
      otherConfiguration: false,
      routerLifetime: '00:00:00',
      currentHopLimit: 64,
      reachableTime: '00:00:00',
      retransTimer: '00:00:00',
      linkMtu: null,
      recursiveDnsServers: [],
      recursiveDnsServerLifetime: '00:30:00',
      dnsSearchListDomains: [],
      dnsSearchListLifetime: '00:30:00',
      routes: [
        { prefix: '2001:db8:5::', prefixLength: 64, preference: 'High', routeLifetime: '00:30:00' },
      ],
    });

    expect(fixture.componentInstance.routes.length).toBe(1);
    expect(fixture.componentInstance.routes.at(0).value).toEqual({
      prefix: '2001:db8:5::',
      prefixLength: 64,
      preference: 'High',
      routeLifetime: '00:30:00',
    });
  });

  it('addRoute() appends an empty row with Medium/30-minute defaults, removeRoute() removes it', async () => {
    const fixture = await createComponent();
    expect(fixture.componentInstance.routes.length).toBe(0);

    fixture.componentInstance.addRoute();

    expect(fixture.componentInstance.routes.length).toBe(1);
    expect(fixture.componentInstance.routes.at(0).value).toEqual({
      prefix: '',
      prefixLength: 64,
      preference: 'Medium',
      routeLifetime: '00:30:00',
    });

    fixture.componentInstance.removeRoute(0);

    expect(fixture.componentInstance.routes.length).toBe(0);
  });

  it('saveRa() sends every route row as a genuine whole-array replace', async () => {
    const fixture = await createComponent();
    dhcpSettingsApiSpy.apiDhcpSettingsRaPatch.and.returnValue(of({ note: 'Saved.' }));
    fixture.componentInstance.addRoute();
    fixture.componentInstance.routes.at(0).patchValue({
      prefix: '2001:db8:6::',
      prefixLength: 48,
      preference: 'Low',
      routeLifetime: '01:00:00',
    });

    await fixture.componentInstance.saveRa();

    expect(dhcpSettingsApiSpy.apiDhcpSettingsRaPatch).toHaveBeenCalledWith(
      jasmine.objectContaining({
        body: jasmine.objectContaining({
          routes: [
            {
              prefix: '2001:db8:6::',
              prefixLength: 48,
              preference: 'Low',
              routeLifetime: '01:00:00',
            },
          ],
        }),
      }),
    );
    expect(notificationSpy.success).toHaveBeenCalled();
  });

  it('loading an interface override from GetRa populates the interfaceOverrides FormArray', async () => {
    const fixture = await createComponent({
      managedAddressConfiguration: false,
      otherConfiguration: false,
      routerLifetime: '00:00:00',
      currentHopLimit: 64,
      reachableTime: '00:00:00',
      retransTimer: '00:00:00',
      linkMtu: null,
      recursiveDnsServers: [],
      recursiveDnsServerLifetime: '00:30:00',
      dnsSearchListDomains: [],
      dnsSearchListLifetime: '00:30:00',
      routes: [],
      interfaceOverrides: [
        {
          interfaceName: 'eth0',
          exclude: false,
          managedAddressConfiguration: true,
          otherConfiguration: null,
          routerLifetime: '00:05:00',
          currentHopLimit: 32,
          reachableTime: null,
          retransTimer: null,
          linkMtu: null,
          recursiveDnsServers: ['2001:db8::1'],
          recursiveDnsServerLifetime: null,
          dnsSearchListDomains: null,
          dnsSearchListLifetime: null,
        },
      ],
    });

    expect(fixture.componentInstance.interfaceOverrides.length).toBe(1);
    const row = fixture.componentInstance.interfaceOverrides.at(0).value;
    expect(row.interfaceName).toBe('eth0');
    expect(row.exclude).toBe(false);
    // A set field round-trips through the three-way select as 'true' or 'false'...
    expect(row.managedAddressConfiguration).toBe('true');
    // ...while an unset (null) field round-trips as the "inherit" empty string.
    expect(row.otherConfiguration).toBe('');
    expect(row.routerLifetime).toBe('00:05:00');
    expect(row.currentHopLimit).toBe('32');
    expect(row.reachableTime).toBe('');
    expect(row.recursiveDnsServers).toBe('2001:db8::1');
    expect(row.dnsSearchListDomains).toBe('');
  });

  it('addInterfaceOverride() appends an empty ("inherit everything") row, removeInterfaceOverride() removes it', async () => {
    const fixture = await createComponent();
    expect(fixture.componentInstance.interfaceOverrides.length).toBe(0);

    fixture.componentInstance.addInterfaceOverride();

    expect(fixture.componentInstance.interfaceOverrides.length).toBe(1);
    expect(fixture.componentInstance.interfaceOverrides.at(0).value).toEqual({
      interfaceName: '',
      exclude: false,
      managedAddressConfiguration: '',
      otherConfiguration: '',
      routerLifetime: '',
      currentHopLimit: '',
      reachableTime: '',
      retransTimer: '',
      linkMtu: '',
      recursiveDnsServers: '',
      recursiveDnsServerLifetime: '',
      dnsSearchListDomains: '',
      dnsSearchListLifetime: '',
    });

    fixture.componentInstance.removeInterfaceOverride(0);

    expect(fixture.componentInstance.interfaceOverrides.length).toBe(0);
  });

  it('rejects a link MTU below the IPv6 minimum of 1280, globally and in an override', async () => {
    const fixture = await createComponent();
    fixture.componentInstance.addInterfaceOverride();

    fixture.componentInstance.raForm.controls.linkMtu.setValue(1000);
    fixture.componentInstance.interfaceOverrides.at(0).controls.linkMtu.setValue('1000');

    expect(fixture.componentInstance.raForm.controls.linkMtu.invalid).toBeTrue();
    expect(fixture.componentInstance.interfaceOverrides.at(0).controls.linkMtu.invalid).toBeTrue();

    fixture.componentInstance.raForm.controls.linkMtu.setValue(1280);
    fixture.componentInstance.interfaceOverrides.at(0).controls.linkMtu.setValue('');

    expect(fixture.componentInstance.raForm.controls.linkMtu.valid).toBeTrue();
    expect(fixture.componentInstance.interfaceOverrides.at(0).controls.linkMtu.valid).toBeTrue();
  });

  it('rejects a relay Circuit ID or Remote ID over 253 characters or with non-ASCII text', async () => {
    const fixture = await createComponent();
    const { relayAgentCircuitId, relayAgentRemoteId } =
      fixture.componentInstance.relayForm.controls;

    relayAgentCircuitId.setValue('a'.repeat(254));
    relayAgentRemoteId.setValue('r\u00e9mote');

    expect(relayAgentCircuitId.invalid).toBeTrue();
    expect(relayAgentRemoteId.invalid).toBeTrue();

    relayAgentCircuitId.setValue('a'.repeat(253));
    relayAgentRemoteId.setValue('remote-99');

    expect(relayAgentCircuitId.valid).toBeTrue();
    expect(relayAgentRemoteId.valid).toBeTrue();
  });

  it('saveRa() sends every interface override row as a genuine whole-array replace, parsing blank fields to null', async () => {
    const fixture = await createComponent();
    dhcpSettingsApiSpy.apiDhcpSettingsRaPatch.and.returnValue(of({ note: 'Saved.' }));
    fixture.componentInstance.addInterfaceOverride();
    fixture.componentInstance.interfaceOverrides.at(0).patchValue({
      interfaceName: 'eth1',
      exclude: true,
    });

    await fixture.componentInstance.saveRa();

    expect(dhcpSettingsApiSpy.apiDhcpSettingsRaPatch).toHaveBeenCalledWith(
      jasmine.objectContaining({
        body: jasmine.objectContaining({
          interfaceOverrides: [
            {
              interfaceName: 'eth1',
              exclude: true,
              managedAddressConfiguration: null,
              otherConfiguration: null,
              routerLifetime: null,
              currentHopLimit: null,
              reachableTime: null,
              retransTimer: null,
              linkMtu: null,
              recursiveDnsServers: null,
              recursiveDnsServerLifetime: null,
              dnsSearchListDomains: null,
              dnsSearchListLifetime: null,
            },
          ],
        }),
      }),
    );
    expect(notificationSpy.success).toHaveBeenCalled();
  });

  it('saveRa() parses a configured interface override row into its own non-null fields', async () => {
    const fixture = await createComponent();
    dhcpSettingsApiSpy.apiDhcpSettingsRaPatch.and.returnValue(of({ note: 'Saved.' }));
    fixture.componentInstance.addInterfaceOverride();
    fixture.componentInstance.interfaceOverrides.at(0).patchValue({
      interfaceName: 'eth0',
      exclude: false,
      managedAddressConfiguration: 'true',
      otherConfiguration: 'false',
      routerLifetime: '00:05:00',
      currentHopLimit: '32',
      linkMtu: '1500',
      recursiveDnsServers: '2001:db8::1\n2001:db8::2',
      dnsSearchListDomains: 'eth0.internal',
    });

    await fixture.componentInstance.saveRa();

    expect(dhcpSettingsApiSpy.apiDhcpSettingsRaPatch).toHaveBeenCalledWith(
      jasmine.objectContaining({
        body: jasmine.objectContaining({
          interfaceOverrides: [
            jasmine.objectContaining({
              interfaceName: 'eth0',
              exclude: false,
              managedAddressConfiguration: true,
              otherConfiguration: false,
              routerLifetime: '00:05:00',
              currentHopLimit: 32,
              linkMtu: 1500,
              recursiveDnsServers: ['2001:db8::1', '2001:db8::2'],
              dnsSearchListDomains: ['eth0.internal'],
            }),
          ],
        }),
      }),
    );
    expect(notificationSpy.success).toHaveBeenCalled();
  });
});
