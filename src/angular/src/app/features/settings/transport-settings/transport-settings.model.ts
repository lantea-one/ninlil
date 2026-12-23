import type { AbstractControl, ValidationErrors } from '@angular/forms';

/**
 * Check the optional DoT and DoQ ClientID base against TlsClientId.IsValidBaseName. Leave
 * room for a one-character client label and its separator in a 253-character server name.
 */
export function clientIdBaseNameValidator(control: AbstractControl): ValidationErrors | null {
  const value: string = control.value.trim();
  if (!value) return null;
  const name = value.endsWith('.') ? value.slice(0, -1) : value;
  const hostLabel = /^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$/i;
  if (name.length > 251 || !name.split('.').every((label) => hostLabel.test(label))) {
    return { clientIdBaseName: true };
  }

  // The URL parser expands short and hexadecimal IPv4 literals such as 127.1 or 0x7f000001.
  // IPv6 punctuation already fails the host-label check.
  try {
    const host = new URL('https://' + name).hostname;
    if (/^\d+(?:\.\d+){3}$/.test(host)) return { clientIdBaseName: true };
  } catch {
    // Some DNS names with a numeric final label are valid host labels but invalid URL hosts.
  }
  return null;
}

/** This function splits one-entry-per-line textarea text, such as a certificate's subject alternative names, into trimmed, non-empty entries. */
export function splitLines(text: string): string[] {
  return text
    .split('\n')
    .map((line) => line.trim())
    .filter((line) => line.length > 0);
}

/** This function is the inverse of {@link splitLines}, for filling a textarea from a loaded array. */
export function joinLines(values: readonly string[] | null | undefined): string {
  return (values ?? []).join('\n');
}

/**
 * This function builds a certificate's `pfxPassword` part of a transport `PATCH` body, leaving it
 * out when the input is blank. The GET actions never return the PFX password (only
 * `pfxPasswordConfigured`), so a blank input means "keep the stored password", as for the reverse
 * proxy shared secret.
 */
export function buildPfxPasswordPatchField(pfxPassword: string): { pfxPassword?: string } {
  return pfxPassword.trim().length > 0 ? { pfxPassword } : {};
}

/**
 * This function reads the listen-address field into the array the API takes. Addresses may be
 * separated by new lines, commas, semicolons or spaces; an empty field is an empty array, meaning
 * every address. The server validates each address and
 * names any it rejects.
 */
export function splitListenAddresses(text: string): string[] {
  return text
    .split(/[\s,;]+/)
    .map((address) => address.trim())
    .filter((address) => address.length > 0);
}
