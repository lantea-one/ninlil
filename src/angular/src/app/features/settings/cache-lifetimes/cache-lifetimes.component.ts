import { Component, input } from '@angular/core';
import {
  AbstractControl,
  FormControl,
  ReactiveFormsModule,
  ValidationErrors,
} from '@angular/forms';
import { FormControlDirective, FormLabelDirective, FormTextDirective } from '@coreui/angular';

/** Parse the settings API's whole-second [d.]hh:mm:ss format for cache TTL comparisons. */
function lifetimeSeconds(value: string): number | null {
  const match = /^(?:([0-7])\.)?([01]\d|2[0-3]):([0-5]\d):([0-5]\d)$/.exec(value);
  if (!match) return null;
  const [, days = '0', hours, minutes, seconds] = match;
  return Number(days) * 86400 + Number(hours) * 3600 + Number(minutes) * 60 + Number(seconds);
}

/** Both resolver settings APIs accept whole seconds from zero through seven days. */
export function cacheLifetime(control: AbstractControl): ValidationErrors | null {
  const seconds = lifetimeSeconds(control.value);
  return seconds !== null && seconds <= 7 * 86400 ? null : { cacheLifetime: true };
}

/** A maximum of zero leaves the upper bound to the resolver's built-in limits. */
export function cacheLifetimeOrder(form: AbstractControl): ValidationErrors | null {
  const minimum = lifetimeSeconds(form.get('minimumCacheTimeToLive')?.value);
  const maximum = lifetimeSeconds(form.get('maximumCacheTimeToLive')?.value);
  return minimum !== null && maximum !== null && maximum > 0 && maximum < minimum
    ? { cacheLifetimeOrder: true }
    : null;
}

/**
 * Shared TTL controls for the forwarding and recursive settings pages. The parent owns both
 * controls so the lifetime limits participate in its validation and PATCH request.
 */
@Component({
  selector: 'app-cache-lifetimes',
  imports: [ReactiveFormsModule, FormControlDirective, FormLabelDirective, FormTextDirective],
  templateUrl: './cache-lifetimes.component.html',
})
export class CacheLifetimesComponent {
  /** Lower bound for new entries, from the active resolver's settings. */
  readonly minimum = input.required<FormControl<string>>();

  /** Upper bound for new entries, from the active resolver's settings. */
  readonly maximum = input.required<FormControl<string>>();

  /** Changing either input can invalidate the range without making either duration malformed. */
  get inverted(): boolean {
    return this.maximum().parent?.hasError('cacheLifetimeOrder') ?? false;
  }
}
