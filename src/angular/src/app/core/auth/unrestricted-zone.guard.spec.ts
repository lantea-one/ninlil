import { TestBed } from '@angular/core/testing';
import { ActivatedRouteSnapshot, Router, RouterStateSnapshot } from '@angular/router';
import { AuthService } from './auth.service';
import { unrestrictedZoneGuard } from './unrestricted-zone.guard';

/** Uses a Router and an auth facade to check manual navigation to the zone creation pages. */
describe('unrestrictedZoneGuard', () => {
  it.each(['/zones/new', '/zones/new-active-directory'])(
    'redirects a zone-restricted account from %s',
    (url) => {
      TestBed.configureTestingModule({
        providers: [{ provide: AuthService, useValue: { zonesRestricted: () => true } }],
      });
      const result = TestBed.runInInjectionContext(() =>
        unrestrictedZoneGuard({} as ActivatedRouteSnapshot, { url } as RouterStateSnapshot),
      );

      expect(result).toEqual(TestBed.inject(Router).createUrlTree(['/forbidden']));
    },
  );

  it('allows the zone creation pages for unrestricted accounts with the route permission', () => {
    TestBed.configureTestingModule({
      providers: [{ provide: AuthService, useValue: { zonesRestricted: () => false } }],
    });
    expect(
      TestBed.runInInjectionContext(() =>
        unrestrictedZoneGuard({} as ActivatedRouteSnapshot, {} as RouterStateSnapshot),
      ),
    ).toBe(true);
  });
});
