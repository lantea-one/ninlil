import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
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
  SpinnerComponent,
} from '@coreui/angular';
import {
  NotificationChannelKindEnum,
  NotificationChannelsService,
  SmtpSettingsService,
  WebhookAuthModeEnum,
} from '../../../api-client';
import { extractErrorMessage } from '../../../shared/http-error/http-error.util';
import { NotificationService } from '../../../shared/notification/notification.service';
import {
  RevealSecretDialogComponent,
  RevealSecretDialogData,
} from '../../../shared/reveal-secret-dialog/reveal-secret-dialog.component';
import {
  WEBHOOK_AUTH_MODE_OPTIONS,
  authCredentialsPayloadIsComplete,
  buildAuthCredentialsPayload,
  credentialFieldsForAuthMode,
  toControlName,
} from '../notification-channel.model';
import { AuthService } from '../../../core/auth/auth.service';
import { groupNotificationEvents } from './notification-event-groups.util';
import { NOTIFICATION_WEBHOOK_PRESETS } from './notification-webhook-presets';

/**
 * Creates or edits webhook and e-mail notification channels. Secret fields are write-only.
 * Create can return credentials and a signing key for a one-time reveal. Test sends use the
 * settings already saved on the server.
 */
@Component({
  selector: 'app-notification-channel-form',
  imports: [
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
    SpinnerComponent,
    RevealSecretDialogComponent,
  ],
  templateUrl: './notification-channel-form.component.html',
  styleUrl: './notification-channel-form.component.scss',
})
export class NotificationChannelFormComponent implements OnInit {
  /** Exposed so the template can find the form control for each credential field. */
  readonly toControlName = toControlName;

  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly channelsApi = inject(NotificationChannelsService);
  private readonly notification = inject(NotificationService);
  private readonly formBuilder = inject(NonNullableFormBuilder);

  private readonly channelId = this.route.snapshot.paramMap.get('id');

  /** Whether this instance is editing an existing subscription rather than creating a new one. */
  readonly isEditMode = this.channelId !== null;

  private readonly eventTypeOptions = signal<string[]>([]);

  /** Groups the event types offered by the server for the form. */
  readonly eventTypeGroups = computed(() => groupNotificationEvents(this.eventTypeOptions()));
  readonly kind = NotificationChannelKindEnum;
  readonly webhookPresets = NOTIFICATION_WEBHOOK_PRESETS;
  readonly selectedPreset = signal<(typeof NOTIFICATION_WEBHOOK_PRESETS)[number] | undefined>(
    undefined,
  );
  readonly targetUrlHint = computed(
    () => this.selectedPreset()?.urlHint ?? 'https://example.com/webhooks/ninlil',
  );
  readonly smtpMissing = signal(false);
  readonly sendingTest = signal(false);
  readonly testMessage = signal<{ text: string; success: boolean } | null>(null);
  readonly loaded = signal(!this.isEditMode);
  readonly selectedKind = signal<NotificationChannelKindEnum>(NotificationChannelKindEnum.Webhook);
  private readonly auth = inject(AuthService);
  private readonly smtpApi = inject(SmtpSettingsService);
  private smtpChecked = false;
  readonly authModeOptions = WEBHOOK_AUTH_MODE_OPTIONS;

  readonly loading = signal(this.isEditMode);
  readonly submitting = signal(false);
  readonly errorMessage = signal<string | null>(null);

  /** Whether the subscription has an HMAC signing secret (edit mode; shown read-only). */
  readonly hasHmacSigningSecret = signal(false);

  /**
   * Whether the auth mode and credential fields are editable: always in create mode, and in edit
   * mode only after {@link startRotatingCredentials}.
   */
  readonly credentialsEditable = signal(!this.isEditMode);

  /** Whether the reveal-once dialog is shown; set after a create that returned at least one secret. */
  readonly revealDialogVisible = signal(false);

  /** The new subscription's secrets, shown once in {@link RevealSecretDialogComponent}. */
  readonly revealDialogData = signal<RevealSecretDialogData | null>(null);

  readonly form = this.formBuilder.group({
    kind: [NotificationChannelKindEnum.Webhook as NotificationChannelKindEnum],
    emailRecipients: [''],
    emailSubjectTemplate: [''],
    emailBodyTemplate: [''],
    payloadTemplate: [''],
    payloadContentType: [''],
    name: ['', [Validators.required, Validators.maxLength(255), Validators.pattern(/\S/)]],
    targetUrl: ['', [Validators.required]],
    eventTypeNames: [[] as string[], [Validators.required]],
    authMode: [WebhookAuthModeEnum.None as WebhookAuthModeEnum],
    bearerToken: [''],
    username: [''],
    password: [''],
    enableHmacSigning: [false],
    hmacSigningSecret: [''],
    maxDeliveryAttempts: [5, [Validators.required, Validators.min(1)]],
    isDisabled: [false],
    comments: [''],
  });

  /** The selected auth mode as a signal (the form's `valueChanges` is not one). */
  readonly selectedAuthMode = signal<WebhookAuthModeEnum>(WebhookAuthModeEnum.None);

  /** The credential fields the selected auth mode needs. */
  readonly credentialFields = computed(() => credentialFieldsForAuthMode(this.selectedAuthMode()));

  constructor() {
    this.form.controls.authMode.valueChanges.subscribe((mode) => this.selectedAuthMode.set(mode));
    this.form.controls.kind.valueChanges.subscribe((kind) => {
      if (!this.isEditMode || !this.loaded()) this.applyKind(kind);
    });
  }

  ngOnInit(): void {
    void this.loadEventTypes();
    if (this.isEditMode) void this.loadExistingChannel();
  }

  /** Loads the server's event catalog for both channel kinds. */
  private async loadEventTypes(): Promise<void> {
    try {
      this.eventTypeOptions.set(
        await firstValueFrom(this.channelsApi.apiNotificationChannelsEventTypesGet()),
      );
    } catch (error) {
      this.errorMessage.set(extractErrorMessage(error, 'Could not load notification event types.'));
    }
  }

  /** Keeps checkbox selections as a single list of event names for validation and saving. */
  updateEventSelection(name: string, selected: boolean): void {
    const control = this.form.controls.eventTypeNames;
    const names = new Set(control.value);
    if (selected) {
      names.add(name);
    } else {
      names.delete(name);
    }
    control.setValue([...names]);
    control.markAsDirty();
    control.markAsTouched();
  }

  private applyKind(kind: NotificationChannelKindEnum): void {
    const email = kind === NotificationChannelKindEnum.Email;
    this.selectedKind.set(kind);
    const controls = this.form.controls;
    controls.targetUrl.setValidators(email ? null : Validators.required);
    for (const control of [
      controls.emailRecipients,
      controls.emailSubjectTemplate,
      controls.emailBodyTemplate,
    ]) {
      control.setValidators(email ? Validators.required : null);
      control.updateValueAndValidity();
    }
    controls.targetUrl.updateValueAndValidity();
    controls.maxDeliveryAttempts.setValidators(
      email
        ? [Validators.required, Validators.min(1), Validators.max(2)]
        : [Validators.required, Validators.min(1)],
    );
    controls.maxDeliveryAttempts.setValue(email ? 2 : 5);
    if (email) void this.checkSmtp();
  }

  private async checkSmtp(): Promise<void> {
    if (this.smtpChecked || !this.auth.hasPermission('smtpsettings:read')) return;
    this.smtpChecked = true;
    try {
      const settings = await firstValueFrom(this.smtpApi.apiSmtpSettingsGet());
      this.smtpMissing.set(!settings.smtpHost?.trim() || !settings.fromAddress?.trim());
    } catch {
      // A failed read cannot establish whether SMTP is configured.
      this.smtpChecked = false;
    }
  }

  /** Fills the JSON template, content type and URL hint for a selected service. */
  applyPreset(name: string): void {
    const preset = this.webhookPresets.find((choice) => choice.name === name);
    this.selectedPreset.set(preset);
    if (!preset) return;
    this.form.patchValue({
      payloadTemplate: JSON.stringify(preset.template, null, 2),
      payloadContentType: 'application/json',
    });
    this.form.markAsDirty();
  }

  /** Sends a test using the saved channel ID. Form values are never passed to the test endpoint. */
  async sendTest(): Promise<void> {
    if (!this.channelId || !this.loaded() || this.submitting() || this.sendingTest()) return;
    this.sendingTest.set(true);
    this.testMessage.set(null);
    try {
      const result = await firstValueFrom(
        this.channelsApi.apiNotificationChannelsIdTestPost({ id: this.channelId }),
      );
      const status = result.statusCode == null ? '' : ` (HTTP ${result.statusCode})`;
      this.testMessage.set({
        text: result.success
          ? `Test notification sent${status}.`
          : `Test notification failed${status}. ${result.errorMessage ?? ''}`.trim(),
        success: result.success === true,
      });
    } catch (error) {
      this.testMessage.set({
        text: extractErrorMessage(error, 'Could not send a test notification.'),
        success: false,
      });
    } finally {
      this.sendingTest.set(false);
    }
  }

  /** This method enables the auth mode and credential fields so the operator can replace the credentials. */
  startRotatingCredentials(): void {
    this.credentialsEditable.set(true);
    this.form.controls.authMode.enable();
    this.form.controls.bearerToken.enable();
    this.form.controls.username.enable();
    this.form.controls.password.enable();
  }

  /**
   * This method creates the subscription (`POST`) or, in edit mode, updates it (`PATCH`),
   * including the auth mode and credentials only when {@link credentialsEditable} is `true`.
   */
  async save(): Promise<void> {
    if (this.form.invalid || !this.loaded() || this.submitting() || this.sendingTest()) return;

    this.submitting.set(true);
    this.errorMessage.set(null);

    const value = this.form.getRawValue();
    const email = this.selectedKind() === NotificationChannelKindEnum.Email;
    const fields = {
      bearerToken: value.bearerToken,
      username: value.username,
      password: value.password,
    };
    const authCredentials = buildAuthCredentialsPayload(value.authMode, fields);
    const updateAuth = !email && this.credentialsEditable();
    const emailRecipients = value.emailRecipients
      .split(/[\n,;]+/)
      .map((item) => item.trim())
      .filter(Boolean);

    try {
      if (email && (emailRecipients.length < 1 || emailRecipients.length > 20)) {
        this.errorMessage.set('Enter between 1 and 20 recipient addresses.');
        return;
      }
      if (
        updateAuth &&
        value.authMode !== WebhookAuthModeEnum.None &&
        !authCredentialsPayloadIsComplete(authCredentials)
      ) {
        this.errorMessage.set(
          this.isEditMode
            ? 'Enter a value for every credential field before rotating.'
            : 'Enter a value for every credential field.',
        );
        return;
      }

      const body = {
        name: value.name,
        eventTypeNames: value.eventTypeNames,
        maxDeliveryAttempts: value.maxDeliveryAttempts,
        isDisabled: value.isDisabled,
        comments: value.comments.trim() ? value.comments : null,
        ...(email
          ? {
              emailRecipients,
              emailSubjectTemplate: value.emailSubjectTemplate,
              emailBodyTemplate: value.emailBodyTemplate,
            }
          : {
              targetUrl: value.targetUrl,
              payloadTemplate: value.payloadTemplate.trim() ? value.payloadTemplate : null,
              payloadContentType: value.payloadContentType.trim() || null,
            }),
        ...(updateAuth
          ? {
              authMode: value.authMode,
              authCredentials: value.authMode === WebhookAuthModeEnum.None ? null : authCredentials,
            }
          : {}),
      };

      if (this.channelId) {
        await firstValueFrom(
          this.channelsApi.apiNotificationChannelsIdPatch({ id: this.channelId, body }),
        );
        this.notification.success('Notification channel saved.');
        await this.router.navigate(['/notification-channels']);
      } else {
        const created = await firstValueFrom(
          this.channelsApi.apiNotificationChannelsPost({
            body: {
              ...body,
              authCredentials: body.authCredentials ?? undefined,
              kind: this.selectedKind(),
              ...(email
                ? {}
                : {
                    enableHmacSigning: value.enableHmacSigning,
                    hmacSigningSecret:
                      value.enableHmacSigning && value.hmacSigningSecret.trim()
                        ? value.hmacSigningSecret
                        : null,
                  }),
            },
          }),
        );

        const secrets = [
          ...(!email ? credentialFieldsForAuthMode(value.authMode) : []).map((field) => ({
            label: field.label,
            value: created.authCredentials?.[field.key] ?? '',
          })),
          ...(created.hmacSigningSecret
            ? [{ label: 'HMAC signing secret', value: created.hmacSigningSecret }]
            : []),
        ];

        if (secrets.length > 0) {
          // Stay on the page until the dialog is closed (onSecretDialogClosed).
          this.revealDialogData.set({
            title: 'Notification channel created',
            message:
              'Copy these values now -- they will never be shown again through this UI. Any ' +
              'auth credentials shown are what this server sends with every outbound delivery ' +
              "request to your target URL, and can be rotated later from this subscription's " +
              'edit page; the HMAC signing secret, if generated, is what your receiver uses to ' +
              'verify the X-Ninlil-Signature header on each delivered payload, and can never be ' +
              'changed after this -- only deleting and recreating the subscription gets a new ' +
              'one.',
            secrets,
          });
          this.revealDialogVisible.set(true);
        } else {
          await this.router.navigate(['/notification-channels']);
        }
      }
    } catch (error) {
      this.errorMessage.set(
        extractErrorMessage(error, 'Could not save this notification channel.'),
      );
    } finally {
      this.submitting.set(false);
    }
  }

  /** This method hides the dialog and returns to the subscription list. */
  onSecretDialogClosed(): void {
    this.revealDialogVisible.set(false);
    void this.router.navigate(['/notification-channels']);
  }

  private async loadExistingChannel(): Promise<void> {
    if (!this.channelId) return;

    try {
      const subscription = await firstValueFrom(
        this.channelsApi.apiNotificationChannelsIdGet({ id: this.channelId }),
      );

      const kind = subscription.kind ?? NotificationChannelKindEnum.Webhook;
      this.form.controls.kind.setValue(kind);
      this.form.controls.kind.disable();
      this.form.patchValue({
        emailRecipients: subscription.emailRecipients?.join('\n') ?? '',
        emailSubjectTemplate: subscription.emailSubjectTemplate ?? '',
        emailBodyTemplate: subscription.emailBodyTemplate ?? '',
        payloadTemplate: subscription.payloadTemplate ?? '',
        payloadContentType: subscription.payloadContentType ?? '',
        name: subscription.name ?? '',
        targetUrl: subscription.targetUrl ?? '',
        eventTypeNames: [...(subscription.eventTypeNames ?? [])],
        authMode: subscription.authMode ?? WebhookAuthModeEnum.None,
        maxDeliveryAttempts:
          subscription.maxDeliveryAttempts ?? (kind === NotificationChannelKindEnum.Email ? 2 : 5),
        isDisabled: subscription.isDisabled ?? false,
        comments: subscription.comments ?? '',
      });
      this.selectedAuthMode.set(subscription.authMode ?? WebhookAuthModeEnum.None);
      this.hasHmacSigningSecret.set(subscription.hasHmacSigningSecret ?? false);

      // Edit mode starts with the auth fields disabled, so a save cannot change the auth mode
      // without new credentials (the backend would refuse it).
      this.form.controls.authMode.disable();
      this.form.controls.bearerToken.disable();
      this.form.controls.username.disable();
      this.form.controls.password.disable();
      this.loaded.set(true);
    } catch (error) {
      this.errorMessage.set(
        extractErrorMessage(error, 'Could not load this notification channel.'),
      );
    } finally {
      this.loading.set(false);
    }
  }
}
