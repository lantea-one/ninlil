import type { Mock } from 'vitest';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';
import { of, Subject, throwError } from 'rxjs';
import { HttpErrorResponse } from '@angular/common/http';
import { AuthService } from '../../../core/auth/auth.service';
import { ClientsService, ClientGroupsService, ForwardersService } from '../../../api-client';
import { NotificationService } from '../../../shared/notification/notification.service';
import { ForwarderFormComponent } from './forwarder-form.component';

function flushMicrotasks(): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, 0));
}

/**
 * These tests cover the forwarder form: create and edit, appending lines, naming known and typed
 * lines, bulk create with partial failure, errors and validation. TestBed with a spy-backed
 * `ForwardersService` and a stubbed route.
 */
describe('ForwarderFormComponent', () => {
  let forwardersApiSpy: {
    apiForwardersIdGet: Mock;
    apiForwardersPost: Mock;
    apiForwardersIdPut: Mock;
  };
  let notificationSpy: { success: Mock; error: Mock };
  let navigateSpy: Mock;

  let clients: Mock;
  let groups: Mock;

  /** Supplies the same client and group permissions as the target selectors. */
  async function createComponent(
    forwarderId: string | null,
    configureApis?: () => void,
    permissions = ['clients:read', 'clientgroups:read'],
  ) {
    clients = vi
      .fn()
      .mockReturnValue(of({ items: [{ id: 'laptop', displayName: 'Laptop' }], totalCount: 1 }));
    groups = vi
      .fn()
      .mockReturnValue(of({ items: [{ id: 'staff', name: 'Staff' }], totalCount: 1 }));
    forwardersApiSpy = {
      apiForwardersIdGet: vi.fn(),
      apiForwardersPost: vi.fn(),
      apiForwardersIdPut: vi.fn(),
    };
    notificationSpy = { success: vi.fn(), error: vi.fn() };

    configureApis?.();

    await TestBed.configureTestingModule({
      imports: [ForwarderFormComponent],
      providers: [
        provideRouter([]),
        {
          provide: AuthService,
          useValue: { hasPermission: (p: string) => permissions.includes(p) },
        },
        { provide: ClientsService, useValue: { apiClientsGet: clients } },
        { provide: ClientGroupsService, useValue: { apiClientGroupsGet: groups } },
        { provide: ForwardersService, useValue: forwardersApiSpy },
        { provide: NotificationService, useValue: notificationSpy },
        {
          provide: ActivatedRoute,
          useValue: {
            snapshot: { paramMap: convertToParamMap(forwarderId ? { id: forwarderId } : {}) },
          },
        },
      ],
    }).compileComponents();

    navigateSpy = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);

    const fixture = TestBed.createComponent(ForwarderFormComponent);
    fixture.detectChanges();
    await flushMicrotasks();
    fixture.detectChanges();
    return fixture;
  }

  it('create mode: does not load any forwarder', async () => {
    const fixture = await createComponent(null);

    expect(fixture.componentInstance.isEditMode).toBe(false);
    expect(forwardersApiSpy.apiForwardersIdGet).not.toHaveBeenCalled();
  });

  it('preserves a saved client when its directory is unavailable', async () => {
    const fixture = await createComponent(
      'forwarder-1',
      () => {
        forwardersApiSpy.apiForwardersIdGet.mockReturnValue(
          of({ name: 'Private', definitionString: '203.0.113.5', clientId: 'saved-client' }),
        );
        forwardersApiSpy.apiForwardersIdPut.mockReturnValue(of(undefined));
      },
      [],
    );
    await fixture.componentInstance.save();
    expect(clients).not.toHaveBeenCalled();
    expect(groups).not.toHaveBeenCalled();
    expect(forwardersApiSpy.apiForwardersIdPut).toHaveBeenCalledWith({
      id: 'forwarder-1',
      body: expect.objectContaining({ clientId: 'saved-client', clientGroupId: null }),
    });
  });

  it('requires an explicit target and applies the selected client to every line', async () => {
    const fixture = await createComponent(null, () => {
      forwardersApiSpy.apiForwardersPost.mockReturnValue(of({ id: 'created' }));
    });
    const component = fixture.componentInstance;
    component.form.patchValue({ name: 'Private', definitionString: '1.1.1.1\n203.0.113.5' });
    const scope = fixture.nativeElement.querySelector('#forwarder-scope') as HTMLSelectElement;
    scope.value = 'client';
    scope.dispatchEvent(new Event('change'));
    await flushMicrotasks();
    fixture.detectChanges();
    expect(component.form.invalid).toBe(true);
    await component.save();
    expect(forwardersApiSpy.apiForwardersPost).not.toHaveBeenCalled();
    const target = fixture.nativeElement.querySelector('#forwarder-owner') as HTMLSelectElement;
    expect(target.textContent).toContain('Laptop');
    target.value = 'laptop';
    target.dispatchEvent(new Event('change'));
    await component.save();
    expect(forwardersApiSpy.apiForwardersPost).toHaveBeenCalledTimes(2);
    expect(forwardersApiSpy.apiForwardersPost.mock.calls[0][0].body.name).toBe('Private 1');
    for (const [request] of forwardersApiSpy.apiForwardersPost.mock.calls) {
      expect(request.body).toMatchObject({ clientId: 'laptop', clientGroupId: null });
    }
    expect(groups).not.toHaveBeenCalled();
  });

  it('offers later pages and clears the old target when switching between scopes', async () => {
    const fixture = await createComponent('forwarder-1', () => {
      forwardersApiSpy.apiForwardersIdGet.mockReturnValue(
        of({ name: 'Private', definitionString: '203.0.113.5', clientId: 'saved-client' }),
      );
      forwardersApiSpy.apiForwardersIdPut.mockReturnValue(of(undefined));
      groups.mockReturnValueOnce(of({ items: [{ id: 'first', name: 'Visitors' }], totalCount: 2 }));
    });
    const component = fixture.componentInstance;
    expect(component.form.controls.ownerId.value).toBe('saved-client');
    expect(fixture.nativeElement.textContent).toContain('Saved target (saved-client)');
    component.form.controls.scope.setValue('group');
    await flushMicrotasks();
    expect(component.form.invalid).toBe(true);
    expect(component.moreOwners()).toBe(true);
    await component.loadOwners();
    expect(groups).toHaveBeenLastCalledWith({ skip: 1, take: 100 });
    expect(component.moreOwners()).toBe(false);
    component.form.controls.ownerId.setValue('staff');
    await component.save();
    expect(forwardersApiSpy.apiForwardersIdPut.mock.calls[0][0].body).toMatchObject({
      clientId: null,
      clientGroupId: 'staff',
    });
    component.form.controls.scope.setValue('global');
    await component.save();
    expect(forwardersApiSpy.apiForwardersIdPut.mock.calls[1][0].body).toMatchObject({
      clientId: null,
      clientGroupId: null,
    });
  });

  it('discards late client results after the operator switches to a group', async () => {
    const late = new Subject<unknown>();
    const fixture = await createComponent(null, () => clients.mockReturnValue(late));
    const component = fixture.componentInstance;
    component.form.controls.scope.setValue('client');
    component.form.controls.scope.setValue('group');
    await flushMicrotasks();
    late.next({ items: [{ id: 'other-client', displayName: 'Other client' }] });
    await flushMicrotasks();
    expect(component.owners().map((owner) => owner.id)).toEqual(['staff']);
  });

  it('leaves a saved group intact when the group directory fails to load', async () => {
    const fixture = await createComponent(
      'forwarder-1',
      () => {
        forwardersApiSpy.apiForwardersIdGet.mockReturnValue(
          of({ name: 'Private', definitionString: '203.0.113.5', clientGroupId: 'staff' }),
        );
        forwardersApiSpy.apiForwardersIdPut.mockReturnValue(of(undefined));
        groups.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 403 })));
      },
      ['clientgroups:read'],
    );
    expect(fixture.componentInstance.ownerError()).toBeTruthy();
    expect(
      fixture.nativeElement.querySelector('#forwarder-scope option[value="client"]'),
    ).toBeNull();
    await fixture.componentInstance.save();
    expect(forwardersApiSpy.apiForwardersIdPut.mock.calls[0][0].body).toMatchObject({
      clientId: null,
      clientGroupId: 'staff',
    });
  });

  it('cannot replace a scoped forwarder with global defaults when its initial GET fails', async () => {
    const fixture = await createComponent('forwarder-1', () => {
      forwardersApiSpy.apiForwardersIdGet.mockReturnValue(
        throwError(() => new HttpErrorResponse({ status: 503 })),
      );
    });
    fixture.componentInstance.form.patchValue({ name: 'Example', definitionString: '203.0.113.1' });
    await fixture.componentInstance.save();
    expect(forwardersApiSpy.apiForwardersIdPut).not.toHaveBeenCalled();
    expect(fixture.componentInstance.form.disabled).toBe(true);
  });

  it('edit mode: loads the existing forwarder and populates every field', async () => {
    const fixture = await createComponent('forwarder-1', () => {
      forwardersApiSpy.apiForwardersIdGet.mockReturnValue(
        of({
          id: 'forwarder-1',
          name: 'cloudflare',
          definitionString: '1.1.1.1',
          sortOrder: 5,
          isDisabled: false,
        }),
      );
    });

    expect(fixture.componentInstance.form.controls.definitionString.value).toBe('1.1.1.1');
    expect(fixture.componentInstance.form.controls.sortOrder.value).toBe(5);
  });

  it('save() in create mode POSTs the built request and navigates back to the list', async () => {
    // 203.0.113.5 is an RFC 5737 documentation address, not a known resolver, so this tests the
    // typed single-line path, which uses the 'name' field. The known-resolver naming has its own
    // test below.
    const fixture = await createComponent(null, () => {
      forwardersApiSpy.apiForwardersPost.mockReturnValue(of({ id: 'new-forwarder' }));
    });
    fixture.componentInstance.form.patchValue({
      name: 'cloudflare',
      definitionString: '203.0.113.5',
    });

    await fixture.componentInstance.save();

    expect(forwardersApiSpy.apiForwardersPost).toHaveBeenCalledWith({
      body: expect.objectContaining({
        name: 'cloudflare',
        definitionString: '203.0.113.5',
        clientId: null,
        clientGroupId: null,
      }),
    });
    expect(navigateSpy).toHaveBeenCalledWith(['/forwarders']);
  });

  it("save() in create mode with a line matching a known resolver derives that resolver's own name, regardless of how the line was entered", async () => {
    const fixture = await createComponent(null, () => {
      forwardersApiSpy.apiForwardersPost.mockReturnValue(of({ id: 'new-forwarder' }));
    });
    // A typed line equal to Cloudflare's plain endpoint looks the same as a picked one, so it
    // takes the known option's name; the 'name' field is filled in only to show it is ignored.
    fixture.componentInstance.form.patchValue({ name: 'ignored', definitionString: '1.1.1.1' });

    await fixture.componentInstance.save();

    expect(forwardersApiSpy.apiForwardersPost).toHaveBeenCalledWith({
      body: expect.objectContaining({
        name: 'Cloudflare (Plain)',
        definitionString: '1.1.1.1',
      }),
    });
    expect(navigateSpy).toHaveBeenCalledWith(['/forwarders']);
  });

  it('appendLine() adds a known resolver value as a new textarea line without replacing existing content', async () => {
    const fixture = await createComponent(null);
    fixture.componentInstance.form.controls.definitionString.setValue('203.0.113.5');

    fixture.componentInstance.appendLine('tls://1.1.1.1');

    expect(fixture.componentInstance.form.controls.definitionString.value).toBe(
      '203.0.113.5\ntls://1.1.1.1',
    );
  });

  it('appendLine() skips an exact duplicate of an existing line', async () => {
    const fixture = await createComponent(null);
    fixture.componentInstance.form.controls.definitionString.setValue('1.1.1.1');

    fixture.componentInstance.appendLine('1.1.1.1');

    expect(fixture.componentInstance.form.controls.definitionString.value).toBe('1.1.1.1');
  });

  it('save() in create mode with multiple lines POSTs one forwarder per non-blank line, deriving a numbered name for each unmatched line', async () => {
    const fixture = await createComponent(null, () => {
      forwardersApiSpy.apiForwardersPost.mockReturnValue(of({ id: 'created' }));
    });
    fixture.componentInstance.form.patchValue({
      name: 'custom',
      definitionString: '1.1.1.1\n203.0.113.5\n203.0.113.6',
    });

    await fixture.componentInstance.save();

    expect(forwardersApiSpy.apiForwardersPost).toHaveBeenCalledTimes(3);
    expect(forwardersApiSpy.apiForwardersPost.mock.calls[0][0].body).toEqual(
      expect.objectContaining({ name: 'Cloudflare (Plain)', definitionString: '1.1.1.1' }),
    );
    expect(forwardersApiSpy.apiForwardersPost.mock.calls[1][0].body).toEqual(
      expect.objectContaining({ name: 'custom 2', definitionString: '203.0.113.5' }),
    );
    expect(forwardersApiSpy.apiForwardersPost.mock.calls[2][0].body).toEqual(
      expect.objectContaining({ name: 'custom 3', definitionString: '203.0.113.6' }),
    );
    expect(navigateSpy).toHaveBeenCalledWith(['/forwarders']);
  });

  it('save() in create mode with multiple lines reports a partial failure clearly and keeps only the failed lines for retry', async () => {
    const fixture = await createComponent(null, () => {
      forwardersApiSpy.apiForwardersPost.mockImplementation(
        (args: { body: { definitionString: string } }) =>
          args.body.definitionString === '203.0.113.5'
            ? throwError(
                () =>
                  new HttpErrorResponse({
                    status: 409,
                    error: "A forwarder named 'custom 2' already exists.",
                  }),
              )
            : of({ id: 'created' }),
      );
    });
    fixture.componentInstance.form.patchValue({
      name: 'custom',
      definitionString: '203.0.113.6\n203.0.113.5',
    });

    await fixture.componentInstance.save();

    expect(forwardersApiSpy.apiForwardersPost).toHaveBeenCalledTimes(2);
    expect(navigateSpy).not.toHaveBeenCalled();
    expect(fixture.componentInstance.errorMessage()).toContain('1 of 2 forwarders created');
    expect(fixture.componentInstance.errorMessage()).toContain('203.0.113.5');
    expect(fixture.componentInstance.errorMessage()).toContain(
      "A forwarder named 'custom 2' already exists.",
    );
    expect(fixture.componentInstance.form.controls.definitionString.value).toBe('203.0.113.5');
    expect(notificationSpy.success).toHaveBeenCalledWith('1 of 2 forwarders created.');
  });

  it('save() in edit mode PUTs the built request', async () => {
    const fixture = await createComponent('forwarder-1', () => {
      forwardersApiSpy.apiForwardersIdGet.mockReturnValue(
        of({ id: 'forwarder-1', name: 'cloudflare', definitionString: '1.1.1.1' }),
      );
      forwardersApiSpy.apiForwardersIdPut.mockReturnValue(of(undefined));
    });

    await fixture.componentInstance.save();

    expect(forwardersApiSpy.apiForwardersIdPut).toHaveBeenCalledWith({
      id: 'forwarder-1',
      body: expect.objectContaining({ name: 'cloudflare' }),
    });
    expect(navigateSpy).toHaveBeenCalledWith(['/forwarders']);
  });

  it('shows an error message and does not navigate when saving fails', async () => {
    const fixture = await createComponent(null, () => {
      forwardersApiSpy.apiForwardersPost.mockReturnValue(
        throwError(
          () =>
            new HttpErrorResponse({
              status: 400,
              error: "'garbage' is not a valid forwarder definition.",
            }),
        ),
      );
    });
    fixture.componentInstance.form.patchValue({ name: 'x', definitionString: 'garbage' });

    await fixture.componentInstance.save();

    expect(fixture.componentInstance.errorMessage()).toBe(
      "'garbage' is not a valid forwarder definition.",
    );
    expect(navigateSpy).not.toHaveBeenCalled();
  });

  it('save() does nothing while the form is invalid', async () => {
    const fixture = await createComponent(null);
    fixture.componentInstance.form.patchValue({ name: '', definitionString: '' });

    await fixture.componentInstance.save();

    expect(forwardersApiSpy.apiForwardersPost).not.toHaveBeenCalled();
  });

  it('save() retrying the failed line of a three-line bulk create reuses the number the line had, not its new position', async () => {
    let failSecond = true;
    const fixture = await createComponent(null, () => {
      forwardersApiSpy.apiForwardersPost.mockImplementation(
        (args: { body: { definitionString: string } }) =>
          args.body.definitionString === '203.0.113.2' && failSecond
            ? throwError(() => new HttpErrorResponse({ status: 500, error: 'boom' }))
            : of({ id: 'created' }),
      );
    });
    fixture.componentInstance.form.patchValue({
      name: 'custom',
      definitionString: '203.0.113.1\n203.0.113.2\n203.0.113.3',
    });
    await fixture.componentInstance.save();
    expect(fixture.componentInstance.form.controls.definitionString.value).toBe('203.0.113.2');

    failSecond = false;
    forwardersApiSpy.apiForwardersPost.mockClear();
    await fixture.componentInstance.save();

    expect(forwardersApiSpy.apiForwardersPost).toHaveBeenCalledTimes(1);
    expect(forwardersApiSpy.apiForwardersPost).toHaveBeenCalledWith({
      body: expect.objectContaining({
        name: 'custom 2',
        definitionString: '203.0.113.2',
      }),
    });
  });

  it('save() gives a line added before a retry the next unused number', async () => {
    const fixture = await createComponent(null, () => {
      forwardersApiSpy.apiForwardersPost.mockImplementation(
        (args: { body: { definitionString: string } }) =>
          args.body.definitionString === '203.0.113.2'
            ? throwError(() => new HttpErrorResponse({ status: 500, error: 'boom' }))
            : of({ id: 'created' }),
      );
    });
    fixture.componentInstance.form.patchValue({
      name: 'custom',
      definitionString: '203.0.113.1\n203.0.113.2',
    });
    await fixture.componentInstance.save();

    fixture.componentInstance.form.patchValue({ definitionString: '203.0.113.2\n203.0.113.9' });
    forwardersApiSpy.apiForwardersPost.mockClear();
    await fixture.componentInstance.save();

    const names = forwardersApiSpy.apiForwardersPost.mock.calls.map(
      (args: unknown[]) => (args[0] as { body: { name: string } }).body.name,
    );
    expect(names).toEqual(['custom 2', 'custom 3']);
  });
});
