import {
  ApplicationConfig, // app.config.ts, which is the main configuration file of an Angular standalone application
  importProvidersFrom,
  provideBrowserGlobalErrorListeners,
  provideZonelessChangeDetection,
  provideAppInitializer,
  inject,
} from '@angular/core';
import {
  provideRouter,
  withComponentInputBinding,
  withPreloading,
  PreloadAllModules,
  withViewTransitions,
} from '@angular/router';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { MsalModule } from '@azure/msal-angular';
import {
  PublicClientApplication,
  InteractionType,
  LogLevel,
} from '@azure/msal-browser';

import { routes } from './app.routes';
import { environment } from '../environments/environment';
import { API_BASE_URL } from './core/tokens/api-base-url.token';
import { errorInterceptor } from './core/interceptors/error.interceptor';
import { authInterceptor } from './core/interceptors/auth.interceptor';
import { apiBaseInterceptor } from './core/interceptors/api-base.interceptor';
import { retryInterceptor } from './core/interceptors/retry.interceptor';
import { timeoutInterceptor } from './core/interceptors/timeout.interceptor';
import { LocalAuthStrategy } from './core/services/local-auth-strategy';
import { AuthService } from './core/services/auth.service';
//Before MSAL can redirect the browser, it must know where to send the user and how to authenticate.
// MSAL is only enabled when a real clientId (not a placeholder) is configured.
const msalEnabled =
  !!environment.msal.clientId &&
  !environment.msal.clientId.startsWith('REPLACE_');

const msalProviders = msalEnabled
  ? (() => {
      const msalInstance = new PublicClientApplication({
        auth: {
          clientId: environment.msal.clientId,           // MSAL sends this Client ID to Microsoft.
          authority: `https://login.microsoftonline.com/${environment.msal.tenantId}`,  // sends to microsoft login page
          redirectUri: environment.msal.redirectUri, // after login, Microsoft redirects the browser back to this URL. It must match the redirect URI registered in Azure AD.
        },
        cache: { cacheLocation: 'sessionStorage' }, // Microsoft sends only a temporary code not acess token. MSAL exchanges the code for an access token and stores it in sessionStorage. This is more secure than localStorage because it is cleared when the browser tab closes.
        system: {
          loggerOptions: {
            logLevel: environment.production ? LogLevel.Error : LogLevel.Warning,
          },
        },
      });
      return [
        importProvidersFrom(
          MsalModule.forRoot(    // ← registers MsalService in DI her
            msalInstance,
            {
              interactionType: InteractionType.Redirect,
              authRequest: { scopes: environment.msal.scopes },
            },
            {
              interactionType: InteractionType.Redirect,
              protectedResourceMap: new Map(),
            },
          ),
        ),
      ];
    })()
  : [];

export const appConfig: ApplicationConfig = { // This object contains every provider used in the application
  providers: [
    provideBrowserGlobalErrorListeners(), // Catch unexpected browser errors.
    provideZonelessChangeDetection(),      // enables Angular Signals, uses to detect UI changes
    // Block initial navigation/guards until MSAL redirect handling + local silent
    // refresh have settled — otherwise a hard reload on a protected deep link can
    // see isAuthenticated()===false and bounce to '/' before auth state resolves.
    provideAppInitializer(() => inject(AuthService).initialize()), // initializes login before navigation. If refresh page, browser has refresh token in cookie, so it will call refresh() to get new access token. If no refresh token, it will check MSAL login state. If not logged in, it will redirect to login page.
    provideRouter(
      routes,       // register every route in application like search, booking, payment, etc
      withComponentInputBinding(),      // binds route parameters to component inputs. like /booking/10 to bookingId = 10
      withViewTransitions(),
      withPreloading(PreloadAllModules), // when appl. idel preloads all lazy-loaded modules after the app is stable, improving perceived performance for subsequent navigation
    ),
    { provide: API_BASE_URL, useValue: environment.apiBaseUrl },
    provideHttpClient(
      withInterceptors([
        errorInterceptor,
        authInterceptor,
        apiBaseInterceptor,
        retryInterceptor,
        timeoutInterceptor,
      ]),
    ),
    ...msalProviders,
    // LocalAuthStrategy is provided here (not providedIn: 'root') so it is absent
    // in test environments that don't include it, keeping the MSAL-only tests intact.
    ...(environment.localAuthEnabled ? [LocalAuthStrategy] : []),
  ],
};
