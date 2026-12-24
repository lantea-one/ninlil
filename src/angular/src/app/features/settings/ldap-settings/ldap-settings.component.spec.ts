import type { Mock } from 'vitest';
import { HttpErrorResponse } from '@angular/common/http';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { LdapSettingsService, RolesService } from '../../../api-client';
import { AuthService } from '../../../core/auth/auth.service';
import { NotificationService } from '../../../shared/notification/notification.service';
import { LdapSettingsComponent } from './ldap-settings.component';

/** Existing mapping points to the editor role in the directory fixture. */
const EDITOR_ROLE = '8eaeb3e0-08ee-4d1d-b691-af7f73dfb2e6';
/** Another role loaded from the next page of suggestions. */
const READER_ROLE = '8086ac78-06d0-4eb3-ae43-aaceb128e6cb';

/**
 * These tests exercise the LDAP settings page with stubbed role pages, permissions and API
 * responses. The save cases assert the actual merge patch sent to the API.
 */
describe('LdapSettingsComponent', () => {
  let settingsApi: { apiLdapSettingsGet: Mock; apiLdapSettingsPatch: Mock };
  let rolesApi: { apiRolesGet: Mock };
  let notify: { success: Mock };

  /** Loads configured settings with the requested combination of zone access and permissions. */
  async function render(
    permissions: string[] = ['*'],
    restricted = false,
  ): Promise<ComponentFixture<LdapSettingsComponent>> {
    settingsApi = {
      apiLdapSettingsGet: vi.fn().mockReturnValue(
        of({
          enable: false,
          host: 'ldap.example.test',
          port: 636,
          userDnTemplate: 'uid={username},ou=people,dc=example,dc=test',
          groupMappings: [EDITOR_ROLE + '|cn=dns|operators,ou=groups,dc=example,dc=test'],
        }),
      ),
      apiLdapSettingsPatch: vi.fn().mockReturnValue(of({ note: 'LDAP settings saved.' })),
    };
    rolesApi = {
      apiRolesGet: vi.fn().mockImplementation(({ skip }: { skip: number }) =>
        of({
          items:
            skip === 0
              ? [{ id: EDITOR_ROLE, name: 'Zone editor' }]
              : [{ id: READER_ROLE, name: 'Zone reader' }],
          totalCount: 2,
        }),
      ),
    };
    notify = { success: vi.fn() };

    await TestBed.configureTestingModule({
      imports: [LdapSettingsComponent],
      providers: [
        { provide: LdapSettingsService, useValue: settingsApi },
        { provide: RolesService, useValue: rolesApi },
        { provide: NotificationService, useValue: notify },
        {
          provide: AuthService,
          useValue: {
            zonesRestricted: () => restricted,
            hasPermission: (permission: string) =>
              permissions.includes('*') || permissions.includes(permission),
          },
        },
      ],
    }).compileComponents();

    const fixture = TestBed.createComponent(LdapSettingsComponent);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    return fixture;
  }

  it('loads saved mappings and treats a pipe inside a DN as part of the DN', async () => {
    const fixture = await render();
    const page = fixture.componentInstance;

    expect(page.form.controls.mappings.getRawValue()).toEqual([
      { roleId: EDITOR_ROLE, groupDn: 'cn=dns|operators,ou=groups,dc=example,dc=test' },
    ]);
    expect(page.hasChanges()).toBe(false);
    expect(page.hasUnsavedSettings()).toBe(false);
    expect(rolesApi.apiRolesGet).toHaveBeenCalledExactlyOnceWith({ skip: 0, take: 50 });
  });

  it('patches only the changed switch and clears the unsaved state on success', async () => {
    const fixture = await render();
    const root = fixture.nativeElement as HTMLElement;
    const toggle = root.querySelector<HTMLInputElement>('#ldap-enable')!;
    toggle.click();
    expect(fixture.componentInstance.hasUnsavedSettings()).toBe(true);

    await fixture.componentInstance.save();

    expect(settingsApi.apiLdapSettingsPatch).toHaveBeenCalledExactlyOnceWith({
      body: { enable: true },
    });
    expect(fixture.componentInstance.hasUnsavedSettings()).toBe(false);
    expect(notify.success).toHaveBeenCalledOnce();
  });

  it('pages role suggestions and sends the remaining mappings when a row is removed', async () => {
    const page = (await render()).componentInstance;
    page.addMapping();
    page.form.controls.mappings.at(1).setValue({
      roleId: READER_ROLE,
      groupDn: 'cn=readers,ou=groups,dc=example,dc=test',
    });
    await page.loadRoles();
    expect(rolesApi.apiRolesGet).toHaveBeenLastCalledWith({ skip: 1, take: 50 });
    expect(page.roles().map((role) => role.id)).toEqual([EDITOR_ROLE, READER_ROLE]);
    page.removeMapping(0);

    await page.save();

    expect(settingsApi.apiLdapSettingsPatch).toHaveBeenCalledExactlyOnceWith({
      body: { groupMappings: [READER_ROLE + '|cn=readers,ou=groups,dc=example,dc=test'] },
    });
  });

  it('keeps directory sign-in disabled when a required mapping is missing', async () => {
    const page = (await render()).componentInstance;
    page.form.controls.enable.setValue(true);
    page.removeMapping(0);

    expect(page.validationError()).toMatch(/map at least one directory group/i);
    await page.save();

    expect(settingsApi.apiLdapSettingsPatch).not.toHaveBeenCalled();
  });

  it.each([
    [['ssosettings:read', 'ssosettings:write'], false],
    [['*'], true],
  ] satisfies [string[], boolean][])(
    'renders read-only settings with permissions %j and restricted zones %s',
    async (permissions, restricted) => {
      const fixture = await render(permissions, restricted);
      const root = fixture.nativeElement as HTMLElement;
      const page = fixture.componentInstance;

      expect(root.querySelector('#ldap-save')).toBeNull();
      expect(root.querySelector<HTMLInputElement>('#ldap-host')?.matches(':disabled')).toBe(true);
      expect(rolesApi.apiRolesGet).not.toHaveBeenCalled();
      page.form.controls.enable.setValue(true);
      await page.save();

      expect(settingsApi.apiLdapSettingsPatch).not.toHaveBeenCalled();
    },
  );

  it('preserves draft settings if the server refuses the patch', async () => {
    const page = (await render()).componentInstance;
    settingsApi.apiLdapSettingsPatch.mockReturnValue(
      throwError(
        () => new HttpErrorResponse({ status: 403, error: { detail: 'Access changed.' } }),
      ),
    );
    page.form.controls.host.setValue('ldap2.example.test');

    await page.save();

    expect(page.errorMessage()).toBe('Access changed.');
    expect(page.hasUnsavedSettings()).toBe(true);
    expect(page.form.controls.host.value).toBe('ldap2.example.test');
  });
});
