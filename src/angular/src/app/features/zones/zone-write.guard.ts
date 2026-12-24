import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { ZonesService } from '../../api-client';
import { AuthService } from '../../core/auth/auth.service';
import { zoneTypeAllowsWrites } from './zone.model';

/** Checks the zone before opening a zone, record or DNSSEC edit form from a direct URL. */
export const zoneWriteGuard: CanActivateFn = async (route) => {
  if (!inject(AuthService).zonesRestricted()) return true;

  const zones = inject(ZonesService);
  const router = inject(Router);
  const id = route.paramMap.get('zoneId');
  if (!id) return router.createUrlTree(['/forbidden']);

  try {
    const zone = await firstValueFrom(zones.apiZonesIdGet({ id }));
    if (zoneTypeAllowsWrites(zone.type, true)) return true;
  } catch {
    // The form cannot edit a zone the account could not read.
  }
  return router.createUrlTree(['/forbidden']);
};
