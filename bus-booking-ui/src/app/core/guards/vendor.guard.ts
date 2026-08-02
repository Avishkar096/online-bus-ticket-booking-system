import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { AuthService } from '../services/auth.service';

export const vendorGuard: CanActivateFn = (_, state) => {
  const auth = inject(AuthService);
  const router = inject(Router);

  if (auth.isAuthenticated() && auth.isVendor()) return true;
  if (!auth.isAuthenticated())
    return router.createUrlTree(['/'], { queryParams: { returnUrl: state.url } });
  return router.createUrlTree(['/']);
};


//A UrlTree is Angular's internal object representation of a URL.
// Instead of storing a URL as a string:/bookings?returnUrl=/profile
// UrlTree
// │
// ├── Path
// │     └── /
// │
// ├── Query Params
// │     └── returnUrl = /bookings
// │
// └── Fragment
//       └── null