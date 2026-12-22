import {
  ApplicationConfig,
  inject,
  provideAppInitializer,
  provideBrowserGlobalErrorListeners,
} from '@angular/core';
import { provideAnimationsAsync } from '@angular/platform-browser/animations/async';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { provideRouter } from '@angular/router';
import { provideApiConfiguration } from './api-client';
import { provideApi } from './api-client-legacy';
import { authInterceptor } from './core/auth/auth.interceptor';
import { AuthService } from './core/auth/auth.service';
import { BrandingService } from './core/branding/branding.service';
import { provideCoreUiIcons } from './core/icons/core-ui-icons';
import { ThemeService } from './core/theme/theme.service';
import { routes } from './app.routes';

/**
 * The root providers of the console: routing, HTTP with the auth interceptor, the API client,
 * the icon set and the start-up session restore.
 */
export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    provideRouter(routes),
    provideAnimationsAsync(),
    provideHttpClient(withInterceptors([authInterceptor])),
    // Both clients send requests to the origin serving the console.
    provideApiConfiguration(''),
    provideApi(''),
    provideCoreUiIcons(),
    // Restore the session from the refresh cookie first (see AuthService.restoreSession), then
    // load the user's appearance preference and the site title. Both need the restored session,
    // or the app would show the default palette and title. Without a session they fall back to
    // the built-in defaults. All of this finishes before the first render and the first route
    // guard, so the first page, including the login page, appears in the right theme.
    provideAppInitializer(async () => {
      const authService = inject(AuthService);
      const themeService = inject(ThemeService);
      const brandingService = inject(BrandingService);
      await authService.restoreSession();
      await Promise.all([themeService.initialize(), brandingService.initialize()]);
    }),
  ],
};
