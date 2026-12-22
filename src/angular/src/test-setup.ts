import { TestBed } from '@angular/core/testing';
import { provideCoreUiIcons } from './app/core/icons/core-ui-icons';

/**
 * Angular loads this setup for each Vitest spec file. Register the console's icons in every
 * TestBed so rendered components use the same icon set as the running application.
 */
beforeEach(() => {
  TestBed.configureTestingModule({
    providers: [provideCoreUiIcons()],
  });
});

/** Restore browser APIs and Angular service methods before the next case runs. */
afterEach(() => vi.restoreAllMocks());
