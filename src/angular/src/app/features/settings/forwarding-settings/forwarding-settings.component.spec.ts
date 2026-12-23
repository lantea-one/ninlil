import type { Mock } from 'vitest';
import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import { ForwardingSettingsService } from '../../../api-client';
import { NotificationService } from '../../../shared/notification/notification.service';
import { ForwardingSettingsComponent } from './forwarding-settings.component';

/** Let the settings GET complete before checking the rendered form. */
function flushMicrotasks(): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, 0));
}

/**
 * These tests cover the Forwarding page: loading, saving, the answer cache fields, validation and a
 * save error. TestBed with a spy-backed settings service and `NotificationService`.
 */
describe('ForwardingSettingsComponent', () => {
  let apiSpy: {
    apiForwardingSettingsGet: Mock;
    apiForwardingSettingsPatch: Mock;
  };
  let notificationSpy: { success: Mock; error: Mock };

  /** Load the forwarding page with optional GET and PATCH responses. */
  async function createComponent(configureApi?: () => void) {
    apiSpy = { apiForwardingSettingsGet: vi.fn(), apiForwardingSettingsPatch: vi.fn() };
    notificationSpy = { success: vi.fn(), error: vi.fn() };

    apiSpy.apiForwardingSettingsGet.mockReturnValue(
      of({
        enable: false,
        failoverStrategy: 'HealthCheckedRoundRobin',
        healthCheckInterval: '00:00:30',
        perForwarderTimeout: '00:00:03',
        enableCache: false,
        maxCacheEntries: 2500,
      }),
    );
    configureApi?.();

    await TestBed.configureTestingModule({
      imports: [ForwardingSettingsComponent],
      providers: [
        provideRouter([]),
        { provide: ForwardingSettingsService, useValue: apiSpy },
        { provide: NotificationService, useValue: notificationSpy },
      ],
    }).compileComponents();

    const fixture = TestBed.createComponent(ForwardingSettingsComponent);
    fixture.detectChanges();
    await flushMicrotasks();
    fixture.detectChanges();
    return fixture;
  }

  it('loads the current effective settings on init', async () => {
    const fixture = await createComponent();

    expect(apiSpy.apiForwardingSettingsGet).toHaveBeenCalled();
    expect(fixture.componentInstance.form.controls.enable.value).toBe(false);
    expect(fixture.componentInstance.form.controls.healthCheckInterval.value).toBe('00:00:30');
    expect(fixture.componentInstance.loading()).toBe(false);
  });

  it('defaults to health-checked round robin when the server omits the strategy', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiForwardingSettingsGet.mockReturnValue(of({}));
    });
    const page: HTMLElement = fixture.nativeElement;

    expect(page.querySelector('select')?.value).toBe('HealthCheckedRoundRobin');
  });

  it.each([
    ['Parallel', 'Parallel', 'first acceptable reply'],
    ['FastestResponse', 'Fastest response', 'recent response time'],
  ])('explains and saves %s when selected', async (strategy, label, hint) => {
    const fixture = await createComponent(() => {
      apiSpy.apiForwardingSettingsPatch.mockReturnValue(of({ note: 'saved' }));
    });
    const page: HTMLElement = fixture.nativeElement;
    const select = page.querySelector('select')!;

    select.value = strategy;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    expect(select.selectedOptions[0]?.textContent).toBe(label);
    const description = page.querySelector('#' + select.getAttribute('aria-describedby'));
    expect(description?.textContent).toContain(hint);

    await fixture.componentInstance.save();
    expect(apiSpy.apiForwardingSettingsPatch).toHaveBeenCalledWith({
      body: expect.objectContaining({ failoverStrategy: strategy }),
    });
  });

  it('save() PATCHes the full form, then surfaces the hot-reload note', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiForwardingSettingsPatch.mockReturnValue(
        of({
          note: 'Written to the configuration file. This setting is read live, so it takes effect immediately -- no restart required.',
        }),
      );
    });

    fixture.componentInstance.form.patchValue({ enable: true });
    await fixture.componentInstance.save();

    expect(apiSpy.apiForwardingSettingsPatch).toHaveBeenCalledWith({
      body: expect.objectContaining({ enable: true, failoverStrategy: 'HealthCheckedRoundRobin' }),
    });
    expect(notificationSpy.success).toHaveBeenCalledWith(
      expect.stringContaining('takes effect immediately'),
    );
  });

  it('loads and saves the answer cache settings', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiForwardingSettingsPatch.mockReturnValue(of({ note: 'saved' }));
    });
    const form = fixture.componentInstance.form;

    expect(form.controls.enableCache.value).toBe(false);
    expect(form.controls.maxCacheEntries.value).toBe(2500);

    form.patchValue({ enableCache: true, maxCacheEntries: 5000 });
    await fixture.componentInstance.save();

    expect(apiSpy.apiForwardingSettingsPatch).toHaveBeenCalledWith({
      body: expect.objectContaining({ enableCache: true, maxCacheEntries: 5000 }),
    });
  });

  it('rejects a cache size below one', async () => {
    const fixture = await createComponent();

    fixture.componentInstance.form.patchValue({ maxCacheEntries: 0 });

    expect(fixture.componentInstance.form.controls.maxCacheEntries.valid).toBe(false);
  });

  it('rejects a malformed duration', async () => {
    const fixture = await createComponent();

    fixture.componentInstance.form.patchValue({ perForwarderTimeout: '' });

    expect(fixture.componentInstance.form.controls.perForwarderTimeout.valid).toBe(false);
  });

  it('shows an error message when saving fails', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiForwardingSettingsPatch.mockReturnValue(
        throwError(() => new HttpErrorResponse({ status: 400, error: 'bad value' })),
      );
    });

    await fixture.componentInstance.save();

    expect(fixture.componentInstance.errorMessage()).toBe('bad value');
  });
});
