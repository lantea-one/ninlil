import { Component, inject, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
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
  FormTextDirective,
} from '@coreui/angular';
import { firstValueFrom } from 'rxjs';
import {
  ActiveDirectoryZoneTemplateRequest,
  ZoneTemplatesService,
} from '../../../api-client-legacy';
import { extractErrorMessage } from '../../../shared/http-error/http-error.util';
import { NotificationService } from '../../../shared/notification/notification.service';

/**
 * Creates a domain and its _msdcs zone together from the Active Directory template.
 * The /zones/new-active-directory route requires zones:write.
 */
@Component({
  selector: 'app-ad-zone-form',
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
    FormTextDirective,
  ],
  templateUrl: './ad-zone-form.component.html',
  styleUrl: './ad-zone-form.component.scss',
})
export class AdZoneFormComponent {
  private readonly builder = inject(NonNullableFormBuilder);
  private readonly templatesApi = inject(ZoneTemplatesService);
  private readonly router = inject(Router);
  private readonly notification = inject(NotificationService);

  /** Tracks the creation request to prevent duplicate submissions. */
  readonly submitting = signal(false);

  /** The API's validation or conflict message, shown without clearing the inputs. */
  readonly errorMessage = signal<string | null>(null);

  /** Collects the zone names and optional static locator targets. */
  readonly form = this.builder.group({
    domain: ['', [Validators.required, Validators.pattern(/\S/)]],
    realm: ['', [Validators.required, Validators.pattern(/\S/)]],
    addLocatorRecords: [false],
    domainControllers: this.builder.array([this.controllerRow()], Validators.required),
  });

  /** Shows the controller rows only when static locator records are requested. */
  readonly showControllers = toSignal(this.form.controls.addLocatorRecords.valueChanges, {
    initialValue: false,
  });

  constructor() {
    this.form.controls.domainControllers.disable();
    this.form.controls.addLocatorRecords.valueChanges.subscribe((checked) => {
      if (checked) this.form.controls.domainControllers.enable();
      else this.form.controls.domainControllers.disable();
    });
  }

  /** Adds another locator target to the same request. */
  addController(): void {
    this.form.controls.domainControllers.push(this.controllerRow());
  }

  /** Removes one target while keeping at least one row for the requested locator records. */
  removeController(index: number): void {
    if (this.form.controls.domainControllers.length > 1)
      this.form.controls.domainControllers.removeAt(index);
  }

  /** Posts the template request and opens the new domain's records on success. */
  async save(): Promise<void> {
    if (this.form.invalid || this.submitting()) return;

    this.submitting.set(true);
    this.errorMessage.set(null);
    const value = this.form.getRawValue();
    const request: ActiveDirectoryZoneTemplateRequest = {
      domain: value.domain.trim(),
      realm: value.realm.trim(),
    };
    if (value.addLocatorRecords) {
      request.addLocatorRecords = true;
      request.domainControllers = value.domainControllers.map(({ hostName, addresses }) => ({
        hostName: hostName.trim(),
        addresses: addresses
          .split('\n')
          .map((address) => address.trim())
          .filter(Boolean),
      }));
    }

    try {
      const created = await firstValueFrom(
        this.templatesApi.apiZonesTemplatesActiveDirectoryPost({
          activeDirectoryZoneTemplateRequest: request,
        }),
      );
      this.notification.success('Active Directory zones created.');
      await this.router.navigate(['/zones', created.domainZoneId, 'records']);
    } catch (error) {
      this.errorMessage.set(extractErrorMessage(error, 'Could not create Active Directory zones.'));
    } finally {
      this.submitting.set(false);
    }
  }

  private controllerRow() {
    return this.builder.group({
      hostName: ['', [Validators.required, Validators.pattern(/\S/)]],
      addresses: ['', [Validators.required, Validators.pattern(/\S/)]],
    });
  }
}
