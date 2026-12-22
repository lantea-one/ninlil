import { DOCUMENT, computed, effect, inject } from '@angular/core';
import { AuthService } from '../../core/auth/auth.service';

/**
 * Shares a settings page's change check with the navigation guard and the browser unload prompt.
 * Call during page construction so the listener is removed when Angular destroys the page.
 * Register only while the operator has changes they can save so a clean page can enter
 * the browser's back-forward cache.
 */
export function trackUnsavedSettings(permission: string, hasChanges: () => boolean): () => boolean {
  const auth = inject(AuthService);
  const browser = inject(DOCUMENT).defaultView;
  const hasUnsavedSettings = computed(() => auth.hasPermission(permission) && hasChanges());

  effect((onCleanup) => {
    if (!hasUnsavedSettings() || !browser) return;

    const beforeUnload = (event: BeforeUnloadEvent): void => {
      if (hasUnsavedSettings()) event.preventDefault();
    };
    browser.addEventListener('beforeunload', beforeUnload);
    onCleanup(() => browser.removeEventListener('beforeunload', beforeUnload));
  });

  return hasUnsavedSettings;
}
