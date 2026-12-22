import type { Mock } from 'vitest';
import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { of, throwError } from 'rxjs';
import { ClientGroupsService, ClientsService } from '../../api-client';
import { NotificationService } from '../notification/notification.service';
import { InstantPauseComponent } from './instant-pause.component';

function flushMicrotasks(): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, 0));
}

/**
 * These tests cover the instant pause panel for both a client and a client group: loading the
 * state, pausing, pausing until morning, resuming, errors and invalid durations. TestBed with
 * spy-backed `ClientsService`, `ClientGroupsService` and `NotificationService`.
 */
describe('InstantPauseComponent', () => {
  let clientsApiSpy: {
    apiClientsIdGet: Mock;
    apiClientsIdPausePost: Mock;
    apiClientsIdResumePost: Mock;
  };
  let clientGroupsApiSpy: {
    apiClientGroupsIdGet: Mock;
    apiClientGroupsIdPausePost: Mock;
    apiClientGroupsIdResumePost: Mock;
  };
  let notificationSpy: { success: Mock; error: Mock };

  async function createComponent(input: { clientId?: string; clientGroupId?: string }) {
    clientsApiSpy = {
      apiClientsIdGet: vi.fn(),
      apiClientsIdPausePost: vi.fn(),
      apiClientsIdResumePost: vi.fn(),
    };
    clientGroupsApiSpy = {
      apiClientGroupsIdGet: vi.fn(),
      apiClientGroupsIdPausePost: vi.fn(),
      apiClientGroupsIdResumePost: vi.fn(),
    };
    notificationSpy = { success: vi.fn(), error: vi.fn() };

    clientsApiSpy.apiClientsIdGet.mockReturnValue(
      of({ id: input.clientId, pausedUntilUtc: null, isCurrentlyPaused: false }),
    );
    clientGroupsApiSpy.apiClientGroupsIdGet.mockReturnValue(
      of({ id: input.clientGroupId, pausedUntilUtc: null, isCurrentlyPaused: false }),
    );

    await TestBed.configureTestingModule({
      imports: [InstantPauseComponent],
      providers: [
        { provide: ClientsService, useValue: clientsApiSpy },
        { provide: ClientGroupsService, useValue: clientGroupsApiSpy },
        { provide: NotificationService, useValue: notificationSpy },
      ],
    }).compileComponents();

    const fixture = TestBed.createComponent(InstantPauseComponent);
    fixture.componentInstance.clientId = input.clientId;
    fixture.componentInstance.clientGroupId = input.clientGroupId;
    fixture.detectChanges();
    await flushMicrotasks();
    fixture.detectChanges();
    return fixture;
  }

  it('loads the current client pause status on init', async () => {
    const fixture = await createComponent({ clientId: 'client-1' });

    expect(clientsApiSpy.apiClientsIdGet).toHaveBeenCalledWith(
      expect.objectContaining({ id: 'client-1' }),
    );
    expect(fixture.componentInstance.isCurrentlyPaused()).toBe(false);
    expect(fixture.componentInstance.loading()).toBe(false);
  });

  it('loads the current client group pause status on init', async () => {
    const fixture = await createComponent({ clientGroupId: 'group-1' });

    expect(clientGroupsApiSpy.apiClientGroupsIdGet).toHaveBeenCalledWith(
      expect.objectContaining({ id: 'group-1' }),
    );
    expect(fixture.componentInstance.loading()).toBe(false);
  });

  it('pauseFor() calls the client pause endpoint with the given duration', async () => {
    const fixture = await createComponent({ clientId: 'client-1' });
    clientsApiSpy.apiClientsIdPausePost.mockReturnValue(
      of({ id: 'client-1', pausedUntilUtc: '2026-09-17T22:00:00Z', isCurrentlyPaused: true }),
    );

    await fixture.componentInstance.pauseFor(15);

    expect(clientsApiSpy.apiClientsIdPausePost).toHaveBeenCalledWith(
      expect.objectContaining({
        id: 'client-1',
        body: { durationMinutes: 15 },
      }),
    );
    expect(fixture.componentInstance.isCurrentlyPaused()).toBe(true);
    expect(notificationSpy.success).toHaveBeenCalled();
  });

  it('pauseFor() calls the client group pause endpoint with the given duration', async () => {
    const fixture = await createComponent({ clientGroupId: 'group-1' });
    clientGroupsApiSpy.apiClientGroupsIdPausePost.mockReturnValue(
      of({ id: 'group-1', pausedUntilUtc: '2026-09-17T23:00:00Z', isCurrentlyPaused: true }),
    );

    await fixture.componentInstance.pauseFor(60);

    expect(clientGroupsApiSpy.apiClientGroupsIdPausePost).toHaveBeenCalledWith(
      expect.objectContaining({
        id: 'group-1',
        body: { durationMinutes: 60 },
      }),
    );
    expect(fixture.componentInstance.isCurrentlyPaused()).toBe(true);
  });

  it('pauseUntilTomorrowMorning() submits a positive duration in minutes', async () => {
    const fixture = await createComponent({ clientId: 'client-1' });
    clientsApiSpy.apiClientsIdPausePost.mockReturnValue(
      of({ id: 'client-1', pausedUntilUtc: '2026-09-18T07:00:00Z', isCurrentlyPaused: true }),
    );

    await fixture.componentInstance.pauseUntilTomorrowMorning();

    const call = clientsApiSpy.apiClientsIdPausePost.mock.lastCall!;
    expect(call[0].body.durationMinutes).toBeGreaterThan(0);
  });

  it('resume() calls the client resume endpoint and clears the pause', async () => {
    const fixture = await createComponent({ clientId: 'client-1' });
    fixture.componentInstance.isCurrentlyPaused.set(true);
    clientsApiSpy.apiClientsIdResumePost.mockReturnValue(
      of({ id: 'client-1', pausedUntilUtc: null, isCurrentlyPaused: false }),
    );

    await fixture.componentInstance.resume();

    expect(clientsApiSpy.apiClientsIdResumePost).toHaveBeenCalledWith(
      expect.objectContaining({ id: 'client-1' }),
    );
    expect(fixture.componentInstance.isCurrentlyPaused()).toBe(false);
    expect(notificationSpy.success).toHaveBeenCalled();
  });

  it('resume() calls the client group resume endpoint', async () => {
    const fixture = await createComponent({ clientGroupId: 'group-1' });
    clientGroupsApiSpy.apiClientGroupsIdResumePost.mockReturnValue(
      of({ id: 'group-1', pausedUntilUtc: null, isCurrentlyPaused: false }),
    );

    await fixture.componentInstance.resume();

    expect(clientGroupsApiSpy.apiClientGroupsIdResumePost).toHaveBeenCalledWith(
      expect.objectContaining({ id: 'group-1' }),
    );
  });

  it('shows an error message when pausing fails', async () => {
    const fixture = await createComponent({ clientId: 'client-1' });
    clientsApiSpy.apiClientsIdPausePost.mockReturnValue(
      throwError(() => new HttpErrorResponse({ status: 400, error: 'boom' })),
    );

    await fixture.componentInstance.pauseFor(15);

    expect(fixture.componentInstance.errorMessage()).toBeTruthy();
  });

  it('pauseFor() ignores a non-positive duration without calling the API', async () => {
    const fixture = await createComponent({ clientId: 'client-1' });

    await fixture.componentInstance.pauseFor(0);

    expect(clientsApiSpy.apiClientsIdPausePost).not.toHaveBeenCalled();
  });
});
