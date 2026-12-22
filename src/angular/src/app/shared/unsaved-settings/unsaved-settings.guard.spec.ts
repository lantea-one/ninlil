import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { AuthService } from '../../core/auth/auth.service';
import { trackUnsavedSettings } from './track-unsaved-settings';
import { unsavedSettingsGuard } from './unsaved-settings.guard';

/** Uses a writable setting to exercise both ways of leaving a settings page. */
@Component({ selector: 'app-test-unsaved-settings', template: 'Settings' })
class TestSettingsComponent {
  readonly changed = signal(false);
  readonly hasUnsavedSettings = trackUnsavedSettings('querylog:write', this.changed);
}

/** Provides another route to visit after leaving the settings page. */
@Component({ selector: 'app-test-unsaved-dashboard', template: 'Dashboard' })
class TestDashboardComponent {}

describe('Unsaved settings', () => {
  const canWrite = signal(true);
  let harness: RouterTestingHarness;
  let settings: TestSettingsComponent;
  let confirm: jasmine.Spy<typeof window.confirm>;

  beforeEach(async () => {
    canWrite.set(true);
    confirm = spyOn(window, 'confirm').and.returnValue(false);
    TestBed.configureTestingModule({
      providers: [
        provideRouter([
          {
            path: 'settings',
            component: TestSettingsComponent,
            canDeactivate: [unsavedSettingsGuard],
          },
          { path: 'dashboard', component: TestDashboardComponent },
        ]),
        {
          provide: AuthService,
          useValue: {
            hasPermission: (permission: string) => permission === 'querylog:write' && canWrite(),
          },
        },
      ],
    });
    harness = await RouterTestingHarness.create();
    settings = await harness.navigateByUrl('/settings', TestSettingsComponent);
  });

  it('leaves a clean settings page without asking', async () => {
    await harness.navigateByUrl('/dashboard', TestDashboardComponent);
    expect(confirm).not.toHaveBeenCalled();
  });

  it('keeps the settings page open when the operator cancels', async () => {
    settings.changed.set(true);
    await harness.navigateByUrl('/dashboard');
    expect(confirm).toHaveBeenCalledOnceWith('Discard your unsaved settings changes?');
    expect(harness.routeNativeElement?.textContent).toBe('Settings');
  });

  it('leaves the settings page when the operator confirms', async () => {
    confirm.and.returnValue(true);
    settings.changed.set(true);
    await harness.navigateByUrl('/dashboard', TestDashboardComponent);
    expect(confirm).toHaveBeenCalledTimes(1);
  });

  it('leaves a read-only settings page without asking', async () => {
    canWrite.set(false);
    settings.changed.set(true);
    await harness.navigateByUrl('/dashboard', TestDashboardComponent);
    expect(confirm).not.toHaveBeenCalled();
  });

  it('requests a browser prompt for dirty settings until they are saved or reverted', () => {
    expect(browserPrompts()).toBeFalse();
    settings.changed.set(true);
    TestBed.tick();
    expect(browserPrompts()).toBeTrue();
    settings.changed.set(false);
    TestBed.tick();
    expect(browserPrompts()).toBeFalse();
  });

  it('removes the browser prompt after leaving with unsaved changes', async () => {
    confirm.and.returnValue(true);
    settings.changed.set(true);
    TestBed.tick();
    expect(browserPrompts()).toBeTrue();
    await harness.navigateByUrl('/dashboard', TestDashboardComponent);
    expect(browserPrompts()).toBeFalse();
  });
});

/** Browsers request a document unload prompt when the event is cancelled. */
function browserPrompts(): boolean {
  // Karma treats the synthetic event as a real navigation through its onbeforeunload handler.
  const karmaUnload = window.onbeforeunload;
  try {
    window.onbeforeunload = null;
    return !window.dispatchEvent(new Event('beforeunload', { cancelable: true }));
  } finally {
    window.onbeforeunload = karmaUnload;
  }
}
