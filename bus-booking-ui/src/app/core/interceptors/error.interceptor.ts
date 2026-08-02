import { HttpInterceptorFn } from '@angular/common/http';
import { catchError, throwError } from 'rxjs';   // catchError() → Catches HTTP error,throwError() → Throws a new error back to the caller.
import { toAppError } from '../models/app-error'; // backend api return error in raw format. toAppError() converts it into a structured format that the application can understand and handle appropriately.

export const errorInterceptor: HttpInterceptorFn = (req, next) =>         // Creates a functional interceptor. req → The outgoing HTTP request, next → A function that sends the request to the next interceptor in the chain or to the backend if there are no more interceptors.
  next(req).pipe(catchError(err => throwError(() => toAppError(err)))); // pipe() allows us to apply RxJS operators to that Observable.
