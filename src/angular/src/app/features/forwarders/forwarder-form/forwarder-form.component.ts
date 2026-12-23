import { Component, OnInit, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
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
import { AuthService } from '../../../core/auth/auth.service';
import {
  ClientGroupsService,
  ClientsService,
  DnsClientSortOrderEnum,
  ForwardersService,
} from '../../../api-client';
import { extractErrorMessage } from '../../../shared/http-error/http-error.util';
import { assignBulkLineNumbers } from '../../../shared/bulk-create/bulk-line-numbers.util';
import { NotificationService } from '../../../shared/notification/notification.service';
import { KNOWN_FORWARDER_OPTIONS, deriveForwarderName } from '../forwarder.model';

/** Only one directory can own a forwarder. Global entries have no owner. */
type ForwarderScope = 'global' | 'client' | 'group';

/** A single choice on the client or client group selector. */
interface ScopeOwner {
  readonly id: string;
  readonly label: string;
}

/** The request body of every forwarder `POST` and `PUT` this page sends. */
interface ForwarderWriteRequestValue {
  readonly name: string;
  readonly clientId: string | null;
  readonly clientGroupId: string | null;
  readonly definitionString: string;
  readonly sortOrder: number;
  readonly isDisabled: boolean;
  readonly comments: string | null;
}

/** A failed line of a bulk create, with the backend's message. */
interface BulkCreateOutcome {
  readonly line: string;
  readonly message: string;
}

/**
 * This component is the create and edit page for an upstream forwarder (`/forwarders/new` and
 * `/forwarders/:id/edit`, `forwarders:write`); edit mode is chosen by the `id` route parameter.
 * It saves with `POST /api/forwarders` or `PUT /api/forwarders/{id}`.
 *
 * <p>`definitionString` is plain text: a plain address, a `udp://`, `tcp://`, `tls://`,
 * `https://` or `quic://` URL, or an `sdns://` stamp. The backend parses it, and its error is
 * shown as returned; the page does not validate it further.
 *
 * <p>In create mode only, `definitionString` is a textarea that takes one forwarder per line. A
 * dropdown of public resolvers (`../forwarder.model.ts`) and a manual entry box both append lines
 * ({@link appendLine}), and save creates one forwarder per line ({@link saveByCreatingEachLine});
 * there is no bulk endpoint. Edit mode shows a single line, because `PUT` replaces one forwarder.
 */
@Component({
  selector: 'app-forwarder-form',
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
  ],
  templateUrl: './forwarder-form.component.html',
  styleUrl: './forwarder-form.component.scss',
})
export class ForwarderFormComponent implements OnInit {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly forwardersApi = inject(ForwardersService);
  private readonly auth = inject(AuthService);
  private readonly clients = inject(ClientsService);
  private readonly groups = inject(ClientGroupsService);
  private readonly notification = inject(NotificationService);
  private readonly formBuilder = inject(NonNullableFormBuilder);

  private readonly forwarderId = this.route.snapshot.paramMap.get('id');

  /** Whether this instance is editing an existing forwarder rather than creating a new one. */
  readonly isEditMode = this.forwarderId !== null;

  /** The public resolvers the create-mode dropdown offers. */
  readonly knownForwarderOptions = KNOWN_FORWARDER_OPTIONS;

  /** The providers, in first-seen order, used as the dropdown's `<optgroup>` labels. */
  readonly providerGroups: readonly string[] = [
    ...new Set(KNOWN_FORWARDER_OPTIONS.map((option) => option.provider)),
  ];

  readonly loading = signal(this.isEditMode);
  readonly submitting = signal(false);

  /**
   * The number each bulk line got on its first save in this visit, keyed by the line text. A
   * retried line reuses its number, so its name stays the one the first attempt would have given
   * it; see {@link assignBulkLineNumbers}.
   */
  private readonly bulkLineNumbers = new Map<string, number>();
  readonly errorMessage = signal<string | null>(null);

  /** Only the selected directory is loaded. A saved ID remains valid outside the loaded pages. */
  readonly owners = signal<ScopeOwner[]>([]);
  readonly loadingOwners = signal(false);
  readonly moreOwners = signal(false);
  readonly ownerError = signal<string | null>(null);
  private ownerRequest = 0;
  private savedScope: ForwarderScope = 'global';
  private savedOwnerId = '';

  readonly form = this.formBuilder.group({
    name: ['', [Validators.required]],
    definitionString: ['', [Validators.required]],
    scope: this.formBuilder.control<ForwarderScope>('global'),
    ownerId: [''],
    sortOrder: [0],
    isDisabled: [false],
    comments: [''],
  });

  /** Scope changes replace the owner choices and invalidate pending directory requests. */
  constructor() {
    this.form.controls.scope.valueChanges.pipe(takeUntilDestroyed()).subscribe((scope) => {
      // Switching directories must never send a client ID as a group ID or vice versa.
      this.ownerRequest++;
      this.owners.set([]);
      this.moreOwners.set(false);
      this.loadingOwners.set(false);
      this.ownerError.set(null);
      const owner = this.form.controls.ownerId;
      owner.setValidators(scope === 'global' ? null : Validators.required);
      owner.setValue(scope === this.savedScope ? this.savedOwnerId : '');
      if (this.canRead(scope)) void this.loadOwners();
    });
  }

  /** A saved target remains visible even without permission to browse its directory. */
  showScope(scope: ForwarderScope): boolean {
    return this.savedScope === scope || this.canRead(scope);
  }

  /** The client and group endpoints have separate read permissions. */
  canRead(scope: ForwarderScope): boolean {
    return (
      scope !== 'global' &&
      this.auth.hasPermission(scope === 'client' ? 'clients:read' : 'clientgroups:read')
    );
  }

  /** Keep an explicit option for a missing or unreadable owner. */
  get unlistedOwner(): string | null {
    const id = this.form.controls.ownerId.value;
    return id && !this.owners().some((owner) => owner.id === id) ? id : null;
  }

  /** Fetch one more page without choosing an owner on the operator's behalf. */
  async loadOwners(): Promise<void> {
    const scope = this.form.controls.scope.value;
    if (this.loadingOwners() || !this.canRead(scope)) return;
    const request = ++this.ownerRequest;
    const page = { skip: this.owners().length, take: 100 };
    this.loadingOwners.set(true);
    this.ownerError.set(null);
    try {
      const result =
        scope === 'client'
          ? await firstValueFrom(
              this.clients.apiClientsGet({ ...page, sort: DnsClientSortOrderEnum.DisplayName }),
            )
          : await firstValueFrom(this.groups.apiClientGroupsGet(page));
      if (request !== this.ownerRequest) return;
      const items = result.items ?? [];
      const choices: ScopeOwner[] = [];
      for (const item of items) {
        if (!item.id) continue;
        const name = 'displayName' in item ? item.displayName : 'name' in item ? item.name : null;
        const label = name ? name + ' (' + item.id.slice(0, 8) + ')' : item.id;
        choices.push({ id: item.id, label: item.isDisabled ? label + ' — disabled' : label });
      }
      this.owners.update((current) => [...current, ...choices]);
      this.moreOwners.set(choices.length > 0 && this.owners().length < (result.totalCount ?? 0));
    } catch (error) {
      if (request === this.ownerRequest)
        this.ownerError.set(extractErrorMessage(error, 'Could not load forwarder targets.'));
    } finally {
      if (request === this.ownerRequest) this.loadingOwners.set(false);
    }
  }

  /** Load the saved owner with the other fields when editing. */
  ngOnInit(): void {
    if (this.isEditMode) void this.loadExistingForwarder();
  }

  /**
   * This method adds `value` as a new last line of the `definitionString` textarea. It skips a
   * blank value and a value already present as a line, since picking the same entry twice is more
   * likely a slip than a wish for two identical forwarders. The resolver dropdown and the manual
   * "Add" button both call it.
   */
  appendLine(value: string): void {
    const trimmed = value.trim();
    if (trimmed.length === 0) return;

    const control = this.form.controls.definitionString;
    const existingLines = control.value
      .split('\n')
      .map((line) => line.trim())
      .filter((line) => line.length > 0);

    if (existingLines.includes(trimmed)) return;

    control.setValue([...existingLines, trimmed].join('\n'));
  }

  /** This method appends the resolver picked in the dropdown and resets the dropdown to its placeholder. */
  onPickKnownResolver(value: string, selectElement: HTMLSelectElement): void {
    this.appendLine(value);
    selectElement.value = '';
  }

  /** This method appends the manual-entry box's current value as a new line, then clears the box. */
  addManualEntry(inputElement: HTMLInputElement): void {
    this.appendLine(inputElement.value);
    inputElement.value = '';
  }

  /** This method creates one forwarder per non-blank line (`POST`) or, in edit mode, replaces the forwarder (`PUT`). */
  async save(): Promise<void> {
    if (!this.form.valid || this.submitting() || this.loading()) return;

    if (!this.isEditMode || !this.forwarderId) {
      await this.saveByCreatingEachLine();
      return;
    }

    this.submitting.set(true);
    this.errorMessage.set(null);

    const value = this.form.getRawValue();
    const request: ForwarderWriteRequestValue = {
      name: value.name,
      clientId: value.scope === 'client' ? value.ownerId : null,
      clientGroupId: value.scope === 'group' ? value.ownerId : null,
      definitionString: value.definitionString,
      sortOrder: value.sortOrder,
      isDisabled: value.isDisabled,
      comments: value.comments.trim().length > 0 ? value.comments : null,
    };

    try {
      await firstValueFrom(
        this.forwardersApi.apiForwardersIdPut({
          id: this.forwarderId,
          body: request,
        }),
      );
      this.notification.success('Forwarder saved.');
      await this.router.navigate(['/forwarders']);
    } catch (error) {
      this.errorMessage.set(extractErrorMessage(error, 'Could not save this forwarder.'));
    } finally {
      this.submitting.set(false);
    }
  }

  /**
   * This method is the create-mode save: it splits `definitionString` into non-blank lines and
   * sends one `POST` per line, in order and one at a time, so a name clash with a forwarder an
   * earlier line just created is reported by the backend rather than lost in a race.
   *
   * <p>If every line succeeds, the page returns to the list. Otherwise the textarea keeps only the
   * failed lines, so they can be fixed and retried, each failure's message is shown, and a
   * notification says how many lines succeeded. A single-line save that fails shows the backend's
   * message alone instead of the "N of M" summary.
   */
  private async saveByCreatingEachLine(): Promise<void> {
    const value = this.form.getRawValue();
    const lines = value.definitionString
      .split('\n')
      .map((line) => line.trim())
      .filter((line) => line.length > 0);

    if (lines.length === 0) {
      this.errorMessage.set("'definitionString' is required.");
      return;
    }

    this.submitting.set(true);
    this.errorMessage.set(null);

    const succeeded: string[] = [];
    const failed: BulkCreateOutcome[] = [];

    const lineNumbers = assignBulkLineNumbers(lines, this.bulkLineNumbers);
    const numberedLines = Math.max(lines.length, this.bulkLineNumbers.size);

    for (let index = 0; index < lines.length; index++) {
      const line = lines[index];
      const request: ForwarderWriteRequestValue = {
        name: deriveForwarderName(
          line,
          lineNumbers[index],
          numberedLines,
          value.name,
          value.scope === 'global',
        ),
        clientId: value.scope === 'client' ? value.ownerId : null,
        clientGroupId: value.scope === 'group' ? value.ownerId : null,
        definitionString: line,
        sortOrder: value.sortOrder,
        isDisabled: value.isDisabled,
        comments: value.comments.trim().length > 0 ? value.comments : null,
      };

      try {
        await firstValueFrom(this.forwardersApi.apiForwardersPost({ body: request }));
        succeeded.push(line);
      } catch (error) {
        failed.push({
          line,
          message: extractErrorMessage(error, 'Could not create this forwarder.'),
        });
      }
    }

    this.submitting.set(false);

    if (failed.length === 0) {
      this.notification.success(
        succeeded.length === 1 ? 'Forwarder created.' : `${succeeded.length} forwarders created.`,
      );
      await this.router.navigate(['/forwarders']);
      return;
    }

    this.form.controls.definitionString.setValue(failed.map((outcome) => outcome.line).join('\n'));

    if (lines.length === 1) {
      this.errorMessage.set(failed[0].message);
    } else {
      const summary =
        succeeded.length > 0
          ? `${succeeded.length} of ${lines.length} forwarders created. ${failed.length} failed:`
          : `All ${failed.length} forwarder(s) failed:`;
      this.errorMessage.set(
        `${summary} ${failed.map((outcome) => `'${outcome.line}' -- ${outcome.message}`).join(' ')}`,
      );
    }

    if (succeeded.length > 0) {
      this.notification.success(`${succeeded.length} of ${lines.length} forwarders created.`);
    }
  }

  private async loadExistingForwarder(): Promise<void> {
    if (!this.forwarderId) return;

    try {
      const forwarder = await firstValueFrom(
        this.forwardersApi.apiForwardersIdGet({ id: this.forwarderId }),
      );

      this.savedScope = forwarder.clientId
        ? 'client'
        : forwarder.clientGroupId
          ? 'group'
          : 'global';
      this.savedOwnerId = forwarder.clientId ?? forwarder.clientGroupId ?? '';
      this.form.patchValue({
        scope: this.savedScope,
        name: forwarder.name ?? '',
        definitionString: forwarder.definitionString ?? '',
        sortOrder: forwarder.sortOrder ?? 0,
        isDisabled: forwarder.isDisabled ?? false,
        comments: forwarder.comments ?? '',
      });
    } catch (error) {
      // A failed GET leaves the create defaults in the form. Saving them would widen a
      // scoped forwarder to global without showing the operator its saved target.
      this.form.disable({ emitEvent: false });
      this.errorMessage.set(extractErrorMessage(error, 'Could not load this forwarder.'));
    } finally {
      this.loading.set(false);
    }
  }
}
