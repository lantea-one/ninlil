import { Component, DestroyRef, OnInit, computed, effect, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import {
  AlertComponent,
  ButtonDirective,
  CardBodyComponent,
  CardComponent,
  CardHeaderComponent,
  FormControlDirective,
  FormLabelDirective,
} from '@coreui/angular';
import { firstValueFrom, Observable } from 'rxjs';
import { FilteringPauseStatus, FilteringSettingsService } from '../../api-client';
import { AuthService } from '../../core/auth/auth.service';
import { extractErrorMessage } from '../http-error/http-error.util';

/**
 * Pauses local filter lists and query type blocking from the dashboard or Filtering page. The parent enforces
 * `filteringsettings:write`. Operators with read access can load the current pause deadline.
 */
@Component({
  selector: 'app-filtering-pause',
  imports: [
    AlertComponent,
    ButtonDirective,
    CardBodyComponent,
    CardComponent,
    CardHeaderComponent,
    FormControlDirective,
    FormLabelDirective,
    FormsModule,
  ],
  templateUrl: './filtering-pause.component.html',
  styleUrl: './filtering-pause.component.scss',
})
export class FilteringPauseComponent implements OnInit {
  private readonly api = inject(FilteringSettingsService);
  private readonly auth = inject(AuthService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly deadline = signal<number | null | undefined>(undefined);
  private readonly now = signal(Date.now());

  /** Minutes used by the quick pause buttons. */
  readonly presets = [5, 15, 60] as const;
  /** Whether the initial server deadline is still loading. */
  readonly loading = signal(false);
  /** Whether a pause or resume request is pending. */
  readonly submitting = signal(false);
  /** The deadline is unknown before a permitted read or successful change. */
  readonly statusKnown = computed(() => this.deadline() !== undefined);
  /** Whether the operator can fetch the current pause state. */
  readonly canRead = computed(() => this.auth.hasPermission('filteringsettings:read'));
  /** The operator's custom pause duration in minutes. */
  readonly customMinutes = signal<number | null>(null);
  /** Whether the custom duration can be sent to the server. */
  readonly customValid = computed(() => this.validDuration(this.customMinutes()));
  /** The current read or write error. */
  readonly errorMessage = signal<string | null>(null);

  private readonly remainingSeconds = computed(() => {
    const deadline = this.deadline();
    return deadline == null ? 0 : Math.max(0, Math.ceil((deadline - this.now()) / 1000));
  });

  private readonly paused = computed(() => this.remainingSeconds() > 0);

  /** The live countdown, in minutes and seconds, while the server pause is active. */
  readonly countdown = computed(() => {
    const remaining = this.remainingSeconds();
    if (remaining === 0) return null;

    const minutes = Math.floor(remaining / 60);
    const seconds = String(remaining % 60).padStart(2, '0');
    return `${minutes}:${seconds}`;
  });

  constructor() {
    effect((onCleanup) => {
      if (!this.paused()) return;

      const timer = setInterval(() => this.now.set(Date.now()), 1000);
      onCleanup(() => clearInterval(timer));
    });
  }

  ngOnInit(): void {
    if (this.canRead()) void this.load();
  }

  /** Sends a custom or preset duration and displays the deadline returned by the server. */
  pause(minutes: number | null): void {
    if (this.validDuration(minutes)) {
      void this.change(
        () =>
          this.api.apiFilteringSettingsPausePost({
            body: { durationMinutes: minutes },
          }),
        'Could not pause filter lists.',
      );
    }
  }

  /** Clears the pause on this server. */
  resume(): void {
    void this.change(
      () => this.api.apiFilteringSettingsResumePost(),
      'Could not resume filter lists.',
    );
  }

  private validDuration(minutes: number | null): minutes is number {
    return minutes !== null && Number.isInteger(minutes) && minutes >= 1 && minutes <= 1440;
  }

  private async load(): Promise<void> {
    this.loading.set(true);
    try {
      const current = await firstValueFrom(
        this.api.apiFilteringSettingsGet().pipe(takeUntilDestroyed(this.destroyRef)),
      );
      this.updateDeadline(current.pausedUntilUtc);
    } catch (error) {
      this.errorMessage.set(extractErrorMessage(error, 'Could not load the filter list pause.'));
    } finally {
      this.loading.set(false);
    }
  }

  private async change(
    request: () => Observable<FilteringPauseStatus>,
    message: string,
  ): Promise<void> {
    if (this.loading() || this.submitting()) return;

    this.submitting.set(true);
    this.errorMessage.set(null);
    try {
      const current = await firstValueFrom(request().pipe(takeUntilDestroyed(this.destroyRef)));
      this.updateDeadline(current.pausedUntilUtc);
    } catch (error) {
      this.errorMessage.set(extractErrorMessage(error, message));
    } finally {
      this.submitting.set(false);
    }
  }

  private updateDeadline(value: string | null | undefined): void {
    const deadline = value ? Date.parse(value) : null;
    this.now.set(Date.now());
    this.deadline.set(deadline !== null && Number.isNaN(deadline) ? undefined : deadline);
  }
}
