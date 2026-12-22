import type { Mock } from 'vitest';
import { TestBed } from '@angular/core/testing';
import { Router, RouterStateSnapshot, UrlTree } from '@angular/router';
import { AuthService } from '../auth/auth.service';
import { anyPermissionGuard, permissionGuard } from './permission.guard';

/**
 * These tests cover `permissionGuard` and `anyPermissionGuard`: `/login` without a session,
 * `/forbidden` without the permission, and pass-through with it. The guards run in a TestBed
 * injection context with a fake `AuthService`.
 */
describe('permissionGuard', () => {
  let authServiceFake: { isAuthenticated: Mock; hasPermission: Mock };
  let router: Router;

  beforeEach(() => {
    authServiceFake = {
      isAuthenticated: vi.fn(),
      hasPermission: vi.fn(),
    };

    TestBed.configureTestingModule({
      providers: [{ provide: AuthService, useValue: authServiceFake }],
    });

    router = TestBed.inject(Router);
  });

  it('redirects to /login when the caller is not signed in at all', () => {
    authServiceFake.isAuthenticated.mockReturnValue(false);

    const guard = permissionGuard('zones:read');
    const result = TestBed.runInInjectionContext(() =>
      guard({} as never, { url: '/zones' } as RouterStateSnapshot),
    ) as UrlTree;

    expect(router.serializeUrl(result)).toBe('/login?returnUrl=%2Fzones');
    expect(authServiceFake.hasPermission).not.toHaveBeenCalled();
  });

  it('redirects to /forbidden when signed in but lacking the required permission', () => {
    authServiceFake.isAuthenticated.mockReturnValue(true);
    authServiceFake.hasPermission.mockReturnValue(false);

    const guard = permissionGuard('zones:read');
    const result = TestBed.runInInjectionContext(() =>
      guard({} as never, { url: '/zones' } as RouterStateSnapshot),
    ) as UrlTree;

    expect(router.serializeUrl(result)).toBe('/forbidden');
    expect(authServiceFake.hasPermission).toHaveBeenCalledWith('zones:read');
  });

  it('allows navigation when signed in and holding the required permission', () => {
    authServiceFake.isAuthenticated.mockReturnValue(true);
    authServiceFake.hasPermission.mockReturnValue(true);

    const guard = permissionGuard('zones:read');
    const result = TestBed.runInInjectionContext(() =>
      guard({} as never, { url: '/zones' } as RouterStateSnapshot),
    );

    expect(result).toBe(true);
  });

  it('anyPermissionGuard allows navigation when any one of its permissions is held', () => {
    authServiceFake.isAuthenticated.mockReturnValue(true);
    authServiceFake.hasPermission.mockImplementation(
      (permission: string) => permission === 'smtpsettings:read',
    );

    const guard = anyPermissionGuard(['presets:read', 'smtpsettings:read']);
    const result = TestBed.runInInjectionContext(() =>
      guard({} as never, { url: '/settings' } as RouterStateSnapshot),
    );

    expect(result).toBe(true);
  });

  it('anyPermissionGuard redirects to /forbidden when none of its permissions is held', () => {
    authServiceFake.isAuthenticated.mockReturnValue(true);
    authServiceFake.hasPermission.mockReturnValue(false);

    const guard = anyPermissionGuard(['presets:read', 'smtpsettings:read']);
    const result = TestBed.runInInjectionContext(() =>
      guard({} as never, { url: '/settings' } as RouterStateSnapshot),
    ) as UrlTree;

    expect(router.serializeUrl(result)).toBe('/forbidden');
  });
});
