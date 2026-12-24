import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { AuthService } from './auth.service';

/** Sends scoped editors to Forbidden when they open either zone creation route. */
export const unrestrictedZoneGuard: CanActivateFn = () =>
  !inject(AuthService).zonesRestricted() || inject(Router).createUrlTree(['/forbidden']);
