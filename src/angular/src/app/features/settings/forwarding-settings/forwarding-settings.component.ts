import { Component, OnInit, inject, signal } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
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
import { firstValueFrom } from 'rxjs';
import { RouterLink } from '@angular/router';
import { ForwarderFailoverStrategyEnum, ForwardingSettingsService } from '../../../api-client';
import {
  CacheLifetimesComponent,
  cacheLifetime,
  cacheLifetimeOrder,
} from '../cache-lifetimes/cache-lifetimes.component';
import { extractErrorMessage } from '../../../shared/http-error/http-error.util';
import { NotificationService } from '../../../shared/notification/notification.service';
import { IfPermissionDirective } from '../../../shared/if-permission/if-permission.directive';

/**
 * This component is the "Forwarding" settings page (`/settings/forwarding`). It edits
 * `ForwardingOptions` through `GET` and `PATCH /api/forwarding-settings`
 * (`forwardingsettings:read`, `forwardingsettings:write`): whether forwarding is used, how a
 * forwarder is chosen, health checks and timeouts, and the forwarded-answer cache. The upstream
 * addresses are on the Forwarders page; the cache statistics and flush controls are on the
 * Recursive Resolver page, beside the serve-stale setting forwarded answers also follow.
 *
 * <p>Every field is hot-reloaded: `ForwarderQueryResolver` is always registered and reads these
 * options on each query, whatever `Enable` was at startup.
 */
@Component({
  selector: 'app-forwarding-settings',
  imports: [
    CacheLifetimesComponent,
    IfPermissionDirective,
    ReactiveFormsModule,
    RouterLink,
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
  ],
  templateUrl: './forwarding-settings.component.html',
  styleUrl: './forwarding-settings.component.scss',
})
export class ForwardingSettingsComponent implements OnInit {
  private readonly forwardingApi = inject(ForwardingSettingsService);
  private readonly notification = inject(NotificationService);
  private readonly formBuilder = inject(NonNullableFormBuilder);

  /** The failover strategies offered, one per backend enum value. */
  readonly failoverStrategyOptions = [
    {
      value: ForwarderFailoverStrategyEnum.TryInOrder,
      label: 'Try in order',
      description:
        'Ninlil tries forwarders in the configured order until one returns an acceptable reply.',
    },
    {
      value: ForwarderFailoverStrategyEnum.HealthCheckedRoundRobin,
      label: 'Health-checked round robin',
      description: 'Ninlil rotates queries among healthy forwarders.',
    },
    {
      value: ForwarderFailoverStrategyEnum.Parallel,
      label: 'Parallel',
      description:
        'Ninlil sends the same query to every forwarder in the selected set at once. The first acceptable reply wins.',
    },
    {
      value: ForwarderFailoverStrategyEnum.FastestResponse,
      label: 'Fastest response',
      description:
        'Ninlil tries healthy forwarders one at a time, starting with the shortest recent response time. If none are healthy, it tries all forwarders in the selected set.',
    },
  ];

  readonly loading = signal(true);
  readonly submitting = signal(false);
  readonly errorMessage = signal<string | null>(null);

  readonly form = this.formBuilder.group(
    {
      enable: [false],
      failoverStrategy: [
        ForwarderFailoverStrategyEnum.HealthCheckedRoundRobin as ForwarderFailoverStrategyEnum,
      ],
      healthCheckInterval: ['00:00:30', [Validators.required]],
      perForwarderTimeout: ['00:00:03', [Validators.required]],
      enableCache: [true],
      maxCacheEntries: [10_000, [Validators.required, Validators.min(1)]],
      minimumCacheTimeToLive: ['00:00:00', [cacheLifetime]],
      maximumCacheTimeToLive: ['00:00:00', [cacheLifetime]],
      persistCache: [false],
    },
    { validators: cacheLifetimeOrder },
  );

  /** Explain the strategy selected in the form before the operator saves it. */
  get strategyDescription(): string | undefined {
    return this.failoverStrategyOptions.find(
      (option) => option.value === this.form.controls.failoverStrategy.value,
    )?.description;
  }

  ngOnInit(): void {
    void this.loadSettings();
  }

  /** This method PATCHes every field, then shows the backend's note. */
  async save(): Promise<void> {
    if (this.form.invalid || this.submitting()) return;

    this.submitting.set(true);
    this.errorMessage.set(null);

    const value = this.form.getRawValue();

    try {
      const result = await firstValueFrom(
        this.forwardingApi.apiForwardingSettingsPatch({ body: value }),
      );
      this.notification.success(result.note ?? 'Forwarding settings saved.');
    } catch (error) {
      this.errorMessage.set(extractErrorMessage(error, 'Could not save forwarding settings.'));
    } finally {
      this.submitting.set(false);
    }
  }

  private async loadSettings(): Promise<void> {
    this.loading.set(true);
    this.errorMessage.set(null);

    try {
      const settings = await firstValueFrom(this.forwardingApi.apiForwardingSettingsGet());
      this.form.patchValue({
        enable: settings.enable ?? false,
        failoverStrategy:
          settings.failoverStrategy ?? ForwarderFailoverStrategyEnum.HealthCheckedRoundRobin,
        healthCheckInterval: settings.healthCheckInterval ?? '00:00:30',
        perForwarderTimeout: settings.perForwarderTimeout ?? '00:00:03',
        enableCache: settings.enableCache ?? true,
        maxCacheEntries: settings.maxCacheEntries ?? 10_000,
        minimumCacheTimeToLive: settings.minimumCacheTimeToLive ?? '00:00:00',
        maximumCacheTimeToLive: settings.maximumCacheTimeToLive ?? '00:00:00',
        persistCache: settings.persistCache ?? false,
      });
    } catch (error) {
      this.errorMessage.set(extractErrorMessage(error, 'Could not load forwarding settings.'));
    } finally {
      this.loading.set(false);
    }
  }
}
