import { TestBed } from '@angular/core/testing';
import {
  ActivatedRouteSnapshot,
  Router,
  RouterStateSnapshot,
  convertToParamMap,
} from '@angular/router';
import { of, throwError } from 'rxjs';
import { ZonesService, ZoneTypeEnum } from '../../api-client';
import { AuthService } from '../../core/auth/auth.service';
import { zoneWriteGuard } from './zone-write.guard';

/** Checks direct navigation to zone write forms using the saved type returned by the zone API. */
describe('zoneWriteGuard', () => {
  /** Runs the guard with a scoped or global session and one zone response. */
  function checkGuard(type?: ZoneTypeEnum, restricted = true) {
    const api = {
      apiZonesIdGet: vi.fn(() =>
        type ? of({ type }) : throwError(() => new Error('load failed')),
      ),
    };
    TestBed.configureTestingModule({
      providers: [
        { provide: AuthService, useValue: { zonesRestricted: () => restricted } },
        { provide: ZonesService, useValue: api },
      ],
    });
    const route = { paramMap: convertToParamMap({ zoneId: 'zone-id' }) };
    const result = TestBed.runInInjectionContext(() =>
      zoneWriteGuard(route as ActivatedRouteSnapshot, {} as RouterStateSnapshot),
    );
    return { api, result, forbidden: TestBed.inject(Router).createUrlTree(['/forbidden']) };
  }

  it.each([ZoneTypeEnum.Catalog, ZoneTypeEnum.SecondaryCatalog])(
    'redirects a restricted editor opening a write form for a %s zone',
    async (type) => {
      const { api, result, forbidden } = checkGuard(type);
      expect(await result).toEqual(forbidden);
      expect(api.apiZonesIdGet).toHaveBeenCalledWith({ id: 'zone-id' });
    },
  );

  it('allows a restricted editor to open write forms for a granted primary zone', async () => {
    const { result } = checkGuard(ZoneTypeEnum.Primary);
    expect(await result).toBe(true);
  });

  it('redirects when it cannot read the zone type for a restricted editor', async () => {
    const { result, forbidden } = checkGuard();
    expect(await result).toEqual(forbidden);
  });

  it('allows an unrestricted editor to open write forms without an extra API request', async () => {
    const { api, result } = checkGuard(ZoneTypeEnum.Catalog, false);
    expect(await result).toBe(true);
    expect(api.apiZonesIdGet).not.toHaveBeenCalled();
  });
});
