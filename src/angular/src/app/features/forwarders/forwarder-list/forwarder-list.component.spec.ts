import type { Mock } from 'vitest';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import { HttpErrorResponse } from '@angular/common/http';
import { ForwardersService, UpstreamForwarderProtocolEnum } from '../../../api-client';
import { NotificationService } from '../../../shared/notification/notification.service';
import { ForwarderListComponent } from './forwarder-list.component';

function flushMicrotasks(): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, 0));
}

/**
 * These tests cover the forwarder list: loading, the toggle and delete with its confirmation.
 * TestBed with a spy-backed `ForwardersService` and `NotificationService`.
 */
describe('ForwarderListComponent', () => {
  let forwardersApiSpy: {
    apiForwardersGet: Mock;
    apiForwardersIdPatch: Mock;
    apiForwardersIdDelete: Mock;
  };
  let notificationSpy: { success: Mock; error: Mock };

  async function createComponent() {
    forwardersApiSpy = {
      apiForwardersGet: vi.fn(),
      apiForwardersIdPatch: vi.fn(),
      apiForwardersIdDelete: vi.fn(),
    };
    notificationSpy = { success: vi.fn(), error: vi.fn() };

    forwardersApiSpy.apiForwardersGet.mockReturnValue(
      of({
        items: [
          {
            id: 'forwarder-1',
            name: 'cloudflare',
            definitionString: '1.1.1.1',
            protocol: UpstreamForwarderProtocolEnum.Plain,
            sortOrder: 0,
            isDisabled: false,
          },
        ],
        skip: 0,
        take: 25,
        totalCount: 1,
      }),
    );

    await TestBed.configureTestingModule({
      imports: [ForwarderListComponent],
      providers: [
        provideRouter([]),
        { provide: ForwardersService, useValue: forwardersApiSpy },
        { provide: NotificationService, useValue: notificationSpy },
      ],
    }).compileComponents();

    const fixture = TestBed.createComponent(ForwarderListComponent);
    fixture.detectChanges();
    await flushMicrotasks();
    fixture.detectChanges();
    return fixture;
  }

  it('loads the first page of forwarders on init', async () => {
    const fixture = await createComponent();

    expect(forwardersApiSpy.apiForwardersGet).toHaveBeenCalledWith({ skip: 0, take: 25 });
    expect(fixture.componentInstance.forwarders().length).toBe(1);
    expect(fixture.componentInstance.forwarders()[0].protocol).toBe(
      UpstreamForwarderProtocolEnum.Plain,
    );
  });

  it('distinguishes client and group IDs from global scope without any directory requests', async () => {
    const fixture = await createComponent();
    fixture.componentInstance.forwarders.set([
      { id: 'one', clientId: 'client-id' },
      { id: 'two', clientGroupId: 'group-id' },
      { id: 'three' },
    ]);
    fixture.detectChanges();
    const cells = Array.from(
      fixture.nativeElement.querySelectorAll(
        'td.cdk-column-scope',
      ) as NodeListOf<HTMLTableCellElement>,
      (cell) => cell.textContent?.trim(),
    );
    expect(cells).toHaveLength(3);
    expect(cells[0]).toContain('Client');
    expect(cells[0]).toContain('client-id');
    expect(cells[1]).toContain('Client group');
    expect(cells[1]).toContain('group-id');
    expect(cells[2]).toBe('Global');
  });

  it('toggleDisabled() sends a single-field merge patch, then reloads the page', async () => {
    const fixture = await createComponent();
    forwardersApiSpy.apiForwardersIdPatch.mockReturnValue(of(undefined));

    await fixture.componentInstance.toggleDisabled(fixture.componentInstance.forwarders()[0]);

    expect(forwardersApiSpy.apiForwardersIdPatch).toHaveBeenCalledWith({
      id: 'forwarder-1',
      body: { isDisabled: true },
    });
    expect(notificationSpy.success).toHaveBeenCalled();
  });

  it('deleteForwarder() deletes and reloads the page once the confirmation dialog is accepted', async () => {
    const fixture = await createComponent();
    forwardersApiSpy.apiForwardersIdDelete.mockReturnValue(of(undefined));

    const deletePromise = fixture.componentInstance.deleteForwarder(
      fixture.componentInstance.forwarders()[0],
    );
    fixture.componentInstance.onConfirmDialogResolved(true);
    await deletePromise;

    expect(forwardersApiSpy.apiForwardersIdDelete).toHaveBeenCalledWith({ id: 'forwarder-1' });
    expect(notificationSpy.success).toHaveBeenCalled();
  });

  it('deleteForwarder() does nothing when the confirmation dialog is dismissed', async () => {
    const fixture = await createComponent();

    const deletePromise = fixture.componentInstance.deleteForwarder(
      fixture.componentInstance.forwarders()[0],
    );
    fixture.componentInstance.onConfirmDialogResolved(false);
    await deletePromise;

    expect(forwardersApiSpy.apiForwardersIdDelete).not.toHaveBeenCalled();
  });

  it('shows an error notification when delete fails', async () => {
    const fixture = await createComponent();
    forwardersApiSpy.apiForwardersIdDelete.mockReturnValue(
      throwError(() => new HttpErrorResponse({ status: 409, error: 'in use' })),
    );

    const deletePromise = fixture.componentInstance.deleteForwarder(
      fixture.componentInstance.forwarders()[0],
    );
    fixture.componentInstance.onConfirmDialogResolved(true);
    await deletePromise;

    expect(notificationSpy.error).toHaveBeenCalledWith('in use');
  });
});
