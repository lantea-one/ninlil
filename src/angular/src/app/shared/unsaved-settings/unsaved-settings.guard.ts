import { DOCUMENT, inject } from '@angular/core';
import { CanDeactivateFn } from '@angular/router';

/** Asks before navigating away from a settings page with edits the operator can save. */
export const unsavedSettingsGuard: CanDeactivateFn<{ hasUnsavedSettings(): boolean }> = (page) => {
  if (!page.hasUnsavedSettings()) return true;
  return inject(DOCUMENT).defaultView?.confirm('Discard your unsaved settings changes?') ?? true;
};
