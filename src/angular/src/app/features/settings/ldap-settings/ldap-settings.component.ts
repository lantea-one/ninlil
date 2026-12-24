import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { NonNullableFormBuilder, ReactiveFormsModule } from '@angular/forms';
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
  SpinnerComponent,
} from '@coreui/angular';
import { firstValueFrom, map } from 'rxjs';
import { LdapSettingsService, RolesService, RoleSummary } from '../../../api-client';
import { AuthService } from '../../../core/auth/auth.service';
import { extractErrorMessage } from '../../../shared/http-error/http-error.util';
import { NotificationService } from '../../../shared/notification/notification.service';
import {
  changedFields,
  hasChangedFields,
} from '../../../shared/settings-patch/changed-fields.util';
import { trackUnsavedSettings } from '../../../shared/unsaved-settings/track-unsaved-settings';

/** One directory group DN and the Ninlil role that direct members receive. */
interface LdapGroupMapping {
  roleId: string;
  groupDn: string;
}

/** Editable settings transmitted to the LDAP settings endpoint. */
interface LdapSettingsBody {
  enable: boolean;
  host: string;
  port: number;
  userDnTemplate: string;
  groupMappings: string[];
}

/** Case-insensitive UUID text accepted by the role selection field. */
const ROLE_ID_PATTERN = /^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/i;
/** Keeps role suggestions responsive without loading the entire collection. */
const ROLE_PAGE_SIZE = 50;
/** Maximum number of group mappings accepted by the LDAP settings endpoint. */
const MAX_MAPPINGS = 100;

/** Splits a stored mapping at its first delimiter because a DN may itself contain a pipe. */
function readMapping(value: string): LdapGroupMapping {
  const delimiter = value.indexOf('|');
  return delimiter === -1
    ? { roleId: value, groupDn: '' }
    : { roleId: value.slice(0, delimiter), groupDn: value.slice(delimiter + 1) };
}

/**
 * Configures directory password sign-in at /settings/ldap through /api/ldap-settings.
 * Operators with ssosettings:read can inspect the connection and role mappings. Only unrestricted
 * administrators with the wildcard can change where Ninlil sends directory passwords.
 */
@Component({
  selector: 'app-ldap-settings',
  imports: [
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
    SpinnerComponent,
  ],
  templateUrl: './ldap-settings.component.html',
  styleUrl: './ldap-settings.component.scss',
})
export class LdapSettingsComponent implements OnInit {
  private readonly ldapApi = inject(LdapSettingsService);
  private readonly rolesApi = inject(RolesService);
  private readonly auth = inject(AuthService);
  private readonly notification = inject(NotificationService);
  private readonly formBuilder = inject(NonNullableFormBuilder);

  readonly loading = signal(true);
  readonly submitting = signal(false);
  readonly errorMessage = signal<string | null>(null);

  /** Only an unrestricted administrator can change the trusted directory and mapped roles. */
  readonly canEdit = computed(
    () =>
      !this.auth.zonesRestricted() &&
      this.auth.hasPermission('*') &&
      this.auth.hasPermission('ssosettings:write'),
  );

  readonly form = this.formBuilder.group({
    enable: false,
    host: '',
    port: 636,
    userDnTemplate: '',
    mappings: this.formBuilder.array([] as ReturnType<typeof this.mapping>[]),
  });

  private readonly formValue = toSignal(
    this.form.valueChanges.pipe(map(() => this.form.getRawValue())),
    { initialValue: this.form.getRawValue() },
  );
  private readonly baseline = signal<LdapSettingsBody | null>(null);

  /** Role suggestions from the pages loaded so far. A role can also be entered by ID. */
  readonly roles = signal<RoleSummary[]>([]);
  readonly rolesLoading = signal(false);
  readonly rolesError = signal(false);
  private readonly nextRoleOffset = signal(0);
  private readonly roleCount = signal<number | null>(null);
  readonly hasMoreRoles = computed(() => {
    const total = this.roleCount();
    return total === null || this.nextRoleOffset() < total;
  });

  readonly maxMappings = MAX_MAPPINGS;

  /** Only send settings the operator changed since the previous successful load or save. */
  readonly changes = computed(() => {
    const baseline = this.baseline();
    return baseline === null ? {} : changedFields(baseline, this.toBody());
  });
  readonly hasChanges = computed(() => hasChangedFields(this.changes()));
  readonly hasUnsavedSettings = trackUnsavedSettings(
    'ssosettings:write',
    () => this.canEdit() && this.hasChanges(),
  );

  /** Explains common mistakes before sending the merged settings to the server. */
  readonly validationError = computed(() => {
    const changes = this.changes();
    // The server accepts a disable-only patch even when existing settings need repair.
    if (changes.enable === false && Object.keys(changes).length === 1) return null;

    const { enable, host, port, userDnTemplate, mappings } = this.formValue();
    if (enable && !host.trim()) return 'Enter the LDAP server host before enabling sign-in.';
    if (host.trim() && (host.trim().length > 253 || /[/\s%[\]@?#]/.test(host.trim()))) {
      return 'Enter a host name or IP address.';
    }
    if (!Number.isInteger(port) || port < 1 || port > 65535) {
      return 'Enter a whole-number port from 1 to 65535.';
    }
    if ((enable || userDnTemplate.trim()) && userDnTemplate.split('{username}').length !== 2) {
      return 'Include {username} once in the user DN template.';
    }
    if (enable && mappings.length === 0) {
      return 'Map at least one directory group before enabling sign-in.';
    }
    if (mappings.length > MAX_MAPPINGS) return 'Use up to 100 group mappings.';
    if (
      mappings.some(
        ({ roleId, groupDn }) =>
          !ROLE_ID_PATTERN.test(roleId.trim()) ||
          roleId.trim() === '00000000-0000-0000-0000-000000000000' ||
          !/^[a-zA-Z][a-zA-Z0-9-]*=.+$/.test(groupDn.trim()),
      )
    ) {
      return 'Enter a group DN and role ID for every mapping.';
    }
    if (
      new Set(this.toBody().groupMappings.map((mapping) => mapping.toLowerCase())).size !==
      mappings.length
    ) {
      return 'Remove duplicate group mappings.';
    }
    return null;
  });

  ngOnInit(): void {
    void this.loadSettings();
    if (this.canEdit() && this.auth.hasPermission('roles:read')) void this.loadRoles();
  }

  private mapping(value: LdapGroupMapping = { roleId: '', groupDn: '' }) {
    return this.formBuilder.group(value);
  }

  private toBody(): LdapSettingsBody {
    const { enable, host, port, userDnTemplate, mappings } = this.formValue();
    return {
      enable,
      host: host.trim(),
      port,
      userDnTemplate: userDnTemplate.trim(),
      groupMappings: mappings.map(({ roleId, groupDn }) => roleId.trim() + '|' + groupDn.trim()),
    };
  }

  private async loadSettings(): Promise<void> {
    try {
      const settings = await firstValueFrom(this.ldapApi.apiLdapSettingsGet());
      this.form.patchValue({
        enable: settings.enable ?? false,
        host: settings.host ?? '',
        port: settings.port ?? 636,
        userDnTemplate: settings.userDnTemplate ?? '',
      });
      for (const row of settings.groupMappings ?? []) {
        this.form.controls.mappings.push(this.mapping(readMapping(row)));
      }
      this.baseline.set(this.toBody());
    } catch (error) {
      this.errorMessage.set(extractErrorMessage(error, 'Could not load LDAP settings.'));
    } finally {
      this.loading.set(false);
    }
  }

  /** Adds one local role and directory group pair for the next save. */
  addMapping(): void {
    const mappings = this.form.controls.mappings;
    if (this.canEdit() && mappings.length < MAX_MAPPINGS && !this.submitting()) {
      mappings.push(this.mapping());
    }
  }

  /** Removes a group assignment from the next settings save. */
  removeMapping(index: number): void {
    if (this.canEdit() && !this.submitting()) this.form.controls.mappings.removeAt(index);
  }

  /** Appends a page of available role names without altering selected IDs or draft rows. */
  async loadRoles(): Promise<void> {
    if (!this.canEdit() || this.rolesLoading() || !this.hasMoreRoles()) return;

    this.rolesLoading.set(true);
    this.rolesError.set(false);
    try {
      const skip = this.nextRoleOffset();
      const page = await firstValueFrom(this.rolesApi.apiRolesGet({ skip, take: ROLE_PAGE_SIZE }));
      const items = page.items ?? [];
      const seen = new Set(this.roles().map((role) => role.id));
      this.roles.update((roles) => [
        ...roles,
        ...items.filter((role) => role.id && !seen.has(role.id)),
      ]);
      this.nextRoleOffset.set(skip + items.length);
      this.roleCount.set(items.length ? (page.totalCount ?? skip + items.length) : skip);
    } catch {
      this.rolesError.set(true);
    } finally {
      this.rolesLoading.set(false);
    }
  }

  /** Saves the edited fields and reports whether the server requires a restart. */
  async save(): Promise<void> {
    if (!this.canEdit() || this.validationError() || !this.hasChanges() || this.submitting())
      return;

    const saved = this.toBody();
    this.submitting.set(true);
    this.errorMessage.set(null);
    try {
      const result = await firstValueFrom(
        this.ldapApi.apiLdapSettingsPatch({ body: this.changes() }),
      );
      this.baseline.set(saved);
      this.notification.success(result.note ?? 'LDAP settings saved.');
    } catch (error) {
      this.errorMessage.set(extractErrorMessage(error, 'Could not save LDAP settings.'));
    } finally {
      this.submitting.set(false);
    }
  }
}
