import { ComponentFixture, TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { of, throwError } from 'rxjs';
import { FilteringSettingsService } from '../../api-client-legacy';
import { AuthService } from '../../core/auth/auth.service';
import { FilteringPauseComponent } from './filtering-pause.component';

/** Verifies local countdowns and filter-pause requests with an isolated settings API. */
describe('FilteringPauseComponent', () => {
  let api: {
    apiFilteringSettingsGet: jasmine.Spy;
    apiFilteringSettingsPausePost: jasmine.Spy;
    apiFilteringSettingsResumePost: jasmine.Spy;
  };
  let fixture: ComponentFixture<FilteringPauseComponent>;

  /** Creates the card as a writable page would, with optional read access. */
  function createCard(canRead: boolean, pausedUntilUtc?: string): void {
    api = jasmine.createSpyObj('FilteringSettingsService', [
      'apiFilteringSettingsGet',
      'apiFilteringSettingsPausePost',
      'apiFilteringSettingsResumePost',
    ]);
    api.apiFilteringSettingsGet.and.returnValue(of({ pausedUntilUtc }));
    api.apiFilteringSettingsPausePost.and.returnValue(
      of({ pausedUntilUtc: new Date(Date.now() + 300_000).toISOString() }),
    );
    api.apiFilteringSettingsResumePost.and.returnValue(of({}));

    TestBed.configureTestingModule({
      imports: [FilteringPauseComponent],
      providers: [
        { provide: FilteringSettingsService, useValue: api },
        { provide: AuthService, useValue: { hasPermission: () => canRead } },
      ],
    });

    fixture = TestBed.createComponent(FilteringPauseComponent);
    fixture.detectChanges();
  }

  /** Advances a synchronous API fake through its awaiting continuation, then updates the DOM. */
  async function showResponse(): Promise<void> {
    await Promise.resolve();
    fixture.detectChanges();
  }

  it('uses the loaded deadline and removes the timer and Resume action when it expires', async () => {
    jasmine.clock().install();
    try {
      const now = new Date('2026-12-20T12:00:00Z');
      jasmine.clock().mockDate(now);
      createCard(true, '2026-12-20T12:00:02Z');
      await showResponse();

      expect(fixture.nativeElement.querySelector('[role="timer"]')?.textContent).toBe('0:02');

      jasmine.clock().tick(1000);
      fixture.detectChanges();
      expect(fixture.nativeElement.querySelector('[role="timer"]')?.textContent).toBe('0:01');

      jasmine.clock().tick(1000);
      fixture.detectChanges();
      expect(fixture.nativeElement.querySelector('[role="timer"]')).toBeNull();
      expect(fixture.nativeElement.querySelector('#filter-pause-resume')).toBeNull();
      expect(api.apiFilteringSettingsResumePost).not.toHaveBeenCalled();
    } finally {
      fixture?.destroy();
      jasmine.clock().uninstall();
    }
  });

  it('allows a write-only operator to resume and pause without requesting read access', async () => {
    createCard(false);
    expect(api.apiFilteringSettingsGet).not.toHaveBeenCalled();
    expect(fixture.nativeElement.textContent).toContain('requires read access');

    const resume: HTMLButtonElement = fixture.nativeElement.querySelector('#filter-pause-resume');
    resume.click();
    await showResponse();
    expect(api.apiFilteringSettingsResumePost).toHaveBeenCalledOnceWith();

    const pause: HTMLButtonElement = fixture.nativeElement.querySelector(
      '[data-pause-minutes="5"]',
    );
    pause.click();
    await showResponse();
    expect(api.apiFilteringSettingsPausePost).toHaveBeenCalledOnceWith({
      filteringPauseRequest: { durationMinutes: 5 },
    });
    expect(fixture.nativeElement.querySelector('[role="timer"]')?.textContent).toBe('5:00');
  });

  it('submits a custom duration only when the input is a whole minute in range', async () => {
    createCard(false);
    await showResponse();
    const input: HTMLInputElement = fixture.nativeElement.querySelector('#filter-pause-custom');
    const submit: HTMLButtonElement = fixture.nativeElement.querySelector('button[type="submit"]');
    const form: HTMLFormElement = fixture.nativeElement.querySelector('form');

    for (const value of ['0', '1.5', '1441']) {
      input.value = value;
      input.dispatchEvent(new Event('input'));
      fixture.detectChanges();
      expect(submit.disabled).toBeTrue();
      form.dispatchEvent(new Event('submit'));
    }
    expect(api.apiFilteringSettingsPausePost).not.toHaveBeenCalled();

    input.value = '1440';
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    expect(submit.disabled).toBeFalse();
    form.dispatchEvent(new Event('submit'));
    expect(api.apiFilteringSettingsPausePost).toHaveBeenCalledOnceWith({
      filteringPauseRequest: { durationMinutes: 1440 },
    });
  });

  it('preserves a known pause and shows an error if the resume request fails', async () => {
    createCard(true, new Date(Date.now() + 300_000).toISOString());
    await showResponse();
    api.apiFilteringSettingsResumePost.and.returnValue(
      throwError(() => new HttpErrorResponse({ status: 403, error: 'Resume was denied.' })),
    );

    fixture.nativeElement.querySelector('#filter-pause-resume').click();
    await showResponse();

    expect(fixture.nativeElement.querySelector('[role="alert"]')?.textContent).toContain(
      'Resume was denied.',
    );
    expect(fixture.nativeElement.querySelector('[role="timer"]')).not.toBeNull();
  });
});
