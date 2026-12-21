import { Component, OnInit, inject, signal } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import {
  AlertComponent,
  ButtonDirective,
  CardBodyComponent,
  CardComponent,
  CardFooterComponent,
  CardHeaderComponent,
  FormControlDirective,
  FormDirective,
  FormLabelDirective,
  FormTextDirective,
  SpinnerComponent,
} from '@coreui/angular';
import { firstValueFrom } from 'rxjs';
import { NotificationDeliverySettingsService } from '../../../api-client';
import { extractErrorMessage } from '../../../shared/http-error/http-error.util';
import { NotificationService } from '../../../shared/notification/notification.service';
import { IfPermissionDirective } from '../../../shared/if-permission/if-permission.directive';

/**
 * This component is the "Notification Delivery" settings page (`/settings/notification-delivery`). It edits
 * `NotificationDeliveryOptions` through `GET` and `PATCH /api/notification-delivery-settings`
 * with `notificationdeliverysettings:read` and `notificationdeliverysettings:write`. The
 * retry delays apply to the next retry. Webhook requests use the new timeout when the
 * HTTP handler is rebuilt.
 */
@Component({
  selector: 'app-notification-delivery-settings',
  imports: [
    IfPermissionDirective,
    ReactiveFormsModule,
    AlertComponent,
    ButtonDirective,
    CardBodyComponent,
    CardComponent,
    CardFooterComponent,
    CardHeaderComponent,
    FormControlDirective,
    FormDirective,
    FormLabelDirective,
    FormTextDirective,
    SpinnerComponent,
  ],
  templateUrl: './notification-delivery-settings.component.html',
  styleUrl: './notification-delivery-settings.component.scss',
})
export class NotificationDeliverySettingsComponent implements OnInit {
  private readonly notificationDeliveryApi = inject(NotificationDeliverySettingsService);
  private readonly notification = inject(NotificationService);
  private readonly formBuilder = inject(NonNullableFormBuilder);

  readonly loading = signal(true);
  readonly submitting = signal(false);
  readonly errorMessage = signal<string | null>(null);

  readonly form = this.formBuilder.group({
    initialRetryDelay: ['00:00:01', [Validators.required]],
    maxRetryDelay: ['00:00:30', [Validators.required]],
    requestTimeout: ['00:00:10', [Validators.required]],
  });

  ngOnInit(): void {
    void this.loadSettings();
  }

  /** This method PATCHes every field, then shows the backend's note. */
  async save(): Promise<void> {
    if (this.form.invalid || this.submitting()) return;

    this.submitting.set(true);
    this.errorMessage.set(null);

    try {
      const result = await firstValueFrom(
        this.notificationDeliveryApi.apiNotificationDeliverySettingsPatch({
          body: this.form.getRawValue(),
        }),
      );
      this.notification.success(result.note ?? 'Notification delivery settings saved.');
    } catch (error) {
      this.errorMessage.set(
        extractErrorMessage(error, 'Could not save notification delivery settings.'),
      );
    } finally {
      this.submitting.set(false);
    }
  }

  private async loadSettings(): Promise<void> {
    this.loading.set(true);
    this.errorMessage.set(null);

    try {
      const settings = await firstValueFrom(
        this.notificationDeliveryApi.apiNotificationDeliverySettingsGet(),
      );
      this.form.patchValue({
        initialRetryDelay: settings.initialRetryDelay ?? '00:00:01',
        maxRetryDelay: settings.maxRetryDelay ?? '00:00:30',
        requestTimeout: settings.requestTimeout ?? '00:00:10',
      });
    } catch (error) {
      this.errorMessage.set(
        extractErrorMessage(error, 'Could not load notification delivery settings.'),
      );
    } finally {
      this.loading.set(false);
    }
  }
}
