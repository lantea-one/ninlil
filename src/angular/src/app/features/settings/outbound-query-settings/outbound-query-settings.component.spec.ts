import type { Mock } from 'vitest';
import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { NEVER, of, throwError } from 'rxjs';
import { OutboundQuerySettingsService } from '../../../api-client';
import { NotificationService } from '../../../shared/notification/notification.service';
import { OutboundQuerySettingsComponent } from './outbound-query-settings.component';

function flushMicrotasks(): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, 0));
}

/**
 * These tests cover the Outbound Query Hardening page: loading, saving the excluded ports as
 * numbers and a save error. TestBed with a spy-backed settings service and `NotificationService`.
 */
describe('OutboundQuerySettingsComponent', () => {
  let apiSpy: {
    apiOutboundQuerySettingsGet: Mock;
    apiOutboundQuerySettingsPatch: Mock;
  };
  let notificationSpy: { success: Mock; error: Mock };

  async function createComponent(configureApi?: () => void) {
    apiSpy = { apiOutboundQuerySettingsGet: vi.fn(), apiOutboundQuerySettingsPatch: vi.fn() };
    notificationSpy = { success: vi.fn(), error: vi.fn() };

    apiSpy.apiOutboundQuerySettingsGet.mockReturnValue(
      of({
        enableSourcePortPool: false,
        poolSizePerAddressFamily: 128,
        excludedSourcePorts: [51820],
      }),
    );
    configureApi?.();

    await TestBed.configureTestingModule({
      imports: [OutboundQuerySettingsComponent],
      providers: [
        { provide: OutboundQuerySettingsService, useValue: apiSpy },
        { provide: NotificationService, useValue: notificationSpy },
      ],
    }).compileComponents();

    const fixture = TestBed.createComponent(OutboundQuerySettingsComponent);
    fixture.detectChanges();
    await flushMicrotasks();
    fixture.detectChanges();
    return fixture;
  }

  it('loads the current effective settings on init', async () => {
    const fixture = await createComponent();

    expect(apiSpy.apiOutboundQuerySettingsGet).toHaveBeenCalled();
    expect(fixture.componentInstance.form.controls.enableSourcePortPool.value).toBe(false);
    expect(fixture.componentInstance.form.controls.excludedSourcePortsText.value).toBe('51820');
    expect(fixture.componentInstance.loading()).toBe(false);
  });

  it('defaults the source-port pool to off until settings load', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiOutboundQuerySettingsGet.mockReturnValue(NEVER);
    });

    expect(fixture.componentInstance.form.controls.enableSourcePortPool.value).toBe(false);
  });

  it('save() splits the excluded-ports textarea into a trimmed, numeric array', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiOutboundQuerySettingsPatch.mockReturnValue(of({ note: 'ok' }));
    });

    fixture.componentInstance.form.patchValue({
      excludedSourcePortsText: ' 51820 \n\n5353\n',
    });
    await fixture.componentInstance.save();

    expect(apiSpy.apiOutboundQuerySettingsPatch).toHaveBeenCalledWith({
      body: expect.objectContaining({ excludedSourcePorts: [51820, 5353] }),
    });
  });

  it('shows an error message when saving fails', async () => {
    const fixture = await createComponent(() => {
      apiSpy.apiOutboundQuerySettingsPatch.mockReturnValue(
        throwError(() => new HttpErrorResponse({ status: 400, error: 'bad value' })),
      );
    });

    await fixture.componentInstance.save();

    expect(fixture.componentInstance.errorMessage()).toBe('bad value');
  });
});
