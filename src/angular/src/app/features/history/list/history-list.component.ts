import { DatePipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule } from '@angular/forms';
import { ActivatedRoute } from '@angular/router';
import {
  ButtonDirective,
  CardBodyComponent,
  CardComponent,
  FormControlDirective,
  FormDirective,
  FormLabelDirective,
  FormSelectDirective,
  SpinnerComponent,
  TableDirective,
} from '@coreui/angular';
import { firstValueFrom } from 'rxjs';
import {
  ApiLogsAuditGet$Params,
  LogEntryDetail,
  LogSeverityEnum,
  LogsService,
} from '../../../api-client';
import {
  CoreuiPaginationComponent,
  PageChangeEvent,
} from '../../../shared/coreui-pagination/coreui-pagination.component';
import { EmptyStateComponent } from '../../../shared/empty-state/empty-state.component';
import { extractErrorMessage } from '../../../shared/http-error/http-error.util';
import { DEFAULT_PAGE_SIZE } from '../../../shared/pagination/default-page-size';

/** Blank fields let the history endpoint select its default dates and include every severity. */
const EMPTY_FILTERS = { from: '', to: '', minimumSeverity: '' as LogSeverityEnum | '' };

/**
 * Lists recent entries from either /api/logs/audit or /api/logs/server, as selected by the route.
 * The route guards and endpoints grant access to each history independently. This page uses
 * server-side filters and paging so a large history needs only a single page of data.
 */
@Component({
  selector: 'app-history-list',
  imports: [
    DatePipe,
    ReactiveFormsModule,
    ButtonDirective,
    CardBodyComponent,
    CardComponent,
    FormControlDirective,
    FormDirective,
    FormLabelDirective,
    FormSelectDirective,
    SpinnerComponent,
    TableDirective,
    CoreuiPaginationComponent,
    EmptyStateComponent,
  ],
  templateUrl: './history-list.component.html',
  styleUrl: './history-list.component.scss',
})
export class HistoryListComponent {
  private readonly api = inject(LogsService);
  private readonly route = inject(ActivatedRoute);
  private readonly formBuilder = inject(NonNullableFormBuilder);
  private appliedFilters: ApiLogsAuditGet$Params = {};
  private requestId = 0;

  /** Selects the audit route's actor, target and outcome columns. */
  protected readonly audit = this.route.snapshot.data['history'] === 'audit';

  /** Heading and accessible name for the selected history. */
  protected readonly title = this.audit ? 'Admin Audit Log' : 'Server Log';

  /** The available levels are ordered from least to most severe in the generated enum. */
  protected readonly severities = Object.values(LogSeverityEnum);

  /** Local date and time fields are converted to absolute UTC instants on submit. */
  protected readonly filters = this.formBuilder.group(EMPTY_FILTERS);

  /** The results and total count for the most recent successful request. */
  protected readonly entries = signal<LogEntryDetail[]>([]);
  protected readonly totalCount = signal(0);

  /** The zero-based page and number of entries to request. */
  protected readonly pageIndex = signal(0);
  protected readonly pageSize = signal(DEFAULT_PAGE_SIZE);

  /** The status of loading results and any date-validation or API error. */
  protected readonly loading = signal(true);
  protected readonly errorMessage = signal<string | null>(null);

  constructor() {
    void this.loadPage();
  }

  /** Applies the current filters and returns to the first page. */
  protected async search(): Promise<void> {
    const { from, to, minimumSeverity } = this.filters.getRawValue();
    const fromDate = from ? new Date(from) : undefined;
    const toDate = to ? new Date(to) : undefined;
    if ((fromDate && !Number.isFinite(+fromDate)) || (toDate && !Number.isFinite(+toDate))) {
      this.errorMessage.set('Enter a valid start and end time.');
      return;
    }
    if (fromDate && toDate && fromDate > toDate) {
      this.errorMessage.set('Choose a start time on or before the end time.');
      return;
    }

    this.appliedFilters = {
      fromUtc: fromDate?.toISOString(),
      toUtc: toDate?.toISOString(),
      minimumSeverity: minimumSeverity || undefined,
    };
    this.pageIndex.set(0);
    await this.loadPage();
  }

  /** Restores the endpoint defaults and returns to the first page. */
  protected async resetFilters(): Promise<void> {
    this.filters.reset(EMPTY_FILTERS);
    await this.search();
  }

  /** Loads another page using the filters from the last submission. */
  protected async changePage(event: PageChangeEvent): Promise<void> {
    this.pageIndex.set(event.pageIndex);
    this.pageSize.set(event.pageSize);
    await this.loadPage();
  }

  /** A newer search takes precedence if requests complete out of order. */
  private async loadPage(): Promise<void> {
    const requestId = ++this.requestId;
    this.errorMessage.set(null);
    this.loading.set(true);

    const params = {
      ...this.appliedFilters,
      skip: this.pageIndex() * this.pageSize(),
      take: this.pageSize(),
    };
    try {
      const page = await firstValueFrom(
        this.audit ? this.api.apiLogsAuditGet(params) : this.api.apiLogsServerGet(params),
      );
      if (requestId !== this.requestId) return;

      this.entries.set(page.items ?? []);
      this.totalCount.set(page.totalCount ?? 0);
      // A retention pass can remove the last page between requests.
      const finalPage = Math.max(0, Math.ceil(this.totalCount() / this.pageSize()) - 1);
      if (this.pageIndex() > finalPage) {
        this.pageIndex.set(finalPage);
        await this.loadPage();
      }
    } catch (error) {
      if (requestId !== this.requestId) return;

      this.entries.set([]);
      this.totalCount.set(0);
      this.errorMessage.set(extractErrorMessage(error, 'Could not load the history.'));
    } finally {
      if (requestId === this.requestId) this.loading.set(false);
    }
  }
}
