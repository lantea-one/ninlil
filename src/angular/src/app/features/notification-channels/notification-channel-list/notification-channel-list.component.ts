import { Component, inject, signal } from '@angular/core';
import { CdkTableModule } from '@angular/cdk/table';
import { RouterLink } from '@angular/router';
import {
  ButtonDirective,
  SpinnerComponent,
  TableDirective,
  TooltipDirective,
} from '@coreui/angular';
import { IconDirective } from '@coreui/icons-angular';
import { firstValueFrom } from 'rxjs';
import {
  NotificationChannelDetail,
  NotificationChannelKindEnum,
  NotificationChannelsService,
} from '../../../api-client-legacy';
import {
  ConfirmDialogComponent,
  ConfirmDialogData,
} from '../../../shared/confirm-dialog/confirm-dialog.component';
import {
  CoreuiPaginationComponent,
  PageChangeEvent,
} from '../../../shared/coreui-pagination/coreui-pagination.component';
import { EmptyStateComponent } from '../../../shared/empty-state/empty-state.component';
import { extractErrorMessage } from '../../../shared/http-error/http-error.util';
import { NotificationService } from '../../../shared/notification/notification.service';
import { summarizeEventTypeNames } from '../notification-channel.model';
import { IfPermissionDirective } from '../../../shared/if-permission/if-permission.directive';
import { HasPermissionPipe } from '../../../shared/if-permission/has-permission.pipe';
import { DEFAULT_PAGE_SIZE } from '../../../shared/pagination/default-page-size';

/**
 * This component is the Notifications page (`/notification-channels`, `notifications:read`). It lists channels a page
 * at a time from `GET /api/notification-channels` and links to each one's delivery history; the response never
 * includes the credentials or signing secret. With `notifications:write` it offers create, edit,
 * delete and an enable/disable toggle (`PATCH`); without it the toggle is disabled and the rest
 * hidden.
 */
@Component({
  selector: 'app-notification-channel-list',
  imports: [
    IfPermissionDirective,
    HasPermissionPipe,
    RouterLink,
    CdkTableModule,
    ButtonDirective,
    SpinnerComponent,
    TableDirective,
    TooltipDirective,
    IconDirective,
    CoreuiPaginationComponent,
    ConfirmDialogComponent,
    EmptyStateComponent,
  ],
  templateUrl: './notification-channel-list.component.html',
  styleUrl: './notification-channel-list.component.scss',
})
export class NotificationChannelListComponent {
  private readonly notificationChannelsApi = inject(NotificationChannelsService);
  private readonly notification = inject(NotificationService);

  /** Whether the delete confirmation dialog is shown. */
  readonly confirmDialogVisible = signal(false);

  /** The text the confirmation dialog shows, if any. */
  readonly confirmDialogData = signal<ConfirmDialogData | null>(null);

  /** Settles the pending {@link confirm} promise, if any. */
  private confirmResolve: ((confirmed: boolean) => void) | null = null;

  readonly summarizeEventTypeNames = summarizeEventTypeNames;

  readonly displayedColumns = [
    'name',
    'kind',
    'destination',
    'eventTypeNames',
    'disabled',
    'actions',
  ];

  readonly channels = signal<NotificationChannelDetail[]>([]);
  readonly totalCount = signal(0);
  readonly pageSize = signal(DEFAULT_PAGE_SIZE);
  readonly pageIndex = signal(0);
  readonly loading = signal(true);
  readonly errorMessage = signal<string | null>(null);

  constructor() {
    void this.loadPage();
  }

  /** Returns the destination displayed on the channel list for each delivery kind. */
  destinationFor(channel: NotificationChannelDetail): string {
    return channel.kind === NotificationChannelKindEnum.Email
      ? channel.emailRecipients?.join(', ') || '—'
      : channel.targetUrl || '—';
  }

  /** This method loads the page the pagination bar asks for. */
  async onPageChange(event: PageChangeEvent): Promise<void> {
    this.pageIndex.set(event.pageIndex);
    this.pageSize.set(event.pageSize);
    await this.loadPage();
  }

  /** This method flips a channel's `isDisabled` with a one-field merge patch (RFC 7396). */
  async toggleDisabled(channel: NotificationChannelDetail): Promise<void> {
    if (!channel.id) return;

    try {
      await firstValueFrom(
        this.notificationChannelsApi.apiNotificationChannelsIdPatch({
          id: channel.id,
          body: { isDisabled: !channel.isDisabled },
        }),
      );
      await this.loadPage();
      this.notification.success(channel.isDisabled ? 'Channel enabled.' : 'Channel disabled.');
    } catch (error) {
      this.notification.error(extractErrorMessage(error, 'Could not update this channel.'));
    }
  }

  /** This method asks for confirmation, then deletes a channel. */
  async deleteChannel(channel: NotificationChannelDetail): Promise<void> {
    if (!channel.id) return;

    const confirmed = await this.confirm({
      title: `Delete ${channel.name}?`,
      message:
        'This permanently deletes the channel. Ninlil stops sending notifications through this channel. This cannot be undone.',
    });

    if (!confirmed) return;

    try {
      await firstValueFrom(
        this.notificationChannelsApi.apiNotificationChannelsIdDelete({ id: channel.id }),
      );
      this.notification.success('Channel deleted.');
      await this.loadPage();
    } catch (error) {
      this.notification.error(extractErrorMessage(error, 'Could not delete this channel.'));
    }
  }

  /**
   * This method shows {@link ConfirmDialogComponent} with the given text and resolves once the
   * operator confirms or dismisses it.
   */
  private confirm(data: ConfirmDialogData): Promise<boolean> {
    this.confirmDialogData.set(data);
    this.confirmDialogVisible.set(true);
    return new Promise<boolean>((resolve) => {
      this.confirmResolve = resolve;
    });
  }

  /** This method hides the confirmation dialog and settles the pending {@link confirm} promise. */
  onConfirmDialogResolved(confirmed: boolean): void {
    this.confirmDialogVisible.set(false);
    this.confirmResolve?.(confirmed);
    this.confirmResolve = null;
  }

  private async loadPage(): Promise<void> {
    this.loading.set(true);
    this.errorMessage.set(null);

    try {
      const page = await firstValueFrom(
        this.notificationChannelsApi.apiNotificationChannelsGet({
          skip: this.pageIndex() * this.pageSize(),
          take: this.pageSize(),
        }),
      );
      this.channels.set(page.items ?? []);
      this.totalCount.set(page.totalCount ?? 0);
    } catch (error) {
      this.errorMessage.set(extractErrorMessage(error, 'Could not load webhook channels.'));
    } finally {
      this.loading.set(false);
    }
  }
}
