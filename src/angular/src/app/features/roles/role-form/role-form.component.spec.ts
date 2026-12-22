import type { Mock } from 'vitest';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';
import { HttpErrorResponse } from '@angular/common/http';
import { of, throwError } from 'rxjs';
import { PermissionsService, RolesService } from '../../../api-client';
import { NotificationService } from '../../../shared/notification/notification.service';
import { RoleFormComponent } from './role-form.component';

function flushMicrotasks(): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, 0));
}

/**
 * These tests cover the role form: create and edit (name locked), saving, validation and granting
 * or revoking permissions with the rollback on failure. TestBed with spy-backed roles and
 * permissions APIs and a stubbed route.
 */
describe('RoleFormComponent', () => {
  let rolesApiSpy: {
    apiRolesIdGet: Mock;
    apiRolesPost: Mock;
    apiRolesIdPut: Mock;
    apiRolesIdPermissionsPost: Mock;
    apiRolesIdPermissionsDelete: Mock;
  };
  let permissionsApiSpy: { apiPermissionsGet: Mock };
  let notificationSpy: { success: Mock; error: Mock };
  let navigateSpy: Mock;

  async function createComponent(roleId: string | null, configureApis?: () => void) {
    rolesApiSpy = {
      apiRolesIdGet: vi.fn(),
      apiRolesPost: vi.fn(),
      apiRolesIdPut: vi.fn(),
      apiRolesIdPermissionsPost: vi.fn(),
      apiRolesIdPermissionsDelete: vi.fn(),
    };
    permissionsApiSpy = { apiPermissionsGet: vi.fn() };
    permissionsApiSpy.apiPermissionsGet.mockReturnValue(
      of(['clientgroups:read', 'zones:read', 'zones:write']),
    );
    notificationSpy = { success: vi.fn(), error: vi.fn() };

    configureApis?.();

    await TestBed.configureTestingModule({
      imports: [RoleFormComponent],
      providers: [
        provideRouter([]),
        { provide: RolesService, useValue: rolesApiSpy },
        { provide: PermissionsService, useValue: permissionsApiSpy },
        { provide: NotificationService, useValue: notificationSpy },
        {
          provide: ActivatedRoute,
          useValue: { snapshot: { paramMap: convertToParamMap(roleId ? { id: roleId } : {}) } },
        },
      ],
    }).compileComponents();

    navigateSpy = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);

    const fixture = TestBed.createComponent(RoleFormComponent);
    fixture.detectChanges();
    await flushMicrotasks();
    fixture.detectChanges();
    return fixture;
  }

  it('create mode: does not load an existing role or the permission list', async () => {
    const fixture = await createComponent(null);

    expect(fixture.componentInstance.isEditMode).toBe(false);
    expect(rolesApiSpy.apiRolesIdGet).not.toHaveBeenCalled();
    expect(permissionsApiSpy.apiPermissionsGet).not.toHaveBeenCalled();
  });

  it('edit mode: loads the role, disables the name control, and loads the permission list', async () => {
    const fixture = await createComponent('role-1', () => {
      rolesApiSpy.apiRolesIdGet.mockReturnValue(
        of({
          id: 'role-1',
          name: 'dns-operator',
          description: 'Manages zones.',
          permissions: ['zones:read'],
        }),
      );
    });

    expect(fixture.componentInstance.isEditMode).toBe(true);
    expect(fixture.componentInstance.form.controls.name.disabled).toBe(true);
    expect(fixture.componentInstance.form.controls.description.value).toBe('Manages zones.');
    expect(fixture.componentInstance.grantedPermissions()).toEqual(['zones:read']);
    expect(permissionsApiSpy.apiPermissionsGet).toHaveBeenCalled();
  });

  it('save() in create mode POSTs the name/description, then navigates to the list', async () => {
    const fixture = await createComponent(null, () => {
      rolesApiSpy.apiRolesPost.mockReturnValue(of({ id: 'role-1' }));
    });
    fixture.componentInstance.form.patchValue({
      name: 'dns-operator',
      description: 'Manages zones.',
    });

    await fixture.componentInstance.save();

    expect(rolesApiSpy.apiRolesPost).toHaveBeenCalledWith({
      body: { name: 'dns-operator', description: 'Manages zones.' },
    });
    expect(navigateSpy).toHaveBeenCalledWith(['/roles']);
  });

  it('save() in edit mode PUTs only the description, then navigates to the list', async () => {
    const fixture = await createComponent('role-1', () => {
      rolesApiSpy.apiRolesIdGet.mockReturnValue(
        of({ id: 'role-1', name: 'dns-operator', description: 'old', permissions: [] }),
      );
      rolesApiSpy.apiRolesIdPut.mockReturnValue(of(undefined));
    });
    fixture.componentInstance.form.controls.description.setValue('new description');

    await fixture.componentInstance.save();

    expect(rolesApiSpy.apiRolesIdPut).toHaveBeenCalledWith({
      id: 'role-1',
      body: { description: 'new description' },
    });
    expect(navigateSpy).toHaveBeenCalledWith(['/roles']);
  });

  it('onPermissionToggled() grants a permission and keeps the optimistic update on success', async () => {
    const fixture = await createComponent('role-1', () => {
      rolesApiSpy.apiRolesIdGet.mockReturnValue(
        of({ id: 'role-1', name: 'dns-operator', description: 'd', permissions: [] }),
      );
      rolesApiSpy.apiRolesIdPermissionsPost.mockReturnValue(of(undefined));
    });

    await fixture.componentInstance.onPermissionToggled({
      permission: 'zones:read',
      checked: true,
    });

    expect(rolesApiSpy.apiRolesIdPermissionsPost).toHaveBeenCalledWith({
      id: 'role-1',
      body: { permission: 'zones:read' },
    });
    expect(fixture.componentInstance.grantedPermissions()).toEqual(['zones:read']);
    expect(notificationSpy.success).toHaveBeenCalled();
  });

  it('onPermissionToggled() revokes a permission via DELETE', async () => {
    const fixture = await createComponent('role-1', () => {
      rolesApiSpy.apiRolesIdGet.mockReturnValue(
        of({ id: 'role-1', name: 'dns-operator', description: 'd', permissions: ['zones:read'] }),
      );
      rolesApiSpy.apiRolesIdPermissionsDelete.mockReturnValue(of(undefined));
    });
    await flushMicrotasks();

    await fixture.componentInstance.onPermissionToggled({
      permission: 'zones:read',
      checked: false,
    });

    expect(rolesApiSpy.apiRolesIdPermissionsDelete).toHaveBeenCalledWith({
      id: 'role-1',
      body: { permission: 'zones:read' },
    });
    expect(fixture.componentInstance.grantedPermissions()).toEqual([]);
  });

  it('onPermissionToggled() reverts the optimistic update and notifies on failure', async () => {
    const fixture = await createComponent('role-1', () => {
      rolesApiSpy.apiRolesIdGet.mockReturnValue(
        of({ id: 'role-1', name: 'dns-operator', description: 'd', permissions: [] }),
      );
      rolesApiSpy.apiRolesIdPermissionsPost.mockReturnValue(
        throwError(() => new HttpErrorResponse({ status: 500 })),
      );
    });

    await fixture.componentInstance.onPermissionToggled({
      permission: 'zones:read',
      checked: true,
    });

    expect(fixture.componentInstance.grantedPermissions()).toEqual([]);
    expect(notificationSpy.error).toHaveBeenCalled();
  });

  it('accepts a blank description (RoleEntity.Description has no backend required constraint)', async () => {
    const fixture = await createComponent(null);
    fixture.componentInstance.form.patchValue({ name: 'dns-operator', description: '' });

    expect(fixture.componentInstance.form.valid).toBe(true);
  });

  it('save() does nothing while the form is invalid', async () => {
    const fixture = await createComponent(null);
    fixture.componentInstance.form.patchValue({ name: '', description: '' });

    await fixture.componentInstance.save();

    expect(rolesApiSpy.apiRolesPost).not.toHaveBeenCalled();
  });
});
