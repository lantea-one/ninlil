import { NgTemplateOutlet } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import {
  FormArray,
  FormControl,
  FormGroup,
  NonNullableFormBuilder,
  ReactiveFormsModule,
  Validators,
} from '@angular/forms';
import {
  AlertComponent,
  ButtonDirective,
  CardBodyComponent,
  CardComponent,
  CardFooterComponent,
  CardHeaderComponent,
  FormCheckComponent,
  FormCheckInputDirective,
  FormCheckLabelDirective,
  FormControlDirective,
  FormDirective,
  FormLabelDirective,
  FormSelectDirective,
  FormTextDirective,
  SpinnerComponent,
} from '@coreui/angular';
import { IconDirective } from '@coreui/icons-angular';
import { firstValueFrom, map } from 'rxjs';
import {
  DhcpRaInterfaceOverrideDetail,
  DhcpRaPrefixDetail,
  DhcpRaRouteDetail,
  DhcpSettingsService,
  RaRoutePreferenceEnum,
} from '../../../api-client-legacy';
import {
  ConfirmDialogComponent,
  ConfirmDialogData,
} from '../../../shared/confirm-dialog/confirm-dialog.component';
import { RaPrefixFormGroup, validateRaPrefix, validateRaPrefixList } from './ra-prefix.model';
import { extractErrorMessage } from '../../../shared/http-error/http-error.util';
import { NotificationService } from '../../../shared/notification/notification.service';
import {
  changedFields,
  hasChangedFields,
} from '../../../shared/settings-patch/changed-fields.util';
import {
  conflictProbeTimeoutValidator,
  joinLines,
  maxRecursiveDnsServersValidator,
  parseOptionalLines,
  parseOptionalNumber,
  parseOptionalText,
  parseOptionalTriStateBoolean,
  positiveDurationValidator,
  splitLines,
  triStateBooleanToSelectValue,
} from './dhcp-settings.model';
import { trackUnsavedSettings } from '../../../shared/unsaved-settings/track-unsaved-settings';
import { IfPermissionDirective } from '../../../shared/if-permission/if-permission.directive';

/**
 * Validators for the relay Circuit ID and Remote ID: printable ASCII, at most 253 characters
 * (the server also limits the two together to 251; its 400 message covers that case).
 */
const relayAgentIdValidators = [Validators.maxLength(253), Validators.pattern(/^[\x20-\x7E]*$/)];

/**
 * This type names one advertised-route row's shape, so `getRawValue()` allows dot access under
 * `noPropertyAccessFromIndexSignature`.
 */
type RaRouteFormGroup = FormGroup<{
  prefix: FormControl<string>;
  prefixLength: FormControl<number>;
  preference: FormControl<RaRoutePreferenceEnum>;
  routeLifetime: FormControl<string>;
}>;

/**
 * This type names one Router Advertisement interface override row's shape. Every field except
 * `interfaceName` and `exclude` is text, where blank means "inherit the global value", parsed with
 * the `parseOptional*` helpers in `dhcp-settings.model.ts`; typed number and boolean controls have
 * no blank state. `managedAddressConfiguration` and `otherConfiguration` are three-way selects
 * (`''`, `'true'`, `'false'`) for the same reason.
 */
type RaInterfaceOverrideFormGroup = FormGroup<{
  interfaceName: FormControl<string>;
  exclude: FormControl<boolean>;
  managedAddressConfiguration: FormControl<string>;
  otherConfiguration: FormControl<string>;
  routerLifetime: FormControl<string>;
  currentHopLimit: FormControl<string>;
  reachableTime: FormControl<string>;
  retransTimer: FormControl<string>;
  linkMtu: FormControl<string>;
  recursiveDnsServers: FormControl<string>;
  recursiveDnsServerLifetime: FormControl<string>;
  dnsSearchListDomains: FormControl<string>;
  dnsSearchListLifetime: FormControl<string>;
  useLocalPrefixes: FormControl<boolean>;
  prefixes: FormArray<RaPrefixFormGroup>;
}>;

/**
 * This component is the "DHCP" settings page (`/settings/dhcp`). It shows one card per
 * `DhcpSettingsController` sub-resource under `/api/dhcp-settings` (`core`, `protocol`,
 * `dhcpv6-protocol`, `relay`, `dhcpv6-relay`, `tftp`, `ra-protocol`, `ra`), each with its own
 * `PATCH`, all needing `dhcpsettings:read` to view and `dhcpsettings:write` to save. The DHCPv6
 * cards match their DHCPv4 counterparts, except that the DHCPv6 relay has one Interface-ID field
 * (RFC 9915) where the DHCPv4 relay has Agent Circuit ID and Remote ID.
 *
 * <p><b>Most DHCP settings need a restart.</b> `DhcpSettingsController` returns the restart note
 * (for example, the relay `Enable` flags choose in `Program.cs`, at startup, whether the local
 * engine or the relay agent answers), and each card shows the note the API returns after a save.
 * Two things apply at once: the core `leaseExpirySweepInterval` (which must be positive) and the
 * Router Advertisement content card (`raForm`). Both cards send only changed fields.
 * This lets the server choose the appropriate restart note for the core card and avoids
 * overwriting shared prefixes when editing unrelated RA fields. The RA card limits
 * Recursive DNS Servers to 75 entries so one advertisement fits 1240 octets
 * ({@link maxRecursiveDnsServersValidator}).
 *
 * <p>The two Router Advertisement cards split transport and timing (`raProtocolForm`) from content
 * (`raForm`). Shared prefixes and routes use whole-list replacements. Each interface override can
 * inherit the shared prefixes or advertise its own list, including an empty list.
 */
@Component({
  selector: 'app-dhcp-settings',
  imports: [
    NgTemplateOutlet,
    ConfirmDialogComponent,
    IfPermissionDirective,
    ReactiveFormsModule,
    AlertComponent,
    ButtonDirective,
    CardBodyComponent,
    CardComponent,
    CardFooterComponent,
    CardHeaderComponent,
    FormCheckComponent,
    FormCheckInputDirective,
    FormCheckLabelDirective,
    FormControlDirective,
    FormDirective,
    FormLabelDirective,
    FormSelectDirective,
    FormTextDirective,
    IconDirective,
    SpinnerComponent,
  ],
  templateUrl: './dhcp-settings.component.html',
  styleUrl: './dhcp-settings.component.scss',
})
export class DhcpSettingsComponent implements OnInit {
  private readonly dhcpSettingsApi = inject(DhcpSettingsService);
  private readonly notification = inject(NotificationService);
  private readonly formBuilder = inject(NonNullableFormBuilder);

  readonly loading = signal(true);
  readonly loadErrorMessage = signal<string | null>(null);

  readonly coreSubmitting = signal(false);
  readonly coreErrorMessage = signal<string | null>(null);

  readonly protocolSubmitting = signal(false);
  readonly protocolErrorMessage = signal<string | null>(null);

  readonly dhcpv6ProtocolSubmitting = signal(false);
  readonly dhcpv6ProtocolErrorMessage = signal<string | null>(null);

  readonly relaySubmitting = signal(false);
  readonly relayErrorMessage = signal<string | null>(null);

  readonly dhcpv6RelaySubmitting = signal(false);
  readonly dhcpv6RelayErrorMessage = signal<string | null>(null);

  readonly tftpSubmitting = signal(false);
  readonly tftpErrorMessage = signal<string | null>(null);

  readonly raProtocolSubmitting = signal(false);
  readonly raProtocolErrorMessage = signal<string | null>(null);

  readonly raSubmitting = signal(false);
  readonly raErrorMessage = signal<string | null>(null);

  /** Explains the effect of changing a shared or per-interface prefix list. */
  readonly prefixConfirmation: ConfirmDialogData = {
    title: 'Apply Router Advertisement prefix changes?',
    message:
      'An incorrect prefix can break IPv6 addressing on the link. Check the prefixes and their lifetimes before applying these changes.',
    confirmLabel: 'Apply prefix changes',
  };

  /** Whether the operator is reviewing a prefix change before saving. */
  readonly prefixConfirmationVisible = signal(false);
  private resolvePrefixConfirmation: ((confirmed: boolean) => void) | null = null;
  private readonly raPrefixServerError = signal<{ path: string; message: string } | null>(null);
  private readonly raBaseline = signal<ReturnType<DhcpSettingsComponent['raBody']> | null>(null);

  readonly coreForm = this.formBuilder.group({
    serverIdentifierAddress: [''],
    enableAddressConflictDetection: [true],
    addressConflictProbeTimeout: [
      '00:00:00.500',
      [Validators.required, conflictProbeTimeoutValidator],
    ],
    offerHoldDuration: ['00:02:00', [Validators.required]],
    declinedAddressQuarantineDuration: ['00:15:00', [Validators.required]],
    leaseExpirySweepInterval: ['00:01:00', [Validators.required, positiveDurationValidator]],
  });

  /** The core form's value after every edit, so the difference below follows the inputs. */
  private readonly coreFormValue = toSignal(
    this.coreForm.valueChanges.pipe(map(() => this.coreForm.getRawValue())),
    { initialValue: this.coreForm.getRawValue() },
  );

  /** The loaded or saved core settings determine which changes require a restart. */
  private readonly coreBaseline = signal<ReturnType<typeof this.coreBody> | null>(null);

  /** The core fields edited since the last load or save, the body of the next core `PATCH`. */
  readonly coreChanges = computed(() => {
    const baseline = this.coreBaseline();
    return baseline === null ? {} : changedFields(baseline, this.coreBody(this.coreFormValue()));
  });

  /** Whether any core field was edited since the last load or save. */
  readonly coreHasChanges = computed(() => hasChangedFields(this.coreChanges()));

  readonly protocolForm = this.formBuilder.group({
    enable: [true],
    serverPort: [67, [Validators.required, Validators.min(1), Validators.max(65535)]],
    clientPort: [68, [Validators.required, Validators.min(1), Validators.max(65535)]],
  });

  readonly dhcpv6ProtocolForm = this.formBuilder.group({
    enable: [false],
    serverPort: [547, [Validators.required, Validators.min(1), Validators.max(65535)]],
    clientPort: [546, [Validators.required, Validators.min(1), Validators.max(65535)]],
  });

  readonly relayForm = this.formBuilder.group({
    enable: [false],
    upstreamServerAddresses: [''],
    upstreamServerPort: [67, [Validators.required, Validators.min(1), Validators.max(65535)]],
    relayAgentAddress: [''],
    relayAgentCircuitId: ['', relayAgentIdValidators],
    relayAgentRemoteId: ['', relayAgentIdValidators],
  });

  readonly dhcpv6RelayForm = this.formBuilder.group({
    enable: [false],
    upstreamServerAddresses: [''],
    upstreamServerPort: [547, [Validators.required, Validators.min(1), Validators.max(65535)]],
    relayLinkAddress: [''],
    interfaceId: [''],
  });

  readonly tftpForm = this.formBuilder.group({
    enable: [false],
    port: [69, [Validators.required, Validators.min(1), Validators.max(65535)]],
    rootDirectory: [''],
    retransmitTimeoutSeconds: [2, [Validators.required, Validators.min(0.1)]],
    maxRetransmissions: [5, [Validators.required, Validators.min(1)]],
    maxConcurrentTransfers: [50, [Validators.required, Validators.min(1)]],
  });

  readonly raProtocolForm = this.formBuilder.group({
    enable: [false],
    minRouterAdvertisementInterval: ['00:03:18', [Validators.required]],
    maxRouterAdvertisementInterval: ['00:10:00', [Validators.required]],
  });

  readonly raForm = this.formBuilder.group({
    managedAddressConfiguration: [false],
    otherConfiguration: [false],
    routerLifetime: ['00:00:00', [Validators.required]],
    currentHopLimit: [64, [Validators.required, Validators.min(0), Validators.max(255)]],
    reachableTime: ['00:00:00', [Validators.required]],
    retransTimer: ['00:00:00', [Validators.required]],
    linkMtu: this.formBuilder.control<number | null>(null, [Validators.min(1280)]),
    recursiveDnsServers: ['', [maxRecursiveDnsServersValidator]],
    recursiveDnsServerLifetime: ['00:30:00', [Validators.required]],
    dnsSearchListDomains: [''],
    dnsSearchListLifetime: ['00:30:00', [Validators.required]],
    prefixes: this.buildPrefixList([]),
    routes: this.formBuilder.array<RaRouteFormGroup>([]),
    interfaceOverrides: this.formBuilder.array<RaInterfaceOverrideFormGroup>([]),
  });

  private readonly raFormValue = toSignal(
    this.raForm.valueChanges.pipe(map(() => this.raForm.getRawValue())),
    { initialValue: this.raForm.getRawValue() },
  );

  /** Only submitted changes should enable Save, even when an operator undoes a prefix edit. */
  readonly raHasChanges = computed(() => {
    const baseline = this.raBaseline();
    return (
      baseline !== null &&
      hasChangedFields(changedFields(baseline, this.raBody(this.raFormValue())))
    );
  });

  /** The advertised prefixes shared by interfaces without a local list. */
  get prefixes(): FormArray<RaPrefixFormGroup> {
    return this.raForm.controls.prefixes;
  }

  /** This helper adds an editable prefix with the same defaults as the server. */
  addPrefix(list: FormArray<RaPrefixFormGroup>): void {
    list.push(this.buildPrefixGroup({}));
  }

  /** This helper removes a prefix from its shared or per-interface list. */
  removePrefix(list: FormArray<RaPrefixFormGroup>, index: number): void {
    list.removeAt(index);
  }

  /** Returns the server or client message for a field in a prefix row. */
  prefixFieldError(
    list: FormArray<RaPrefixFormGroup>,
    index: number,
    path: string,
    field: keyof RaPrefixFormGroup['controls'],
  ): string | null {
    const server = this.raPrefixServerError();
    if (server?.path === `${path}[${index}].${field}`) return server.message;
    const row = list.at(index);
    if (
      field === 'prefix' &&
      (list.errors?.['duplicateIndices'] as number[] | undefined)?.includes(index)
    ) {
      return 'This prefix already appears in this list.';
    }
    return row.errors?.[field] ?? null;
  }

  /** This handler resolves the pending save when the confirmation dialog closes. */
  onPrefixConfirmationResolved(confirmed: boolean): void {
    this.prefixConfirmationVisible.set(false);
    this.resolvePrefixConfirmation?.(confirmed);
    this.resolvePrefixConfirmation = null;
  }

  private buildPrefixGroup(prefix: DhcpRaPrefixDetail): RaPrefixFormGroup {
    return this.formBuilder.group(
      {
        prefix: [prefix.prefix ?? ''],
        prefixLength: [prefix.prefixLength ?? 64],
        onLink: [prefix.onLink ?? true],
        autonomous: [prefix.autonomous ?? true],
        validLifetime: [prefix.validLifetime ?? '30.00:00:00'],
        preferredLifetime: [prefix.preferredLifetime ?? '7.00:00:00'],
      },
      { validators: validateRaPrefix },
    );
  }

  private buildPrefixList(prefixes: DhcpRaPrefixDetail[]): FormArray<RaPrefixFormGroup> {
    return this.formBuilder.array(
      prefixes.map((prefix) => this.buildPrefixGroup(prefix)),
      {
        validators: validateRaPrefixList,
      },
    );
  }

  /** The advertised route (RFC 4191) rows. */
  get routes() {
    return this.raForm.controls.routes;
  }

  /** The per-interface override rows. */
  get interfaceOverrides() {
    return this.raForm.controls.interfaceOverrides;
  }

  /** Reports writable settings edits to the navigation and tab-close prompts. */
  readonly hasUnsavedSettings = trackUnsavedSettings(
    'dhcpsettings:write',
    () => this.coreHasChanges() || this.raHasChanges(),
  );

  ngOnInit(): void {
    this.raForm.valueChanges.subscribe(() => this.raPrefixServerError.set(null));
    void this.loadAll();
  }

  /** This method appends an empty advertised-route row. */
  addRoute(): void {
    this.routes.push(this.buildRouteGroup(null));
  }

  /** This method removes the advertised-route row at the given index. */
  removeRoute(index: number): void {
    this.routes.removeAt(index);
  }

  /**
   * This method builds one route row from a loaded `DhcpRaRouteDetail`, or with the defaults of
   * `RaAdvertisedRouteOptions` (Medium preference, 30-minute lifetime) for a new row.
   */
  private buildRouteGroup(route: DhcpRaRouteDetail | null): RaRouteFormGroup {
    return this.formBuilder.group({
      prefix: [route?.prefix ?? ''],
      prefixLength: [
        route?.prefixLength ?? 64,
        [Validators.required, Validators.min(0), Validators.max(128)],
      ],
      preference: [route?.preference ?? RaRoutePreferenceEnum.Medium],
      routeLifetime: [route?.routeLifetime ?? '00:30:00', [Validators.required]],
    });
  }

  /** This method appends an empty interface override row. */
  addInterfaceOverride(): void {
    this.interfaceOverrides.push(this.buildInterfaceOverrideGroup(null));
  }

  /** This method removes the interface override row at the given index. */
  removeInterfaceOverride(index: number): void {
    this.interfaceOverrides.removeAt(index);
  }

  /**
   * This method builds one interface override row from a loaded `DhcpRaInterfaceOverrideDetail`, or
   * blank for a new row, so every field inherits the global value until set.
   */
  private buildInterfaceOverrideGroup(
    override: DhcpRaInterfaceOverrideDetail | null,
  ): RaInterfaceOverrideFormGroup {
    const group = this.formBuilder.group({
      interfaceName: [override?.interfaceName ?? '', [Validators.required]],
      exclude: [override?.exclude ?? false],
      managedAddressConfiguration: [
        triStateBooleanToSelectValue(override?.managedAddressConfiguration),
      ],
      otherConfiguration: [triStateBooleanToSelectValue(override?.otherConfiguration)],
      routerLifetime: [override?.routerLifetime ?? ''],
      currentHopLimit: [override?.currentHopLimit != null ? String(override.currentHopLimit) : ''],
      reachableTime: [override?.reachableTime ?? ''],
      retransTimer: [override?.retransTimer ?? ''],
      linkMtu: [override?.linkMtu != null ? String(override.linkMtu) : '', [Validators.min(1280)]],
      recursiveDnsServers: [
        joinLines(override?.recursiveDnsServers),
        [maxRecursiveDnsServersValidator],
      ],
      recursiveDnsServerLifetime: [override?.recursiveDnsServerLifetime ?? ''],
      dnsSearchListDomains: [joinLines(override?.dnsSearchListDomains)],
      dnsSearchListLifetime: [override?.dnsSearchListLifetime ?? ''],
      useLocalPrefixes: [override?.prefixes != null],
      prefixes: this.buildPrefixList(override?.prefixes ?? []),
    });
    const { useLocalPrefixes, prefixes } = group.controls;
    if (!useLocalPrefixes.value) prefixes.disable();
    useLocalPrefixes.valueChanges.subscribe((local) => {
      if (local) prefixes.enable();
      else prefixes.disable();
    });
    return group;
  }

  /**
   * This method turns the core form's value into the shape of the `PATCH` body. A blank server
   * identifier is `null`, which clears the setting.
   */
  private coreBody(value: ReturnType<typeof this.coreForm.getRawValue>) {
    return {
      serverIdentifierAddress: value.serverIdentifierAddress || null,
      enableAddressConflictDetection: value.enableAddressConflictDetection,
      addressConflictProbeTimeout: value.addressConflictProbeTimeout.trim(),
      offerHoldDuration: value.offerHoldDuration,
      declinedAddressQuarantineDuration: value.declinedAddressQuarantineDuration,
      leaseExpirySweepInterval: value.leaseExpirySweepInterval,
    };
  }

  /**
   * This method PATCHes the changed core fields only, so the note names what those fields need
   * (hot-reloaded sweep interval, restart, or both).
   */
  async saveCore(): Promise<void> {
    if (this.coreForm.invalid || this.coreSubmitting() || !this.coreHasChanges()) return;

    this.coreSubmitting.set(true);
    this.coreErrorMessage.set(null);

    const saved = this.coreBody(this.coreForm.getRawValue());

    try {
      const result = await firstValueFrom(
        this.dhcpSettingsApi.apiDhcpSettingsCorePatch({ body: this.coreChanges() }),
      );
      this.coreBaseline.set(saved);
      this.notification.success(result.note ?? 'Core DHCP settings saved.');
    } catch (error) {
      this.coreErrorMessage.set(extractErrorMessage(error, 'Could not save core DHCP settings.'));
    } finally {
      this.coreSubmitting.set(false);
    }
  }

  /** This method PATCHes the DHCPv4 protocol settings (enable and ports). */
  async saveProtocol(): Promise<void> {
    if (this.protocolForm.invalid || this.protocolSubmitting()) return;

    this.protocolSubmitting.set(true);
    this.protocolErrorMessage.set(null);

    try {
      const result = await firstValueFrom(
        this.dhcpSettingsApi.apiDhcpSettingsProtocolPatch({
          body: this.protocolForm.getRawValue(),
        }),
      );
      this.notification.success(result.note ?? 'DHCPv4 protocol settings saved.');
    } catch (error) {
      this.protocolErrorMessage.set(
        extractErrorMessage(error, 'Could not save DHCPv4 protocol settings.'),
      );
    } finally {
      this.protocolSubmitting.set(false);
    }
  }

  /** This method PATCHes the DHCPv6 protocol settings (enable and ports). */
  async saveDhcpv6Protocol(): Promise<void> {
    if (this.dhcpv6ProtocolForm.invalid || this.dhcpv6ProtocolSubmitting()) return;

    this.dhcpv6ProtocolSubmitting.set(true);
    this.dhcpv6ProtocolErrorMessage.set(null);

    try {
      const result = await firstValueFrom(
        this.dhcpSettingsApi.apiDhcpSettingsDhcpv6ProtocolPatch({
          body: this.dhcpv6ProtocolForm.getRawValue(),
        }),
      );
      this.notification.success(result.note ?? 'DHCPv6 protocol settings saved.');
    } catch (error) {
      this.dhcpv6ProtocolErrorMessage.set(
        extractErrorMessage(error, 'Could not save DHCPv6 protocol settings.'),
      );
    } finally {
      this.dhcpv6ProtocolSubmitting.set(false);
    }
  }

  /** This method PATCHes the DHCPv4 relay agent settings. */
  async saveRelay(): Promise<void> {
    if (this.relayForm.invalid || this.relaySubmitting()) return;

    this.relaySubmitting.set(true);
    this.relayErrorMessage.set(null);

    const value = this.relayForm.getRawValue();

    try {
      const result = await firstValueFrom(
        this.dhcpSettingsApi.apiDhcpSettingsRelayPatch({
          body: {
            enable: value.enable,
            upstreamServerAddresses: splitLines(value.upstreamServerAddresses),
            upstreamServerPort: value.upstreamServerPort,
            relayAgentAddress: value.relayAgentAddress || null,
            relayAgentCircuitId: value.relayAgentCircuitId || null,
            relayAgentRemoteId: value.relayAgentRemoteId || null,
          },
        }),
      );
      this.notification.success(result.note ?? 'DHCPv4 relay settings saved.');
    } catch (error) {
      this.relayErrorMessage.set(
        extractErrorMessage(error, 'Could not save DHCPv4 relay settings.'),
      );
    } finally {
      this.relaySubmitting.set(false);
    }
  }

  /** This method PATCHes the RFC 9915 DHCPv6 relay agent settings. */
  async saveDhcpv6Relay(): Promise<void> {
    if (this.dhcpv6RelayForm.invalid || this.dhcpv6RelaySubmitting()) return;

    this.dhcpv6RelaySubmitting.set(true);
    this.dhcpv6RelayErrorMessage.set(null);

    const value = this.dhcpv6RelayForm.getRawValue();

    try {
      const result = await firstValueFrom(
        this.dhcpSettingsApi.apiDhcpSettingsDhcpv6RelayPatch({
          body: {
            enable: value.enable,
            upstreamServerAddresses: splitLines(value.upstreamServerAddresses),
            upstreamServerPort: value.upstreamServerPort,
            relayLinkAddress: value.relayLinkAddress || null,
            interfaceId: value.interfaceId || null,
          },
        }),
      );
      this.notification.success(result.note ?? 'DHCPv6 relay settings saved.');
    } catch (error) {
      this.dhcpv6RelayErrorMessage.set(
        extractErrorMessage(error, 'Could not save DHCPv6 relay settings.'),
      );
    } finally {
      this.dhcpv6RelaySubmitting.set(false);
    }
  }

  /** This method PATCHes the bundled read-only TFTP server settings. */
  async saveTftp(): Promise<void> {
    if (this.tftpForm.invalid || this.tftpSubmitting()) return;

    this.tftpSubmitting.set(true);
    this.tftpErrorMessage.set(null);

    try {
      const result = await firstValueFrom(
        this.dhcpSettingsApi.apiDhcpSettingsTftpPatch({
          body: this.tftpForm.getRawValue(),
        }),
      );
      this.notification.success(result.note ?? 'TFTP server settings saved.');
    } catch (error) {
      this.tftpErrorMessage.set(extractErrorMessage(error, 'Could not save TFTP server settings.'));
    } finally {
      this.tftpSubmitting.set(false);
    }
  }

  /** This method PATCHes the Router Advertisement enable flag and timing. */
  async saveRaProtocol(): Promise<void> {
    if (this.raProtocolForm.invalid || this.raProtocolSubmitting()) return;

    this.raProtocolSubmitting.set(true);
    this.raProtocolErrorMessage.set(null);

    try {
      const result = await firstValueFrom(
        this.dhcpSettingsApi.apiDhcpSettingsRaProtocolPatch({
          body: this.raProtocolForm.getRawValue(),
        }),
      );
      this.notification.success(result.note ?? 'Router Advertisement protocol settings saved.');
    } catch (error) {
      this.raProtocolErrorMessage.set(
        extractErrorMessage(error, 'Could not save Router Advertisement protocol settings.'),
      );
    } finally {
      this.raProtocolSubmitting.set(false);
    }
  }

  /** Builds the merge-patch representation of the Router Advertisement content form. */
  private raBody(value: ReturnType<typeof this.raForm.getRawValue>) {
    return {
      managedAddressConfiguration: value.managedAddressConfiguration,
      otherConfiguration: value.otherConfiguration,
      routerLifetime: value.routerLifetime,
      currentHopLimit: value.currentHopLimit,
      reachableTime: value.reachableTime,
      retransTimer: value.retransTimer,
      linkMtu: value.linkMtu,
      recursiveDnsServers: splitLines(value.recursiveDnsServers),
      recursiveDnsServerLifetime: value.recursiveDnsServerLifetime,
      dnsSearchListDomains: splitLines(value.dnsSearchListDomains),
      dnsSearchListLifetime: value.dnsSearchListLifetime,
      prefixes: value.prefixes.map((prefix) => ({ ...prefix, prefix: prefix.prefix.trim() })),
      routes: value.routes.map((route) => ({
        prefix: route.prefix || null,
        prefixLength: route.prefixLength,
        preference: route.preference,
        routeLifetime: route.routeLifetime,
      })),
      interfaceOverrides: value.interfaceOverrides.map((override) => ({
        interfaceName: override.interfaceName,
        ...(override.useLocalPrefixes && {
          prefixes: override.prefixes.map((prefix) => ({
            ...prefix,
            prefix: prefix.prefix.trim(),
          })),
        }),
        exclude: override.exclude,
        managedAddressConfiguration: parseOptionalTriStateBoolean(
          override.managedAddressConfiguration,
        ),
        otherConfiguration: parseOptionalTriStateBoolean(override.otherConfiguration),
        routerLifetime: parseOptionalText(override.routerLifetime),
        currentHopLimit: parseOptionalNumber(override.currentHopLimit),
        reachableTime: parseOptionalText(override.reachableTime),
        retransTimer: parseOptionalText(override.retransTimer),
        linkMtu: parseOptionalNumber(override.linkMtu),
        recursiveDnsServers: parseOptionalLines(override.recursiveDnsServers),
        recursiveDnsServerLifetime: parseOptionalText(override.recursiveDnsServerLifetime),
        dnsSearchListDomains: parseOptionalLines(override.dnsSearchListDomains),
        dnsSearchListLifetime: parseOptionalText(override.dnsSearchListLifetime),
      })),
    };
  }

  /** Saves changed RA fields after confirming any shared or per-interface prefix change. */
  async saveRa(): Promise<void> {
    const baseline = this.raBaseline();
    if (this.raForm.invalid || this.raSubmitting() || baseline === null) return;
    const current = this.raBody(this.raForm.getRawValue());
    const changes = changedFields(baseline, current);
    if (!hasChangedFields(changes)) return;

    const localPrefixes = (body: ReturnType<DhcpSettingsComponent['raBody']>) => ({
      overrides: body.interfaceOverrides.flatMap((entry) =>
        entry.prefixes === undefined
          ? []
          : [{ interfaceName: entry.interfaceName, prefixes: entry.prefixes }],
      ),
    });
    const prefixesChanged =
      changes.prefixes !== undefined ||
      hasChangedFields(changedFields(localPrefixes(baseline), localPrefixes(current)));

    this.raSubmitting.set(true);
    this.raErrorMessage.set(null);
    this.raPrefixServerError.set(null);

    try {
      if (prefixesChanged) {
        const confirmed = await new Promise<boolean>((resolve) => {
          this.resolvePrefixConfirmation = resolve;
          this.prefixConfirmationVisible.set(true);
        });
        if (!confirmed) return;
      }

      const result = await firstValueFrom(
        this.dhcpSettingsApi.apiDhcpSettingsRaPatch({ body: changes }),
      );
      this.raBaseline.set(current);
      this.notification.success(result.note ?? 'Router Advertisement content settings saved.');
    } catch (error) {
      const message = extractErrorMessage(
        error,
        'Could not save Router Advertisement content settings.',
      );
      const field =
        error instanceof HttpErrorResponse && error.status === 400
          ? /'((?:interfaceOverrides\[\d+\]\.)?prefixes\[\d+\]\.(?:prefix|prefixLength|validLifetime|preferredLifetime|onLink|autonomous))'/.exec(
              message,
            )
          : null;
      if (field) this.raPrefixServerError.set({ path: field[1], message });
      else this.raErrorMessage.set(message);
    } finally {
      this.raSubmitting.set(false);
    }
  }

  private async loadAll(): Promise<void> {
    this.loading.set(true);
    this.loadErrorMessage.set(null);

    try {
      const [core, protocol, dhcpv6Protocol, relay, dhcpv6Relay, tftp, raProtocol, ra] =
        await Promise.all([
          firstValueFrom(this.dhcpSettingsApi.apiDhcpSettingsCoreGet()),
          firstValueFrom(this.dhcpSettingsApi.apiDhcpSettingsProtocolGet()),
          firstValueFrom(this.dhcpSettingsApi.apiDhcpSettingsDhcpv6ProtocolGet()),
          firstValueFrom(this.dhcpSettingsApi.apiDhcpSettingsRelayGet()),
          firstValueFrom(this.dhcpSettingsApi.apiDhcpSettingsDhcpv6RelayGet()),
          firstValueFrom(this.dhcpSettingsApi.apiDhcpSettingsTftpGet()),
          firstValueFrom(this.dhcpSettingsApi.apiDhcpSettingsRaProtocolGet()),
          firstValueFrom(this.dhcpSettingsApi.apiDhcpSettingsRaGet()),
        ]);

      this.coreForm.patchValue({
        serverIdentifierAddress: core.serverIdentifierAddress ?? '',
        enableAddressConflictDetection: core.enableAddressConflictDetection ?? true,
        addressConflictProbeTimeout: core.addressConflictProbeTimeout ?? '00:00:00.500',
        offerHoldDuration: core.offerHoldDuration ?? '00:02:00',
        declinedAddressQuarantineDuration: core.declinedAddressQuarantineDuration ?? '00:15:00',
        leaseExpirySweepInterval: core.leaseExpirySweepInterval ?? '00:01:00',
      });
      this.coreBaseline.set(this.coreBody(this.coreForm.getRawValue()));

      this.protocolForm.patchValue({
        enable: protocol.enable ?? true,
        serverPort: protocol.serverPort ?? 67,
        clientPort: protocol.clientPort ?? 68,
      });

      this.dhcpv6ProtocolForm.patchValue({
        enable: dhcpv6Protocol.enable ?? false,
        serverPort: dhcpv6Protocol.serverPort ?? 547,
        clientPort: dhcpv6Protocol.clientPort ?? 546,
      });

      this.relayForm.patchValue({
        enable: relay.enable ?? false,
        upstreamServerAddresses: joinLines(relay.upstreamServerAddresses),
        upstreamServerPort: relay.upstreamServerPort ?? 67,
        relayAgentAddress: relay.relayAgentAddress ?? '',
        relayAgentCircuitId: relay.relayAgentCircuitId ?? '',
        relayAgentRemoteId: relay.relayAgentRemoteId ?? '',
      });

      this.dhcpv6RelayForm.patchValue({
        enable: dhcpv6Relay.enable ?? false,
        upstreamServerAddresses: joinLines(dhcpv6Relay.upstreamServerAddresses),
        upstreamServerPort: dhcpv6Relay.upstreamServerPort ?? 547,
        relayLinkAddress: dhcpv6Relay.relayLinkAddress ?? '',
        interfaceId: dhcpv6Relay.interfaceId ?? '',
      });

      this.tftpForm.patchValue({
        enable: tftp.enable ?? false,
        port: tftp.port ?? 69,
        rootDirectory: tftp.rootDirectory ?? '',
        retransmitTimeoutSeconds: tftp.retransmitTimeoutSeconds ?? 2,
        maxRetransmissions: tftp.maxRetransmissions ?? 5,
        maxConcurrentTransfers: tftp.maxConcurrentTransfers ?? 50,
      });

      this.raProtocolForm.patchValue({
        enable: raProtocol.enable ?? false,
        minRouterAdvertisementInterval: raProtocol.minRouterAdvertisementInterval ?? '00:03:18',
        maxRouterAdvertisementInterval: raProtocol.maxRouterAdvertisementInterval ?? '00:10:00',
      });

      this.raForm.patchValue({
        managedAddressConfiguration: ra.managedAddressConfiguration ?? false,
        otherConfiguration: ra.otherConfiguration ?? false,
        routerLifetime: ra.routerLifetime ?? '00:00:00',
        currentHopLimit: ra.currentHopLimit ?? 64,
        reachableTime: ra.reachableTime ?? '00:00:00',
        retransTimer: ra.retransTimer ?? '00:00:00',
        linkMtu: ra.linkMtu ?? null,
        recursiveDnsServers: joinLines(ra.recursiveDnsServers),
        recursiveDnsServerLifetime: ra.recursiveDnsServerLifetime ?? '00:30:00',
        dnsSearchListDomains: joinLines(ra.dnsSearchListDomains),
        dnsSearchListLifetime: ra.dnsSearchListLifetime ?? '00:30:00',
      });

      this.prefixes.clear();
      for (const prefix of ra.prefixes ?? []) this.prefixes.push(this.buildPrefixGroup(prefix));

      this.routes.clear();
      for (const route of ra.routes ?? []) this.routes.push(this.buildRouteGroup(route));

      this.interfaceOverrides.clear();
      for (const override of ra.interfaceOverrides ?? [])
        this.interfaceOverrides.push(this.buildInterfaceOverrideGroup(override));
      this.raBaseline.set(this.raBody(this.raForm.getRawValue()));
    } catch (error) {
      this.loadErrorMessage.set(extractErrorMessage(error, 'Could not load DHCP settings.'));
    } finally {
      this.loading.set(false);
    }
  }
}
