import { Component, computed, inject, signal } from '@angular/core';
import { Clipboard } from '@angular/cdk/clipboard';
import { CdkTableModule } from '@angular/cdk/table';
import { DatePipe } from '@angular/common';
import { ActivatedRoute, RouterLink } from '@angular/router';
import {
  BadgeComponent,
  ButtonDirective,
  ModalBodyComponent,
  ModalComponent,
  ModalFooterComponent,
  ModalHeaderComponent,
  ModalTitleDirective,
  SpinnerComponent,
  TableDirective,
  TooltipDirective,
} from '@coreui/angular';
import { IconDirective } from '@coreui/icons-angular';
import { firstValueFrom } from 'rxjs';
import {
  NotificationDeliveryDetail,
  NotificationDeliveryStatusEnum,
  NotificationChannelDetail,
  NotificationChannelKindEnum,
  NotificationChannelsService,
} from '../../../api-client-legacy';
import {
  CoreuiPaginationComponent,
  PageChangeEvent,
} from '../../../shared/coreui-pagination/coreui-pagination.component';
import { EmptyStateComponent } from '../../../shared/empty-state/empty-state.component';
import { extractErrorMessage } from '../../../shared/http-error/http-error.util';
import { DEFAULT_PAGE_SIZE } from '../../../shared/pagination/default-page-size';

/**
 * This component is a notification channel's delivery history page (`/notification-channels/:id/deliveries`,
 * `notifications:read`). It lists delivery attempts, newest first, a page at a time from
 * `GET /api/notification-channels/{id}/deliveries`, and can show and copy the payload each attempt sent.
 * The attempts are written by the delivery service (`NotificationDeliveryService`,
 * `NotificationDeliveryRetrySweepService`), so the page is read-only.
 */
@Component({
  selector: 'app-notification-deliveries',
  imports: [
    DatePipe,
    RouterLink,
    CdkTableModule,
    BadgeComponent,
    ButtonDirective,
    ModalBodyComponent,
    ModalComponent,
    ModalFooterComponent,
    ModalHeaderComponent,
    ModalTitleDirective,
    SpinnerComponent,
    TableDirective,
    TooltipDirective,
    IconDirective,
    CoreuiPaginationComponent,
    EmptyStateComponent,
  ],
  templateUrl: './notification-deliveries.component.html',
  styleUrl: './notification-deliveries.component.scss',
})
export class NotificationDeliveriesComponent {
  private readonly notificationChannelsApi = inject(NotificationChannelsService);
  private readonly route = inject(ActivatedRoute);
  private readonly clipboard = inject(Clipboard);

  /** The channel id, from the `:id` route parameter. */
  private readonly channelId = this.route.snapshot.paramMap.get('id') ?? '';

  /** Displays HTTP status only for deliveries that use HTTP. */
  readonly displayedColumns = computed(() => [
    'eventTypeName',
    'status',
    'attemptCount',
    'lastAttemptedAtUtc',
    'nextRetryDueUtc',
    ...(this.channel()?.kind === NotificationChannelKindEnum.Email ? [] : ['lastHttpStatusCode']),
    'lastErrorMessage',
    'completedAtUtc',
    'payload',
  ]);

  /** The delivery whose payload is shown in the payload dialog, or `null` while it's closed. */
  readonly payloadAttempt = signal<NotificationDeliveryDetail | null>(null);

  /** The shown payload, pretty-printed, or the stored text unchanged if it is not JSON. */
  readonly formattedPayload = computed(() => formatPayload(this.payloadAttempt()?.payload));

  /** Whether the dialog's copy button has just copied, to swap its icon and tooltip. */
  readonly payloadCopied = signal(false);

  /** The channel name, shown in the heading once loaded. */
  readonly channel = signal<NotificationChannelDetail | null>(null);

  readonly attempts = signal<NotificationDeliveryDetail[]>([]);
  readonly totalCount = signal(0);
  readonly pageSize = signal(DEFAULT_PAGE_SIZE);
  readonly pageIndex = signal(0);
  readonly loading = signal(true);
  readonly errorMessage = signal<string | null>(null);

  constructor() {
    void this.loadChannel();
    void this.loadPage();
  }

  /** This method loads the page the pagination bar asks for. */
  async onPageChange(event: PageChangeEvent): Promise<void> {
    this.pageIndex.set(event.pageIndex);
    this.pageSize.set(event.pageSize);
    await this.loadPage();
  }

  /** This method returns the badge color for a delivery attempt's status. */
  statusBadgeColor(status: NotificationDeliveryStatusEnum | undefined): string {
    switch (status) {
      case NotificationDeliveryStatusEnum.Succeeded:
        return 'success';
      case NotificationDeliveryStatusEnum.DeadLettered:
        return 'danger';
      default:
        return 'warning';
    }
  }

  /** This method opens the payload dialog for one delivery. */
  showPayload(attempt: NotificationDeliveryDetail): void {
    this.payloadCopied.set(false);
    this.payloadAttempt.set(attempt);
  }

  /** This method closes the payload dialog. */
  closePayload(): void {
    this.payloadAttempt.set(null);
  }

  /** This method copies the original stored text. */
  copyPayload(): void {
    const payload = this.payloadAttempt()?.payload;
    if (!payload) return;
    this.payloadCopied.set(this.clipboard.copy(payload));
  }

  private async loadChannel(): Promise<void> {
    if (!this.channelId) return;

    try {
      const channel = await firstValueFrom(
        this.notificationChannelsApi.apiNotificationChannelsIdGet({ id: this.channelId }),
      );
      this.channel.set(channel);
    } catch {
      // If the lookup fails (e.g. the channel was just deleted), the heading stays generic and history still loads.
    }
  }

  private async loadPage(): Promise<void> {
    if (!this.channelId) {
      this.errorMessage.set('No channel was specified.');
      this.loading.set(false);
      return;
    }

    this.loading.set(true);
    this.errorMessage.set(null);

    try {
      const page = await firstValueFrom(
        this.notificationChannelsApi.apiNotificationChannelsIdDeliveriesGet({
          id: this.channelId,
          skip: this.pageIndex() * this.pageSize(),
          take: this.pageSize(),
        }),
      );
      this.attempts.set(page.items ?? []);
      this.totalCount.set(page.totalCount ?? 0);
    } catch (error) {
      this.errorMessage.set(
        extractErrorMessage(error, 'Could not load this channel’s delivery history.'),
      );
    } finally {
      this.loading.set(false);
    }
  }
}

/**
 * This function pretty-prints JSON payloads for reading and leaves other text unchanged.
 */
export function formatPayload(payload: string | null | undefined): string {
  if (!payload) return '';
  try {
    return JSON.stringify(JSON.parse(payload), null, 2);
  } catch {
    return payload;
  }
}
