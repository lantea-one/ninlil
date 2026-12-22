import { TestBed } from '@angular/core/testing';
import { AuthService } from '../../core/auth/auth.service';
import { HasPermissionPipe } from './has-permission.pipe';

/** This test checks that the pipe returns `AuthService.hasPermission`'s answer (spy-backed). */
describe('HasPermissionPipe', () => {
  it("answers with AuthService.hasPermission's own answer for the given permission", () => {
    const authServiceSpy = { hasPermission: vi.fn() };
    authServiceSpy.hasPermission.mockImplementation(
      (permission: string) => permission === 'zones:write',
    );
    TestBed.configureTestingModule({
      providers: [HasPermissionPipe, { provide: AuthService, useValue: authServiceSpy }],
    });
    const pipe = TestBed.inject(HasPermissionPipe);

    expect(pipe.transform('zones:write')).toBe(true);
    expect(pipe.transform('users:write')).toBe(false);
  });
});
