import { DatePipe } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  OnInit,
  computed,
  inject,
  signal,
} from '@angular/core';
import {
  AbstractControl,
  NonNullableFormBuilder,
  ReactiveFormsModule,
  ValidationErrors,
  Validators,
} from '@angular/forms';
import {
  AlertComponent,
  ButtonDirective,
  CardBodyComponent,
  CardComponent,
  CardHeaderComponent,
  FormControlDirective,
  FormLabelDirective,
  FormTextDirective,
  SpinnerComponent,
  TableDirective,
} from '@coreui/angular';
import { toSignal } from '@angular/core/rxjs-interop';
import { firstValueFrom, map } from 'rxjs';
import {
  HostsFileStatus,
  HostsFilesSettingsDetail,
  HostsFilesSettingsService,
} from '../../../api-client-legacy';
import { AuthService } from '../../../core/auth/auth.service';
import { extractErrorMessage } from '../../../shared/http-error/http-error.util';
import { NotificationService } from '../../../shared/notification/notification.service';
import { trackUnsavedSettings } from '../../../shared/unsaved-settings/track-unsaved-settings';
import {
  changedFields,
  hasChangedFields,
} from '../../../shared/settings-patch/changed-fields.util';

/** Checks the common absolute path forms. The API validates paths for the server's platform. */
const ABSOLUTE_PATH = /^(?:\/|[A-Za-z]:[/\\]|\\\\[^\\/]+[/\\][^\\/]+)/;

/** Accepts DNS host labels with an optional final root dot. */
const DOMAIN =
  /^(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)*[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.?$/i;

/** Matches the invariant form the settings API uses for a .NET TimeSpan. */
const TIME_SPAN = /^(?:(\d+)\.)?([01]?\d|2[0-3]):([0-5]\d):([0-5]\d)(?:\.(\d{1,7}))?$/;

/** Enforces the poll interval bounds of one second to one day. */
function validatePollInterval(control: AbstractControl<string>): ValidationErrors | null {
  const match = TIME_SPAN.exec(control.value);
  if (!match) return { pollInterval: true };

  const seconds =
    Number(match[1] ?? 0) * 86_400 +
    Number(match[2]) * 3_600 +
    Number(match[3]) * 60 +
    Number(match[4]) +
    Number('0.' + (match[5] ?? '0'));
  return seconds >= 1 && seconds <= 86_400 ? null : { pollInterval: true };
}

/** Ensures TTL is a whole number of seconds. Range checks are declared on its control. */
function validateWholeNumber(control: AbstractControl<number>): ValidationErrors | null {
  return Number.isInteger(control.value) ? null : { wholeNumber: true };
}

/** Edits this node's ordered hosts-file paths and shows their load status at /settings/hosts-files. */
@Component({
  selector: 'app-hosts-files-settings',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    DatePipe,
    ReactiveFormsModule,
    AlertComponent,
    ButtonDirective,
    CardBodyComponent,
    CardComponent,
    CardHeaderComponent,
    FormControlDirective,
    FormLabelDirective,
    FormTextDirective,
    SpinnerComponent,
    TableDirective,
  ],
  templateUrl: './hosts-files-settings.component.html',
  styleUrl: './hosts-files-settings.component.scss',
})
export class HostsFilesSettingsComponent implements OnInit {
  private readonly api = inject(HostsFilesSettingsService);
  private readonly notification = inject(NotificationService);
  private readonly formBuilder = inject(NonNullableFormBuilder);
  private readonly baseline = signal<HostsFilesSettingsDetail | null>(null);
  private statusRequest = 0;

  protected readonly canWrite = inject(AuthService).hasPermission('hostsfilessettings:write');
  protected readonly maximumPaths = 32;
  readonly loading = signal(true);
  readonly saving = signal(false);
  readonly errorMessage = signal<string | null>(null);
  readonly statusLoading = signal(true);
  readonly statusError = signal<string | null>(null);
  readonly status = signal<HostsFileStatus[]>([]);
  readonly loaded = signal(false);

  readonly form = this.formBuilder.group({
    paths: this.formBuilder.array<string>([]),
    expandDomain: ['', [Validators.maxLength(254), Validators.pattern(DOMAIN)]],
    timeToLiveSeconds: [
      60,
      [Validators.required, Validators.min(1), Validators.max(86_400), validateWholeNumber],
    ],
    pollInterval: ['00:00:30', [validatePollInterval]],
  });

  private readonly formValue = toSignal(
    this.form.valueChanges.pipe(map(() => this.form.getRawValue())),
    {
      initialValue: this.form.getRawValue(),
    },
  );

  private readonly hasChanges = computed(() => {
    const baseline = this.baseline();
    return baseline !== null && hasChangedFields(changedFields(baseline, this.formValue()));
  });

  get paths() {
    return this.form.controls.paths;
  }

  /** Reports writable settings edits to the navigation and tab-close prompts. */
  readonly hasUnsavedSettings = trackUnsavedSettings('hostsfilessettings:write', this.hasChanges);

  ngOnInit(): void {
    void this.load();
    void this.refreshStatus();
  }

  /** Keeps a distinct form control for each path through additions, moves and removals. */
  addPath(path = ''): void {
    if (!this.canWrite || this.saving() || this.paths.length >= this.maximumPaths) return;
    this.paths.push(
      this.formBuilder.control(path, [Validators.required, Validators.pattern(ABSOLUTE_PATH)]),
    );
  }

  /** Drops a path and lets the next save replace the configured list. */
  removePath(index: number): void {
    if (!this.canWrite || this.saving()) return;
    this.paths.removeAt(index);
  }

  /** Moves an existing row without swapping the values of its controls. */
  movePath(index: number, offset: -1 | 1): void {
    const destination = index + offset;
    if (!this.canWrite || this.saving() || destination < 0 || destination >= this.paths.length)
      return;
    const path = this.paths.at(index);
    this.paths.removeAt(index);
    this.paths.insert(destination, path);
  }

  /** PATCHes changed settings and requests status after the save succeeds. */
  async save(): Promise<void> {
    const baseline = this.baseline();
    if (!this.canWrite || this.saving() || !baseline) return;
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }

    const settings = this.form.getRawValue();
    const patch = changedFields(baseline, settings);
    if (!hasChangedFields(patch)) return;

    this.saving.set(true);
    this.errorMessage.set(null);
    try {
      const result = await firstValueFrom(
        this.api.apiHostsFilesSettingsPatch({ hostsFilesSettingsPatchRequest: patch }),
      );
      this.baseline.set(settings);
      this.notification.success(result.note ?? 'Hosts file settings saved.');
      await this.refreshStatus();
    } catch (error) {
      this.errorMessage.set(extractErrorMessage(error, 'Could not save hosts file settings.'));
    } finally {
      this.saving.set(false);
    }
  }

  /** Reads the latest loader status without replacing any unsaved edits. */
  async refreshStatus(): Promise<void> {
    const request = ++this.statusRequest;
    this.statusLoading.set(true);
    this.statusError.set(null);
    try {
      const result = await firstValueFrom(this.api.apiHostsFilesSettingsStatusGet());
      if (request === this.statusRequest) this.status.set(result);
    } catch (error) {
      if (request === this.statusRequest) {
        this.statusError.set(extractErrorMessage(error, 'Could not load hosts file status.'));
      }
    } finally {
      if (request === this.statusRequest) this.statusLoading.set(false);
    }
  }

  private async load(): Promise<void> {
    try {
      const settings = await firstValueFrom(this.api.apiHostsFilesSettingsGet());
      this.form.patchValue({
        expandDomain: settings.expandDomain ?? '',
        timeToLiveSeconds: settings.timeToLiveSeconds ?? 60,
        pollInterval: settings.pollInterval ?? '00:00:30',
      });
      for (const path of settings.paths ?? []) {
        this.paths.push(
          this.formBuilder.control(path, [Validators.required, Validators.pattern(ABSOLUTE_PATH)]),
        );
      }
      this.baseline.set(this.form.getRawValue());
      this.loaded.set(true);
    } catch (error) {
      this.errorMessage.set(extractErrorMessage(error, 'Could not load hosts file settings.'));
    } finally {
      this.loading.set(false);
    }
  }
}
