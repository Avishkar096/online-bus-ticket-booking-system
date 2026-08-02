import { HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { from, switchMap, catchError, throwError } from 'rxjs';
import { AuthService } from '../services/auth.service';

export const authInterceptor: HttpInterceptorFn = (req, next) => {
  if (!req.url.startsWith('/api/') && !req.url.includes('/api/')) return next(req); // The interceptor only processes API requests (like: /api/v1/auth/login)

  const auth = inject(AuthService);

  return from(auth.getAccessToken()).pipe(   // getAccessToken() returns a Promise.
    switchMap(token => {
      const cloned = token               // why clone: HTTP requests in Angular are immutable, cannot modify instead create a new request with the modified headers. The clone() method creates a copy of the original request with the new headers.
        ? req.clone({ headers: req.headers.set('Authorization', `Bearer ${token}`) })
        : req;           // The JWT token is now attached.
      return next(cloned).pipe(
        catchError(err => {
          // Always force-refresh and retry on 401:
          // - handles stale cached tokens (v1 audience mismatch)
          // - handles null token race condition (MSAL not yet initialized when request fires)
          if (err.status === 401) {        // access token expired
            return from(auth.getAccessTokenForced()).pipe(  // calls your refresh endpoint:
              switchMap(fresh => {
                if (!fresh) return throwError(() => err);     // If refresh fails,the application can redirect the user to login.
                const retried = req.clone({ headers: req.headers.set('Authorization', `Bearer ${fresh}`) }); // The interceptor adds the new JWT.
                return next(retried);
              }),
              catchError(() => throwError(() => err)),
            );
          }
          return throwError(() => err);
        }),
      );
    }),
  );
};
