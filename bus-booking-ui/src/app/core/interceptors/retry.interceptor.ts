import { HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { throwError, timer } from 'rxjs';
import { retry } from 'rxjs/operators'; // The retryInterceptor automatically retries failed GET requests when the error is likely to be temporary, such as a network failure
import { RETRY_CONFIG } from '../tokens/retry-config.token'; //It uses an exponential backoff strategy

const TRANSIENT = new Set([0, 429, 500, 502, 503, 504]); // These are temporary errors that may succeed if we try again. 0- network issue

export const retryInterceptor: HttpInterceptorFn = (req, next) => {
  if (req.method !== 'GET') return next(req);           // get req. If this fails due to a network issue, retrying is safe.

  const { maxRetries, baseDelayMs } = inject(RETRY_CONFIG);  // Maximum retries = 3

  return next(req).pipe(  // The request is sent to the backend.
    retry({
      count: maxRetries,        // if failed update the count and retry again. If it fails 3 times, it will throw error to the caller.
      delay: (err, attempt) => {           // recieves the error and the attempt number. The first attempt is 1, the second is 2, and so on.
        const status = (err as { status?: number })?.status ?? 0;
        return TRANSIENT.has(status)
          ? timer(baseDelayMs * 2 ** (attempt - 1)) // This is called Exponential Backoff.
          : throwError(() => err);
      },
    })
  );
};
