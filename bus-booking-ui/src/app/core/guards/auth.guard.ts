import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { AuthService } from '../services/auth.service';
    // check whether the user is already logged in before allowing access to a protected page. 
export const authGuard: CanActivateFn = (_, state) => { // CanActivateFn is Angular's functional route guard type.
  // Whenever a user tries to open a route protected by this guard, Angular automatically executes this function before creating the component.
  const auth = inject(AuthService);    // knows whether the user is logged in.
  const router = inject(Router);       // used to redirect the user if necessary.

  if (auth.isAuthenticated()) return true;       // means the user is logged in, so allow access to the route.
  return router.createUrlTree(['/'], { queryParams: { returnUrl: state.url } }); // the user is not logged in.

  //A UrlTree is Angular's internal object representation of a URL.
  //Angular simply replaces the current navigation with the redirect in a single, clean operation.
  // returnUrl: state.url if not logged in redirect to home page
};
