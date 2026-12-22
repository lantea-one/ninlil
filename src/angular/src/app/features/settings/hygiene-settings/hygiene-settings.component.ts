import { Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed, toSignal } from '@angular/core/rxjs-interop';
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
  FormTextDirective,
  SpinnerComponent,
} from '@coreui/angular';
import { exhaustMap, filter, firstValueFrom, map, timeout, timer } from 'rxjs';
import { HygieneSettingsService } from '../../../api-client-legacy';
import { AuthService } from '../../../core/auth/auth.service';
import { extractErrorMessage } from '../../../shared/http-error/http-error.util';
import { NotificationService } from '../../../shared/notification/notification.service';
import { trackUnsavedSettings } from '../../../shared/unsaved-settings/track-unsaved-settings';
import {
  changedFields,
  hasChangedFields,
} from '../../../shared/settings-patch/changed-fields.util';

/** The writable settings the console can include in a merge patch. */
interface HygieneSettingsBody {
  answerPrivateReverseLocally: boolean;
  keepSingleLabelNamesLocal: boolean;
  rebindProtection: boolean;
  localDomain: string;
  rebindProtectionExemptDomains: string[];
}

/** Normalizes the domain spelling the server returns after reloading settings. */
function normalizeDomain(domain: string): string {
  return domain.trim().replace(/\.$/, '').toLowerCase();
}

/**
 * The Home network page reads and updates /api/hygiene-settings. It keeps controls
 * read-only for accounts without hygienesettings:write and checks the effective zone after saving.
 */
@Component({
  selector: 'app-hygiene-settings',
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
    FormTextDirective,
    SpinnerComponent,
  ],
  templateUrl: './hygiene-settings.component.html',
})
export class HygieneSettingsComponent implements OnInit {
  private readonly api = inject(HygieneSettingsService);
  private readonly auth = inject(AuthService);
  private readonly notifications = inject(NotificationService);
  private readonly destroyRef = inject(DestroyRef);

  /** Whether the account may update the settings shown here. */
  readonly canWrite = computed(() => this.auth.hasPermission('hygienesettings:write'));
  /** Whether the first request for effective settings is pending. */
  readonly loading = signal(true);
  /** Whether saving or confirming the local domain is in progress. */
  readonly submitting = signal(false);
  /** Error from the initial load or a failed write. */
  readonly errorMessage = signal<string | null>(null);
  /** Feedback when a saved local domain cannot be confirmed. */
  readonly zoneStatusMessage = signal<string | null>(null);

  /** The editable settings, with one rebind exemption per line. */
  readonly form = inject(NonNullableFormBuilder).group({
    answerPrivateReverseLocally: true,
    keepSingleLabelNamesLocal: true,
    rebindProtection: false,
    localDomain: '',
    rebindProtectionExemptDomains: '',
  });

  private readonly baseline = signal<HygieneSettingsBody | null>(null);
  private readonly hostedZone = signal<{ domain: string; found: boolean } | null>(null);
  private readonly formValue = toSignal(
    this.form.valueChanges.pipe(map(() => this.form.getRawValue())),
    { initialValue: this.form.getRawValue() },
  );
  private readonly changes = computed(() => {
    const baseline = this.baseline();
    if (!baseline) return {};
    const value = this.formValue();
    const current: HygieneSettingsBody = {
      ...value,
      localDomain: value.localDomain.trim(),
      rebindProtectionExemptDomains: value.rebindProtectionExemptDomains
        .split(/\r?\n/)
        .map((domain) => domain.trim())
        .filter(Boolean),
    };
    return changedFields(baseline, current);
  });

  /** Whether the loaded form contains a change to save. */
  readonly hasChanges = computed(() => hasChangedFields(this.changes()));
  /** Shows a warning only for the current domain when its zone status is known. */
  readonly missingHostedZone = computed(() => {
    const status = this.hostedZone();
    return (
      !!status?.domain &&
      !status.found &&
      normalizeDomain(this.formValue().localDomain) === status.domain
    );
  });

  /** Loads the effective settings and enforces read-only access on the controls. */
  /** Reports writable settings edits to the navigation and tab-close prompts. */
  readonly hasUnsavedSettings = trackUnsavedSettings('hygienesettings:write', this.hasChanges);

  ngOnInit(): void {
    if (!this.canWrite()) this.form.disable();
    void this.load();
  }

  /** Writes only changed fields, then confirms the zone for a newly saved local domain. */
  async save(): Promise<void> {
    const changes = this.changes();
    const baseline = this.baseline();
    if (!baseline || !this.canWrite() || this.submitting() || !hasChangedFields(changes)) return;

    this.submitting.set(true);
    this.errorMessage.set(null);
    try {
      const response = await firstValueFrom(
        this.api
          .apiHygieneSettingsPatch({ body: changes })
          .pipe(takeUntilDestroyed(this.destroyRef)),
      );
      this.baseline.set({ ...baseline, ...changes });
      this.notifications.success(response.note ?? 'Home network settings saved.');
      if (changes.localDomain !== undefined) {
        await this.refreshZone(changes.localDomain);
      }
    } catch (error) {
      if (!this.destroyRef.destroyed) {
        this.errorMessage.set(extractErrorMessage(error, 'Could not save home network settings.'));
      }
    } finally {
      this.submitting.set(false);
    }
  }

  private async load(): Promise<void> {
    try {
      const settings = await firstValueFrom(
        this.api.apiHygieneSettingsGet().pipe(takeUntilDestroyed(this.destroyRef)),
      );
      const body: HygieneSettingsBody = {
        answerPrivateReverseLocally: settings.answerPrivateReverseLocally ?? true,
        keepSingleLabelNamesLocal: settings.keepSingleLabelNamesLocal ?? true,
        rebindProtection: settings.rebindProtection ?? false,
        localDomain: settings.localDomain ?? '',
        rebindProtectionExemptDomains: settings.rebindProtectionExemptDomains ?? [],
      };
      this.form.setValue({
        ...body,
        rebindProtectionExemptDomains: body.rebindProtectionExemptDomains.join('\n'),
      });
      this.hostedZone.set({
        domain: normalizeDomain(body.localDomain),
        found: settings.localDomainZoneFound ?? false,
      });
      this.baseline.set(body);
    } catch (error) {
      if (!this.destroyRef.destroyed) {
        this.errorMessage.set(extractErrorMessage(error, 'Could not load home network settings.'));
      }
    } finally {
      this.loading.set(false);
    }
  }

  private async refreshZone(domain: string): Promise<void> {
    this.hostedZone.set(null);
    this.zoneStatusMessage.set(null);
    if (!domain) return;

    const expected = normalizeDomain(domain);
    try {
      // The PATCH writes a file. Wait for GET to reflect the new domain before using its zone flag.
      const settings = await firstValueFrom(
        timer(0, 150).pipe(
          exhaustMap(() => this.api.apiHygieneSettingsGet()),
          filter((current) => normalizeDomain(current.localDomain ?? '') === expected),
          timeout({ first: 3000 }),
          takeUntilDestroyed(this.destroyRef),
        ),
      );
      this.hostedZone.set({ domain: expected, found: settings.localDomainZoneFound ?? false });
    } catch {
      if (!this.destroyRef.destroyed) {
        this.zoneStatusMessage.set(
          'Could not check the hosted zone. Reload this page to try again.',
        );
      }
    }
  }
}
