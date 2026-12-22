import { Component, OnInit, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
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
import {
  DnsFilterBlockResponseModeEnum,
  DnsFilterListPrecedenceEnum,
  FilteringSettingsService,
} from '../../../api-client-legacy';
import { extractErrorMessage } from '../../../shared/http-error/http-error.util';
import { NotificationService } from '../../../shared/notification/notification.service';
import { IfPermissionDirective } from '../../../shared/if-permission/if-permission.directive';
import { FilteringPauseComponent } from '../../../shared/filtering-pause/filtering-pause.component';

/**
 * This component is the "Filtering" settings page (`/settings/filtering`). It edits
 * `DnsFilterOptions` through `GET` and `PATCH /api/filtering-settings` (`filteringsettings:read`,
 * `filteringsettings:write`): whether the filter engine is used, how a blocked name is answered,
 * allow/block precedence and CNAME-cloaking blocking. The lists and entries themselves are on the
 * Filter Lists page.
 *
 * <p>Every field is hot-reloaded: `DnsFilterEngine` is always in the query pipeline and reads these
 * options on each check, whatever `Enable` was at startup.
 */
@Component({
  selector: 'app-filtering-settings',
  imports: [
    FilteringPauseComponent,
    IfPermissionDirective,
    ReactiveFormsModule,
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
  templateUrl: './filtering-settings.component.html',
  styleUrl: './filtering-settings.component.scss',
})
export class FilteringSettingsComponent implements OnInit {
  private readonly filteringApi = inject(FilteringSettingsService);
  private readonly notification = inject(NotificationService);
  private readonly formBuilder = inject(NonNullableFormBuilder);

  /** The server modes and the DNS answers an operator can expect from each. */
  readonly blockResponseModeOptions = [
    {
      value: DnsFilterBlockResponseModeEnum.NxDomain,
      label: 'NXDOMAIN',
      hint: 'Tells the client that the requested name does not exist.',
    },
    {
      value: DnsFilterBlockResponseModeEnum.SinkholeAddress,
      label: 'Sinkhole address',
      hint: 'Returns the configured addresses for A and AAAA queries and NODATA for other types.',
    },
    {
      value: DnsFilterBlockResponseModeEnum.NoData,
      label: 'NODATA',
      hint: 'Returns a successful response with no records of the requested type.',
    },
    {
      value: DnsFilterBlockResponseModeEnum.Refused,
      label: 'REFUSED',
      hint: 'Tells the client the server refuses to answer this query.',
    },
  ];

  /** The precedences offered, one per backend enum value. */
  readonly precedenceOptions = [
    { value: DnsFilterListPrecedenceEnum.AllowWins, label: 'Allow wins' },
    { value: DnsFilterListPrecedenceEnum.BlockWins, label: 'Block wins' },
  ];

  readonly loading = signal(true);
  readonly submitting = signal(false);
  readonly errorMessage = signal<string | null>(null);

  readonly form = this.formBuilder.group({
    enable: [false],
    blockResponseMode: [DnsFilterBlockResponseModeEnum.NxDomain as DnsFilterBlockResponseModeEnum],
    // A loose shape check, as in the A and AAAA record forms; the backend parses the address and
    // rejects one of the wrong family.
    sinkholeAddressV4: [
      '0.0.0.0',
      [Validators.required, Validators.pattern(/^(\d{1,3}\.){3}\d{1,3}$/)],
    ],
    sinkholeAddressV6: ['::', [Validators.required, Validators.pattern(/^[0-9a-fA-F:]+$/)]],
    // The settings API limits DNS TTLs to 31 bits (RFC 2181 §8).
    sinkholeTimeToLiveSeconds: [
      60,
      [Validators.required, Validators.min(0), Validators.max(2147483647)],
    ],
    precedence: [DnsFilterListPrecedenceEnum.AllowWins as DnsFilterListPrecedenceEnum],
    // On by default on the backend too (DnsFilterOptions.BlockCnameCloaking): a list that blocks
    // a domain should block it even when it is reached through another name's CNAME.
    blockCnameCloaking: [true],
  });

  constructor() {
    // REFUSED carries no cache TTL. Disable the control so a draft TTL cannot prevent saving.
    this.form.controls.blockResponseMode.valueChanges
      .pipe(takeUntilDestroyed())
      .subscribe((mode) => {
        const ttl = this.form.controls.sinkholeTimeToLiveSeconds;
        if (mode === DnsFilterBlockResponseModeEnum.Refused) ttl.disable();
        else ttl.enable();
      });
  }

  /** Explains the DNS response selected in the form. */
  get blockResponseModeHint(): string {
    return (
      this.blockResponseModeOptions.find(
        (option) => option.value === this.form.controls.blockResponseMode.value,
      )?.hint ?? ''
    );
  }

  ngOnInit(): void {
    void this.loadSettings();
  }

  /** Saves the enabled form fields, then shows the server’s hot-reload note. */
  async save(): Promise<void> {
    if (this.form.invalid || this.submitting()) return;

    this.submitting.set(true);
    this.errorMessage.set(null);

    const value = this.form.value;

    try {
      const result = await firstValueFrom(
        this.filteringApi.apiFilteringSettingsPatch({ body: value }),
      );
      this.notification.success(result.note ?? 'Filtering settings saved.');
    } catch (error) {
      this.errorMessage.set(extractErrorMessage(error, 'Could not save filtering settings.'));
    } finally {
      this.submitting.set(false);
    }
  }

  private async loadSettings(): Promise<void> {
    this.loading.set(true);
    this.errorMessage.set(null);

    try {
      const settings = await firstValueFrom(this.filteringApi.apiFilteringSettingsGet());
      this.form.patchValue({
        enable: settings.enable ?? false,
        blockResponseMode: settings.blockResponseMode ?? DnsFilterBlockResponseModeEnum.NxDomain,
        sinkholeAddressV4: settings.sinkholeAddressV4 ?? '0.0.0.0',
        sinkholeAddressV6: settings.sinkholeAddressV6 ?? '::',
        sinkholeTimeToLiveSeconds: settings.sinkholeTimeToLiveSeconds ?? 60,
        precedence: settings.precedence ?? DnsFilterListPrecedenceEnum.AllowWins,
        blockCnameCloaking: settings.blockCnameCloaking ?? true,
      });
    } catch (error) {
      this.errorMessage.set(extractErrorMessage(error, 'Could not load filtering settings.'));
    } finally {
      this.loading.set(false);
    }
  }
}
