import { Component, DestroyRef, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NonNullableFormBuilder, ReactiveFormsModule } from '@angular/forms';
import { ActivatedRoute } from '@angular/router';
import {
  BadgeComponent,
  ButtonDirective,
  CardBodyComponent,
  CardComponent,
  FormCheckComponent,
  FormCheckInputDirective,
  FormCheckLabelDirective,
  FormControlDirective,
  FormLabelDirective,
  TableDirective,
} from '@coreui/angular';
import { firstValueFrom } from 'rxjs';
import {
  DnsClientScheduleMatchKindEnum,
  FilterCheckResult,
  FilterCheckService,
} from '../../../api-client-legacy';
import { extractErrorMessage } from '../../../shared/http-error/http-error.util';

/** Maps schedule decisions to the labels used in domain check results. */
const SCHEDULE_LABELS: Record<DnsClientScheduleMatchKindEnum, string> = {
  ClientPause: 'Client is paused',
  GroupPause: 'Client group is paused',
  Schedule: 'Client schedule blocks access',
};

/** Explains domain filtering for a client or across all enabled domain lists through the filter-check API. */
@Component({
  selector: 'app-filter-check-form',
  imports: [
    BadgeComponent,
    ButtonDirective,
    CardBodyComponent,
    CardComponent,
    FormCheckComponent,
    FormCheckInputDirective,
    FormCheckLabelDirective,
    FormControlDirective,
    FormLabelDirective,
    ReactiveFormsModule,
    TableDirective,
  ],
  templateUrl: './filter-check-form.component.html',
  styleUrl: './filter-check-form.component.scss',
})
export class FilterCheckFormComponent {
  private readonly api = inject(FilterCheckService);
  private readonly route = inject(ActivatedRoute);
  private readonly formBuilder = inject(NonNullableFormBuilder);
  private readonly destroyRef = inject(DestroyRef);

  /** Labels the pause or schedule that takes priority over the matching lists. */
  readonly scheduleLabels = SCHEDULE_LABELS;

  /** Selects which name and client context the filter checker evaluates. */
  readonly form = this.formBuilder.group({
    domain: '',
    clientAddress: '',
    clientId: '',
    allLists: false,
  });

  /** Holds the response with its submitted name so edits cannot relabel a result. */
  readonly checked = signal<{
    domain: string;
    allLists: boolean;
    result: FilterCheckResult;
  } | null>(null);
  /** Keeps a second submission from replacing a pending check. */
  readonly checking = signal(false);
  /** Explains a validation or request failure beside the form. */
  readonly errorMessage = signal<string | null>(null);

  constructor() {
    this.route.queryParamMap.pipe(takeUntilDestroyed()).subscribe((params) => {
      this.form.controls.domain.setValue(params.get('domain') ?? '');
    });
  }

  /** Runs a single policy check and keeps transport or validation failures beside the form. */
  async check(): Promise<void> {
    if (this.checking()) return;
    this.errorMessage.set(null);
    this.checked.set(null);

    const input = this.form.getRawValue();
    const domain = input.domain.trim();
    if (!domain) {
      this.errorMessage.set('Enter a domain to test.');
      return;
    }

    this.checking.set(true);
    try {
      const result = await firstValueFrom(
        this.api
          .apiFilterCheckPost({
            filterCheckRequest: {
              domain,
              clientAddress: input.clientAddress.trim() || undefined,
              clientId: input.clientId.trim() || undefined,
              allLists: input.allLists,
            },
          })
          .pipe(takeUntilDestroyed(this.destroyRef)),
        { defaultValue: null },
      );
      if (result) this.checked.set({ domain, allLists: input.allLists, result });
    } catch (error) {
      this.errorMessage.set(extractErrorMessage(error, 'Could not check the domain.'));
    } finally {
      this.checking.set(false);
    }
  }
}
