import { Component, inject, signal } from '@angular/core';
import { CdkTableModule } from '@angular/cdk/table';
import { DatePipe, DecimalPipe, formatDate } from '@angular/common';
import {
  BadgeComponent,
  ButtonDirective,
  CardBodyComponent,
  CardComponent,
  FormControlDirective,
  FormDirective,
  FormLabelDirective,
  FormSelectDirective,
  SpinnerComponent,
  TableDirective,
  TooltipDirective,
} from '@coreui/angular';
import { IconDirective } from '@coreui/icons-angular';
import { NonNullableFormBuilder, ReactiveFormsModule } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import {
  DnsAnswerSourceEnum,
  DnsBlockKindEnum,
  DnsQueryLogEntryDetail,
  DnsFilterListActionEnum,
  FilterListEntriesService,
  InternetProtocolVersionEnum,
  QueryLogService,
} from '../../../api-client';
import { AuthService } from '../../../core/auth/auth.service';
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
import {
  EMPTY_QUERY_LOG_FILTERS,
  buildQueryLogSearchParams,
  clientIdentifierKind,
} from '../query-log.model';
import { DEFAULT_PAGE_SIZE } from '../../../shared/pagination/default-page-size';

/** Blank outcome fields leave the corresponding server filters out of a search. */
const EMPTY_FILTERS = {
  ...EMPTY_QUERY_LOG_FILTERS,
  blocked: '',
  answerSource: '',
  blockListId: '',
  opcode: '',
};

/** Uses the DNS operation names in labels and the API's names in requests. */
const OPCODE_LABELS: Readonly<Record<string, string>> = {
  Query: 'QUERY',
  InverseQuery: 'IQUERY',
  Status: 'STATUS',
  Notify: 'NOTIFY',
  Update: 'UPDATE',
  DnsStatefulOperation: 'DSO',
};

/** Converts an absolute time in a dashboard link to a local datetime control value. */
function localFilterTime(value: string | null): string {
  const time = value ? Date.parse(value) : NaN;
  return Number.isFinite(time) ? formatDate(time, "yyyy-MM-dd'T'HH:mm:ss.SSS", 'en-US') : '';
}

/**
 * This component is the Query Log page (`/query-log`, `querylog:read`). It searches the stored
 * query log that `DnsQueryLogSubscriber` writes for every answered query, unlike the dashboard's
 * live feed, which is capped and resets on reload. Log entries are written by the server, so the
 * page has no create or edit. Clearing the log needs `querylog:write`. The actions on a
 * named query also let a filter-list writer add a rule or open the domain checker.
 *
 * <p>The log can hold millions of rows, so every filter and the paging go to the server
 * (`GET /api/query-log`) and a filter change runs a new search. The table is a CDK table styled
 * with CoreUI's `cTable`, with {@link CoreuiPaginationComponent}, because CoreUI's free tier has
 * no data grid.
 */
@Component({
  selector: 'app-query-log-list',
  imports: [
    DatePipe,
    DecimalPipe,
    BadgeComponent,
    ReactiveFormsModule,
    RouterLink,
    CdkTableModule,
    ButtonDirective,
    CardBodyComponent,
    CardComponent,
    FormControlDirective,
    FormDirective,
    FormLabelDirective,
    FormSelectDirective,
    SpinnerComponent,
    TableDirective,
    TooltipDirective,
    IconDirective,
    CoreuiPaginationComponent,
    ConfirmDialogComponent,
    EmptyStateComponent,
  ],
  templateUrl: './query-log-list.component.html',
  styleUrl: './query-log-list.component.scss',
})
export class QueryLogListComponent {
  private readonly queryLogApi = inject(QueryLogService);
  private readonly filterListEntriesApi = inject(FilterListEntriesService);
  private readonly authService = inject(AuthService);
  private readonly notification = inject(NotificationService);
  private readonly formBuilder = inject(NonNullableFormBuilder);
  private readonly route = inject(ActivatedRoute);

  /** Whether the clear-log confirmation dialog is shown. */
  readonly confirmDialogVisible = signal(false);

  /** The text the confirmation dialog shows, if any. */
  readonly confirmDialogData = signal<ConfirmDialogData | null>(null);

  /** Settles the pending {@link confirm} promise, if any. */
  private confirmResolve: ((confirmed: boolean) => void) | null = null;

  readonly displayedColumns = [
    'details',
    'occurredAtUtc',
    'clientAddress',
    'clientIdentifier',
    'protocol',
    'queriedName',
    'queriedType',
    'responseCode',
    'answerSource',
    'elapsedMicroseconds',
    'answerCount',
  ];

  /** The query log offers both list actions for each domain. */
  protected readonly DnsFilterListActionEnum = DnsFilterListActionEnum;

  /** Gives each API answer source a concise badge and filter label. */
  private readonly sourceLabels: Record<DnsAnswerSourceEnum, string> = {
    Server: 'Server',
    Authoritative: 'Authoritative',
    Cache: 'Cached',
    Forwarder: 'Forwarded',
    Recursive: 'Recursive',
    Rewrite: 'Rewrite',
    Blocked: 'Blocked',
    ZoneTransfer: 'Zone transfer',
  };

  /** Describes which policy acted even if no block list matched. */
  private readonly blockKindLabels: Record<DnsBlockKindEnum, string> = {
    DomainList: 'Domain list',
    QueryType: 'Query type',
    CnameTarget: 'CNAME target',
    ResponseAddress: 'Response address',
    ClientSource: 'Client source address',
    ClientPause: 'Client pause',
    GroupPause: 'Group pause',
    Schedule: 'Schedule',
    Rebind: 'DNS rebind protection',
  };

  readonly sources = Object.values(DnsAnswerSourceEnum);
  readonly opcodes = Object.keys(OPCODE_LABELS);
  readonly detailColumns = ['outcomeDetail'];
  readonly expandedEntry = signal<DnsQueryLogEntryDetail | null>(null);
  readonly filterForm = this.formBuilder.group({ ...EMPTY_FILTERS });

  readonly entries = signal<DnsQueryLogEntryDetail[]>([]);
  readonly totalCount = signal(0);
  readonly pageSize = signal(DEFAULT_PAGE_SIZE);
  readonly pageIndex = signal(0);
  readonly loading = signal(true);
  readonly clearing = signal(false);
  readonly errorMessage = signal<string | null>(null);

  /** Whether the user holds `querylog:write`; "Clear log" shows only then. */
  readonly canClear = this.authService.hasPermission('querylog:write');

  /** Requires the endpoint's write permission for actions on stored names. */
  readonly canWriteFilter = this.authService.hasPermission('filterlists:write');

  /** Opening the checker also needs read access to list matches. */
  readonly canCheckFilter =
    this.canWriteFilter && this.authService.hasPermission('filterlists:read');

  /** Prevents duplicate submissions while a custom entry is being saved. */
  readonly savingFilter = signal(false);

  /** Explains when a successful save leaves a rule inactive. */
  readonly inactiveRule = signal<{ entryId: string; listName: string } | null>(null);

  /** Saves the row's name in the built-in allow or block list without changing the log entry. */
  async saveFilterEntry(
    entry: DnsQueryLogEntryDetail,
    action: DnsFilterListActionEnum,
  ): Promise<void> {
    if (!this.canWriteFilter || !entry.queriedName || this.savingFilter()) return;

    this.savingFilter.set(true);
    this.inactiveRule.set(null);
    try {
      const result = await firstValueFrom(
        this.filterListEntriesApi.apiFilterListsCustomEntriesPost({
          body: { domain: entry.queriedName, action },
        }),
      );
      const listName = result.listName ?? (action === 'Block' ? 'Custom block' : 'Custom allow');
      this.notification.success(`Rule saved in ${listName}.`);
      const entryId = entry.id;
      if (result.isDisabled && entryId) this.inactiveRule.set({ entryId, listName });
    } catch (error) {
      this.notification.error(extractErrorMessage(error, 'Could not save the filter rule.'));
    } finally {
      this.savingFilter.set(false);
    }
  }

  constructor() {
    const query = this.route.snapshot.queryParamMap;
    const protocolVersion = query.get('clientProtocolVersion');
    const blocked = query.get('blocked')?.toLowerCase();
    const source = query.get('answerSource')?.toLowerCase();
    const opcode = query.get('opcode')?.toUpperCase();

    this.filterForm.setValue({
      clientAddress: query.get('clientAddress') ?? '',
      clientIdentifier: query.get('clientIdentifier') ?? '',
      clientProtocolVersion:
        Object.values(InternetProtocolVersionEnum).find((value) => value === protocolVersion) ?? '',
      domain: query.get('name') ?? query.get('domain') ?? '',
      queriedType: query.get('queriedType') ?? '',
      responseCode: query.get('responseCode') ?? '',
      fromUtc: localFilterTime(query.get('fromUtc')),
      toUtc: localFilterTime(query.get('toUtc')),
      blocked: blocked === 'true' || blocked === 'false' ? blocked : '',
      answerSource: this.sources.find((value) => value.toLowerCase() === source) ?? '',
      blockListId: query.get('blockListId') ?? '',
      opcode:
        this.opcodes.find(
          (value) => value.toUpperCase() === opcode || OPCODE_LABELS[value] === opcode,
        ) ?? '',
    });
    void this.search();
  }

  /** This method searches again from the first page with the current filters. */
  async search(): Promise<void> {
    this.pageIndex.set(0);
    await this.loadPage();
  }

  /** Re-exported for the template, which cannot import a plain module function directly. */
  readonly clientIdentifierKind = clientIdentifierKind;

  /** This method narrows the log to one row's client identity, the way the per-client page does. */
  async filterByClientIdentifier(entry: DnsQueryLogEntryDetail): Promise<void> {
    if (!entry.clientIdentifier) return;

    this.filterForm.patchValue({
      clientIdentifier: entry.clientIdentifier,
      clientProtocolVersion: entry.clientProtocolVersion ?? '',
    });
    await this.search();
  }

  /** Opens one row's diagnostics while keeping the disclosure button focused. */
  toggleDetails(entry: DnsQueryLogEntryDetail): void {
    this.expandedEntry.set(this.expandedEntry() === entry ? null : entry);
  }

  /** Names the answer source and preserves unfamiliar source labels from a newer server. */
  sourceLabel(source: DnsAnswerSourceEnum): string {
    return this.sourceLabels[source] ?? source;
  }

  /** Names the policy recorded for a denied request. */
  blockKindLabel(kind: DnsBlockKindEnum): string {
    return this.blockKindLabels[kind] ?? kind;
  }

  /** Displays the wire operation name, or the numeric code when there is no assigned name. */
  opcodeLabel(opcode: string): string {
    return Object.hasOwn(OPCODE_LABELS, opcode) ? OPCODE_LABELS[opcode] : opcode.toUpperCase();
  }

  /** Reuses the list ID recorded on the query without reading the filter-list resource. */
  async filterByBlockList(blockListId: string): Promise<void> {
    this.filterForm.controls.blockListId.setValue(blockListId);
    await this.search();
  }

  /** This method clears every filter field, then re-searches. */
  async resetFilters(): Promise<void> {
    this.filterForm.reset({ ...EMPTY_FILTERS });
    await this.search();
  }

  /** This method loads the page the pagination bar asks for. */
  async onPageChange(event: PageChangeEvent): Promise<void> {
    this.pageIndex.set(event.pageIndex);
    this.pageSize.set(event.pageSize);
    await this.loadPage();
  }

  /**
   * This method asks for confirmation, then deletes the whole query log
   * (`DELETE /api/query-log`). This is separate from the scheduled retention cleanup.
   */
  async clearLog(): Promise<void> {
    const confirmed = await this.confirm({
      title: 'Clear the entire query log?',
      message:
        'This permanently deletes every logged query. This cannot be undone. Newly answered queries will still be logged going forward.',
      confirmLabel: 'Clear log',
    });

    if (!confirmed) return;

    this.clearing.set(true);

    try {
      const result = await firstValueFrom(this.queryLogApi.apiQueryLogDelete());
      this.notification.success(`Deleted ${result.deletedCount ?? 0} log entries.`);
      await this.search();
    } catch (error) {
      this.notification.error(extractErrorMessage(error, 'Could not clear the query log.'));
    } finally {
      this.clearing.set(false);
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
    this.expandedEntry.set(null);

    try {
      const filters = this.filterForm.getRawValue();
      const params = buildQueryLogSearchParams(
        filters,
        this.pageIndex() * this.pageSize(),
        this.pageSize(),
      );
      if (filters.blocked) params.blocked = filters.blocked === 'true';
      if (filters.answerSource) params.answerSource = filters.answerSource;
      const blockListId = filters.blockListId.trim();
      if (blockListId) params.blockListId = blockListId;
      if (filters.opcode) params.opcode = filters.opcode;

      const page = await firstValueFrom(this.queryLogApi.apiQueryLogGet(params));
      this.entries.set(page.items ?? []);
      this.totalCount.set(page.totalCount ?? 0);
    } catch (error) {
      this.errorMessage.set(extractErrorMessage(error, 'Could not load the query log.'));
    } finally {
      this.loading.set(false);
    }
  }
}
