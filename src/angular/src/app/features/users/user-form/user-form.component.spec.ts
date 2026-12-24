import type { Mock } from 'vitest';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';
import { HttpErrorResponse } from '@angular/common/http';
import { of, throwError } from 'rxjs';
import { PermissionsService, RolesService, UsersService, ZonesService } from '../../../api-client';
import { NotificationService } from '../../../shared/notification/notification.service';
import { UserFormComponent } from './user-form.component';
import { AuthService } from '../../../core/auth/auth.service';

function flushMicrotasks(): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, 0));
}

/**
 * These tests cover the user form: create and edit (user name locked), the role list with and
 * without `roles:read`, role and permission toggles with rollback, errors and validation. TestBed
 * with spy-backed users, roles and permissions APIs and a fake `AuthService`.
 */
describe('UserFormComponent', () => {
  // The permissions the test user lacks. It holds all others, so a test sees the page as an
  // administrator would unless it denies something first.
  let deniedPermissions: string[] = [];
  beforeEach(() => (deniedPermissions = []));

  let usersApiSpy: {
    apiUsersIdGet: Mock;
    apiUsersPost: Mock;
    apiUsersIdPut: Mock;
    apiUsersIdRolesPost: Mock;
    apiUsersIdRolesRoleNameDelete: Mock;
    apiUsersIdPermissionsPost: Mock;
    apiUsersIdPermissionsDelete: Mock;
  };
  let zonesApiSpy: { apiZonesGet: Mock };
  let rolesApiSpy: { apiRolesGet: Mock };
  let permissionsApiSpy: { apiPermissionsGet: Mock };
  let notificationSpy: { success: Mock; error: Mock };
  let navigateSpy: Mock;

  async function createComponent(
    userId: string | null,
    configureApis?: () => void,
    currentUserId?: string,
  ) {
    usersApiSpy = {
      apiUsersIdGet: vi.fn(),
      apiUsersPost: vi.fn(),
      apiUsersIdPut: vi.fn(),
      apiUsersIdRolesPost: vi.fn(),
      apiUsersIdRolesRoleNameDelete: vi.fn(),
      apiUsersIdPermissionsPost: vi.fn(),
      apiUsersIdPermissionsDelete: vi.fn(),
    };
    zonesApiSpy = { apiZonesGet: vi.fn().mockReturnValue(of({ items: [], totalCount: 0 })) };
    rolesApiSpy = { apiRolesGet: vi.fn() };
    rolesApiSpy.apiRolesGet.mockReturnValue(
      of({
        items: [{ id: 'role-1', name: 'dns-operator', description: 'd', permissions: [] }],
        skip: 0,
        take: 500,
        totalCount: 1,
      }),
    );
    permissionsApiSpy = { apiPermissionsGet: vi.fn() };
    permissionsApiSpy.apiPermissionsGet.mockReturnValue(of(['zones:read', 'zones:write']));
    notificationSpy = { success: vi.fn(), error: vi.fn() };

    configureApis?.();

    await TestBed.configureTestingModule({
      imports: [UserFormComponent],
      providers: [
        provideRouter([]),
        { provide: UsersService, useValue: usersApiSpy },
        { provide: ZonesService, useValue: zonesApiSpy },
        { provide: RolesService, useValue: rolesApiSpy },
        { provide: PermissionsService, useValue: permissionsApiSpy },
        { provide: NotificationService, useValue: notificationSpy },
        {
          provide: ActivatedRoute,
          useValue: { snapshot: { paramMap: convertToParamMap(userId ? { id: userId } : {}) } },
        },
      ],
    }).compileComponents();

    navigateSpy = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);

    vi.spyOn(TestBed.inject(AuthService), 'hasPermission').mockImplementation(
      (permission: string) => !deniedPermissions.includes(permission),
    );
    if (currentUserId) {
      TestBed.inject(AuthService).applySsoAccessToken(
        `x.${btoa(JSON.stringify({ sub: currentUserId }))}.x`,
      );
    }
    const fixture = TestBed.createComponent(UserFormComponent);
    fixture.detectChanges();
    await flushMicrotasks();
    fixture.detectChanges();
    return fixture;
  }

  it('create mode: requires a password and does not load an existing account', async () => {
    const fixture = await createComponent(null);

    expect(fixture.componentInstance.isEditMode).toBe(false);
    expect(usersApiSpy.apiUsersIdGet).not.toHaveBeenCalled();
    expect(fixture.componentInstance.form.controls.password.hasError('required')).toBe(true);
  });

  it('edit mode: loads the account, disables userName, and loads roles/permissions', async () => {
    const fixture = await createComponent('user-1', () => {
      usersApiSpy.apiUsersIdGet.mockReturnValue(
        of({
          id: 'user-1',
          userName: 'jsmith',
          email: 'jsmith@example.com',
          displayName: 'J Smith',
          isDisabled: false,
          twoFactorEnabled: false,
          roles: ['dns-operator'],
          directPermissions: ['zones:read'],
        }),
      );
    });

    expect(fixture.componentInstance.isEditMode).toBe(true);
    expect(fixture.componentInstance.form.controls.userName.disabled).toBe(true);
    expect(fixture.componentInstance.form.controls.email.value).toBe('jsmith@example.com');
    expect(fixture.componentInstance.assignedRoleNames()).toEqual(['dns-operator']);
    expect(fixture.componentInstance.grantedPermissions()).toEqual(['zones:read']);
  });

  it('edit mode without roles:read: skips the role list, still loads the permission picker, and says why', async () => {
    deniedPermissions = ['roles:read'];
    const fixture = await createComponent('user-1', () => {
      usersApiSpy.apiUsersIdGet.mockReturnValue(
        of({
          id: 'user-1',
          userName: 'jsmith',
          email: 'jsmith@example.com',
          displayName: 'J Smith',
          isDisabled: false,
          twoFactorEnabled: false,
          roles: ['dns-operator'],
          directPermissions: [],
        }),
      );
    });

    expect(rolesApiSpy.apiRolesGet).not.toHaveBeenCalled();
    expect(notificationSpy.error).not.toHaveBeenCalled();
    expect(fixture.componentInstance.rolesUnavailable()).toBe(true);
    expect(fixture.componentInstance.allPermissions()).toEqual(['zones:read', 'zones:write']);
    const note: HTMLElement | null = fixture.nativeElement.querySelector(
      '[data-testid="roles-unavailable"]',
    );
    expect(note?.textContent).toContain('dns-operator');
  });

  it('save() in create mode POSTs the new account, then navigates to the list', async () => {
    const fixture = await createComponent(null, () => {
      usersApiSpy.apiUsersPost.mockReturnValue(of({ id: 'user-1' }));
    });
    fixture.componentInstance.form.patchValue({
      userName: 'jsmith',
      password: 'Password-1234!',
      email: 'jsmith@example.com',
      displayName: 'J Smith',
    });

    await fixture.componentInstance.save();

    expect(usersApiSpy.apiUsersPost).toHaveBeenCalledWith({
      body: {
        userName: 'jsmith',
        password: 'Password-1234!',
        email: 'jsmith@example.com',
        displayName: 'J Smith',
      },
    });
    expect(navigateSpy).toHaveBeenCalledWith(['/users']);
  });

  it('save() in edit mode PUTs only displayName/email/isDisabled', async () => {
    const fixture = await createComponent('user-1', () => {
      usersApiSpy.apiUsersIdGet.mockReturnValue(
        of({
          id: 'user-1',
          userName: 'jsmith',
          email: 'old@example.com',
          displayName: 'Old Name',
          isDisabled: false,
          twoFactorEnabled: false,
          roles: [],
          directPermissions: [],
        }),
      );
      usersApiSpy.apiUsersIdPut.mockReturnValue(of(undefined));
    });
    fixture.componentInstance.form.patchValue({ displayName: 'New Name', isDisabled: true });

    await fixture.componentInstance.save();

    expect(usersApiSpy.apiUsersIdPut).toHaveBeenCalledWith({
      id: 'user-1',
      body: {
        displayName: 'New Name',
        email: 'old@example.com',
        isDisabled: true,
      },
    });
    expect(navigateSpy).toHaveBeenCalledWith(['/users']);
  });

  it('onRoleToggled() grants a role and keeps the optimistic update on success', async () => {
    const fixture = await createComponent('user-1', () => {
      usersApiSpy.apiUsersIdGet.mockReturnValue(
        of({
          id: 'user-1',
          userName: 'jsmith',
          email: 'e',
          displayName: 'd',
          isDisabled: false,
          twoFactorEnabled: false,
          roles: [],
          directPermissions: [],
        }),
      );
      usersApiSpy.apiUsersIdRolesPost.mockReturnValue(of(undefined));
    });

    await fixture.componentInstance.onRoleToggled('dns-operator', {
      target: { checked: true },
    } as unknown as Event);

    expect(usersApiSpy.apiUsersIdRolesPost).toHaveBeenCalledWith({
      id: 'user-1',
      body: { roleName: 'dns-operator' },
    });
    expect(fixture.componentInstance.assignedRoleNames()).toEqual(['dns-operator']);
  });

  it('onRoleToggled() revokes a role via DELETE using the role name in the URL', async () => {
    const fixture = await createComponent('user-1', () => {
      usersApiSpy.apiUsersIdGet.mockReturnValue(
        of({
          id: 'user-1',
          userName: 'jsmith',
          email: 'e',
          displayName: 'd',
          isDisabled: false,
          twoFactorEnabled: false,
          roles: ['dns-operator'],
          directPermissions: [],
        }),
      );
      usersApiSpy.apiUsersIdRolesRoleNameDelete.mockReturnValue(of(undefined));
    });
    await flushMicrotasks();

    await fixture.componentInstance.onRoleToggled('dns-operator', {
      target: { checked: false },
    } as unknown as Event);

    expect(usersApiSpy.apiUsersIdRolesRoleNameDelete).toHaveBeenCalledWith({
      id: 'user-1',
      roleName: 'dns-operator',
    });
    expect(fixture.componentInstance.assignedRoleNames()).toEqual([]);
  });

  it('onRoleToggled() reverts the optimistic update and notifies on failure', async () => {
    const fixture = await createComponent('user-1', () => {
      usersApiSpy.apiUsersIdGet.mockReturnValue(
        of({
          id: 'user-1',
          userName: 'jsmith',
          email: 'e',
          displayName: 'd',
          isDisabled: false,
          twoFactorEnabled: false,
          roles: [],
          directPermissions: [],
        }),
      );
      usersApiSpy.apiUsersIdRolesPost.mockReturnValue(
        throwError(() => new HttpErrorResponse({ status: 500 })),
      );
    });

    await fixture.componentInstance.onRoleToggled('dns-operator', {
      target: { checked: true },
    } as unknown as Event);

    expect(fixture.componentInstance.assignedRoleNames()).toEqual([]);
    expect(notificationSpy.error).toHaveBeenCalled();
  });

  it('onPermissionToggled() grants a direct permission immediately', async () => {
    const fixture = await createComponent('user-1', () => {
      usersApiSpy.apiUsersIdGet.mockReturnValue(
        of({
          id: 'user-1',
          userName: 'jsmith',
          email: 'e',
          displayName: 'd',
          isDisabled: false,
          twoFactorEnabled: false,
          roles: [],
          directPermissions: [],
        }),
      );
      usersApiSpy.apiUsersIdPermissionsPost.mockReturnValue(of(undefined));
    });

    await fixture.componentInstance.onPermissionToggled({
      permission: 'zones:read',
      checked: true,
    });

    expect(usersApiSpy.apiUsersIdPermissionsPost).toHaveBeenCalledWith({
      id: 'user-1',
      body: { permission: 'zones:read' },
    });
    expect(fixture.componentInstance.grantedPermissions()).toEqual(['zones:read']);
  });

  it('save() does nothing while the form is invalid', async () => {
    const fixture = await createComponent(null);
    fixture.componentInstance.form.patchValue({ userName: '', password: '' });

    await fixture.componentInstance.save();

    expect(usersApiSpy.apiUsersPost).not.toHaveBeenCalled();
  });

  it('shows an error message and does not navigate when saving fails', async () => {
    const fixture = await createComponent(null, () => {
      usersApiSpy.apiUsersPost.mockReturnValue(
        throwError(
          () =>
            new HttpErrorResponse({ status: 409, error: "A user named 'jsmith' already exists." }),
        ),
      );
    });
    fixture.componentInstance.form.patchValue({
      userName: 'jsmith',
      password: 'Password-1234!',
    });

    await fixture.componentInstance.save();

    expect(fixture.componentInstance.errorMessage()).toBe("A user named 'jsmith' already exists.");
    expect(navigateSpy).not.toHaveBeenCalled();
  });

  it('sends an empty list when a new account is explicitly limited to no zones', async () => {
    const fixture = await createComponent(null, () => {
      usersApiSpy.apiUsersPost.mockReturnValue(of({ id: 'user-1' }));
    });
    fixture.componentInstance.form.patchValue({ userName: 'jsmith', password: 'test-password' });
    const checkbox: HTMLInputElement | null =
      fixture.nativeElement.querySelector('#user-limit-zones');
    expect(checkbox).not.toBeNull();
    checkbox?.click();
    await flushMicrotasks();

    await fixture.componentInstance.save();

    expect(usersApiSpy.apiUsersPost).toHaveBeenCalledWith({
      body: expect.objectContaining({ allowedZoneIds: [] }),
    });
  });

  it('omits grants on profile edits when zone listing fails', async () => {
    const fixture = await createComponent('user-1', () => {
      usersApiSpy.apiUsersIdGet.mockReturnValue(
        of({ id: 'user-1', userName: 'jsmith', allowedZoneIds: ['stale-zone'] }),
      );
      usersApiSpy.apiUsersIdPut.mockReturnValue(of(undefined));
      zonesApiSpy.apiZonesGet.mockReturnValue(
        throwError(() => new HttpErrorResponse({ status: 403 })),
      );
    });

    expect(fixture.nativeElement.querySelector('[data-testid="user-zones-error"]')).not.toBeNull();
    await fixture.componentInstance.save();

    expect(usersApiSpy.apiUsersIdPut).toHaveBeenCalledOnce();
    expect(usersApiSpy.apiUsersIdPut.mock.calls[0][0].body).not.toHaveProperty('allowedZoneIds');
  });

  it('keeps selections across pages and lets the editor remove a stale ID', async () => {
    const fixture = await createComponent('user-1', () => {
      usersApiSpy.apiUsersIdGet.mockReturnValue(
        of({ id: 'user-1', userName: 'jsmith', allowedZoneIds: ['deleted-zone'] }),
      );
      usersApiSpy.apiUsersIdPut.mockReturnValue(of(undefined));
      zonesApiSpy.apiZonesGet.mockImplementation(({ skip }) =>
        of({
          items:
            skip === 0
              ? [{ id: 'first-zone', name: 'one.example' }]
              : [{ id: 'second-zone', name: 'two.example' }],
          totalCount: 26,
        }),
      );
    });
    const root: HTMLElement = fixture.nativeElement;
    root.querySelector<HTMLInputElement>('#user-zone-first-zone')?.click();
    root.querySelector<HTMLButtonElement>('[aria-label="Next page"]')?.click();
    await flushMicrotasks();
    fixture.detectChanges();
    expect(root.querySelector('#user-zone-first-zone')).toBeNull();
    root.querySelector<HTMLInputElement>('#user-zone-second-zone')?.click();
    fixture.detectChanges();
    root.querySelector<HTMLButtonElement>('[aria-label="Remove zone deleted-zone"]')?.click();
    await fixture.componentInstance.save();

    expect(zonesApiSpy.apiZonesGet).toHaveBeenLastCalledWith({ skip: 25, take: 25 });
    expect(usersApiSpy.apiUsersIdPut).toHaveBeenCalledWith({
      id: 'user-1',
      body: expect.objectContaining({ allowedZoneIds: ['first-zone', 'second-zone'] }),
    });
  });

  it('sends null only when an editor explicitly removes an existing restriction', async () => {
    const fixture = await createComponent('user-1', () => {
      usersApiSpy.apiUsersIdGet.mockReturnValue(
        of({ id: 'user-1', userName: 'jsmith', allowedZoneIds: [] }),
      );
      usersApiSpy.apiUsersIdPut.mockReturnValue(of(undefined));
    });

    await fixture.componentInstance.save();
    expect(usersApiSpy.apiUsersIdPut.mock.calls[0][0].body).not.toHaveProperty('allowedZoneIds');

    (fixture.nativeElement as HTMLElement)
      .querySelector<HTMLInputElement>('#user-limit-zones')
      ?.click();
    await fixture.componentInstance.save();

    expect(usersApiSpy.apiUsersIdPut.mock.calls[1][0].body.allowedZoneIds).toBeNull();
  });

  it('keeps scope changes unsaved while the zone picker reports an error', async () => {
    const fixture = await createComponent('user-1', () => {
      usersApiSpy.apiUsersIdGet.mockReturnValue(of({ id: 'user-1', userName: 'jsmith' }));
      zonesApiSpy.apiZonesGet.mockReturnValue(
        throwError(() => new HttpErrorResponse({ status: 403 })),
      );
    });

    (fixture.nativeElement as HTMLElement)
      .querySelector<HTMLInputElement>('#user-limit-zones')
      ?.click();
    await flushMicrotasks();
    await fixture.componentInstance.save();

    expect(usersApiSpy.apiUsersIdPut).not.toHaveBeenCalled();
  });

  it('keeps zone access read-only when editing the current signed-in account', async () => {
    const fixture = await createComponent(
      'user-1',
      () => {
        usersApiSpy.apiUsersIdGet.mockReturnValue(
          of({ id: 'user-1', userName: 'jsmith', allowedZoneIds: [] }),
        );
      },
      'USER-1',
    );

    expect(fixture.nativeElement.querySelector('#user-limit-zones')).toBeNull();
    expect(fixture.nativeElement.textContent).toContain('Another administrator');
    expect(zonesApiSpy.apiZonesGet).not.toHaveBeenCalled();
  });

  it('keeps zone access read-only when the editor lacks zone read permission', async () => {
    deniedPermissions = ['zones:read'];
    const fixture = await createComponent('user-1', () => {
      usersApiSpy.apiUsersIdGet.mockReturnValue(
        of({ id: 'user-1', userName: 'jsmith', allowedZoneIds: [] }),
      );
    });

    expect(fixture.nativeElement.querySelector('#user-limit-zones')).toBeNull();
    expect(zonesApiSpy.apiZonesGet).not.toHaveBeenCalled();
  });

  it('allows removing a selected zone when the restriction has reached 500 grants', async () => {
    const fixture = await createComponent('user-1', () => {
      usersApiSpy.apiUsersIdGet.mockReturnValue(
        of({
          id: 'user-1',
          userName: 'jsmith',
          allowedZoneIds: Array.from({ length: 500 }, (_, i) => `zone-${i}`),
        }),
      );
      zonesApiSpy.apiZonesGet.mockReturnValue(
        of({
          items: [
            { id: 'zone-1', name: 'included.example' },
            { id: 'new-zone', name: 'next.example' },
          ],
          totalCount: 501,
        }),
      );
    });
    const root: HTMLElement = fixture.nativeElement;
    const newZone = root.querySelector<HTMLInputElement>('#user-zone-new-zone');
    expect(newZone?.disabled).toBe(true);
    root.querySelector<HTMLInputElement>('#user-zone-zone-1')?.click();
    fixture.detectChanges();
    expect(newZone?.disabled).toBe(false);
  });
});
