import {
  AbstractControl,
  FormArray,
  FormControl,
  FormGroup,
  ValidationErrors,
} from '@angular/forms';
import { parseIpv6 } from '../../../shared/ip-address/ip-address.util';

/** The form controls for one Router Advertisement Prefix Information option. */
export type RaPrefixFormGroup = FormGroup<{
  prefix: FormControl<string>;
  prefixLength: FormControl<number>;
  onLink: FormControl<boolean>;
  autonomous: FormControl<boolean>;
  validLifetime: FormControl<string>;
  preferredLifetime: FormControl<string>;
}>;

/** Reads IPv6 network bytes for validation and duplicate detection. */
function networkBytes(text: string): number[] | null {
  try {
    return parseIpv6(text.trim());
  } catch {
    return null;
  }
}

/** Parses a non-negative .NET TimeSpan and compares exact 100 ns ticks, including zero. */
function lifetimeTicks(text: string): bigint | null {
  const parts = /^(?:(\d+)\.)?([01]?\d|2[0-3]):([0-5]?\d):([0-5]?\d)(?:\.(\d{1,7}))?$/.exec(
    text.trim(),
  );
  if (!parts) return null;
  const [, days, hours, minutes, seconds, fraction] = parts;
  const whole =
    BigInt(days ?? '0') * 86400n + BigInt(hours) * 3600n + BigInt(minutes) * 60n + BigInt(seconds);
  const ticks = whole * 10000000n + BigInt((fraction ?? '').padEnd(7, '0'));
  return ticks <= 9223372036854775807n ? ticks : null;
}

/** Reports errors by field for an advertised prefix, including network bits and SLAAC lifetimes. */
export function validateRaPrefix(control: AbstractControl): ValidationErrors | null {
  const { prefix, prefixLength, autonomous, validLifetime, preferredLifetime } = (
    control as RaPrefixFormGroup
  ).getRawValue();
  const errors: ValidationErrors = {};
  const bytes = networkBytes(prefix);
  const lengthOk = Number.isInteger(prefixLength) && prefixLength >= 0 && prefixLength <= 128;
  if (
    !bytes ||
    (bytes.slice(0, 10).every((byte) => byte === 0) && bytes[10] === 255 && bytes[11] === 255)
  ) {
    errors['prefix'] = 'Enter an IPv6 network address.';
  } else if (bytes[0] === 255 || (bytes[0] === 254 && (bytes[1] & 192) === 128)) {
    errors['prefix'] = 'Multicast and link-local prefixes cannot be advertised.';
  } else if (
    lengthOk &&
    bytes.some((byte, index) => {
      const hostBits = Math.max(0, Math.min(8, (index + 1) * 8 - prefixLength));
      return (byte & ((1 << hostBits) - 1)) !== 0;
    })
  ) {
    errors['prefix'] = 'Clear the bits after the prefix length.';
  }

  if (!lengthOk) errors['prefixLength'] = 'Enter a whole prefix length from 0 to 128.';
  else if (autonomous && prefixLength !== 64)
    errors['prefixLength'] = 'Autonomous address configuration (SLAAC) requires a /64 prefix.';

  const valid = lifetimeTicks(validLifetime);
  const preferred = lifetimeTicks(preferredLifetime);
  if (valid === null)
    errors['validLifetime'] = 'Enter a non-negative duration such as 30.00:00:00.';
  if (preferred === null)
    errors['preferredLifetime'] = 'Enter a non-negative duration such as 7.00:00:00.';
  else if (valid !== null && preferred > valid)
    errors['preferredLifetime'] = 'Preferred lifetime must not exceed valid lifetime.';
  return Object.keys(errors).length ? errors : null;
}

/** Identifies later copies of the same IPv6 network and prefix length within a single list. */
export function validateRaPrefixList(control: AbstractControl): ValidationErrors | null {
  const entries = (control as FormArray<RaPrefixFormGroup>).controls;
  const seen = new Set<string>();
  const duplicateIndices: number[] = [];
  entries.forEach((row, index) => {
    if (row.invalid) return;
    const { prefix, prefixLength } = row.getRawValue();
    const key = `${networkBytes(prefix)?.join('.')} /${prefixLength}`;
    if (seen.has(key)) duplicateIndices.push(index);
    else seen.add(key);
  });
  return duplicateIndices.length ? { duplicateIndices } : null;
}
