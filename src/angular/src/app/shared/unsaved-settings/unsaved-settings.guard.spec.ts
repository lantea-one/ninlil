import type { Mock } from 'vitest';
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
  let confirm: Mock<typeof window.confirm>;

  beforeEach(async () => {
    canWrite.set(true);
    confirm = vi.spyOn(window, 'confirm').mockReturnValue(false);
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
    expect(confirm).toHaveBeenCalledExactlyOnceWith('Discard your unsaved settings changes?');
    expect(harness.routeNativeElement?.textContent).toBe('Settings');
  });

  it('leaves the settings page when the operator confirms', async () => {
    confirm.mockReturnValue(true);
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
    expect(browserPrompts()).toBe(false);
    settings.changed.set(true);
    TestBed.tick();
    expect(browserPrompts()).toBe(true);
    settings.changed.set(false);
    TestBed.tick();
    expect(browserPrompts()).toBe(false);
  });

  it('removes the browser prompt after leaving with unsaved changes', async () => {
    confirm.mockReturnValue(true);
    settings.changed.set(true);
    TestBed.tick();
    expect(browserPrompts()).toBe(true);
    await harness.navigateByUrl('/dashboard', TestDashboardComponent);
    expect(browserPrompts()).toBe(false);
  });
});

/** Browsers request a document unload prompt when the event is cancelled. */
function browserPrompts(): boolean {
  return !window.dispatchEvent(new Event('beforeunload', { cancelable: true }));
}
