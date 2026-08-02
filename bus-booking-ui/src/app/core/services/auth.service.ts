import { Injectable, computed, inject, signal } from '@angular/core';
import { MsalService } from '@azure/msal-angular';  // It manages user authentication acquires access tokens, performs login/logout
import { AccountInfo, InteractionRequiredAuthError } from '@azure/msal-browser';
import { environment } from '../../../environments/environment';
import { LocalAuthStrategy } from './local-auth-strategy';

@Injectable({ providedIn: 'root' })     
export class AuthService {
  // Optional: null when MsalModule is not in the DI tree (e.g. test env without MSAL, or local-only).
  private readonly msal = inject(MsalService, { optional: true });
  // Optional: null when LocalAuthStrategy is not registered in app.config.ts.
  private readonly local = inject(LocalAuthStrategy, { optional: true });

  // ── MSAL state ─────────────────────────────────────────────────────────────
  private readonly _account = signal<AccountInfo | null>(null); // signal Whenever _account changes, Angular automatically updates the UI.

  // ── Computed signals ────────────────────────────────────────────────────────
  readonly isAuthenticated = computed(() => // whenever signal value changes, computed recalculates signal value and updates the UI.
    this._account() !== null || (this.local?.isAuthenticated() ?? false), // true if either MSAL or local auth is authenticated
  );

  readonly email = computed(() => 
    this._account()?.username ?? this.local?.email() ?? null, // retuns email
  );

  readonly displayName = computed(() =>
    this._account()?.name ?? this.local?.displayName() ?? null, // returns display name
  );

  readonly roles = computed<string[]>(() => { // MSAL roles read idTokenClaims.roles and local role reads JWT roles
    const msalRoles = (() => {
      const claims = this._account()?.idTokenClaims as Record<string, unknown> | undefined;
      const raw = claims?.['roles'];
      return Array.isArray(raw) ? (raw as string[]) : raw ? [String(raw)] : [];
    })();
    const localRoles = this.local?.roles() ?? [];
    // Merge without duplicates (MSAL user might also have local roles in future)
    return [...new Set([...msalRoles, ...localRoles])];
  });

  readonly isVendor     = computed(() => this.roles().includes('BusBooking.Vendor'));
  readonly isAdmin      = computed(() => this.roles().includes('BusBooking.Admin'));
  readonly isSuperAdmin = computed(() => this.roles().includes('BusBooking.SuperAdmin'));
  readonly isAnyAdmin   = computed(() => this.isAdmin() || this.isSuperAdmin());

  // Set for exactly one tick after MSAL completes a login redirect (as opposed to a
  // plain page load of an already-authenticated session). MSAL has no dedicated
  // callback route — it lands back on "/" — so this is how App knows to redirect
  // an admin away from the home page right after sign-in. Read via consumeRedirectFlag().
  private readonly _justCompletedRedirect = signal(false); // flag tells page load happened because the user has just logged in

  // ── Initialization ──────────────────────────────────────────────────────────

  async initialize(): Promise<void> {
    if (this.msal) {
      await this.msal.instance.initialize();  // Starts the MSAL library.
      const redirectResult = await this.msal.instance.handleRedirectPromise().catch(() => null); // Processes Microsoft's login response.
      const accounts = this.msal.instance.getAllAccounts(); // Returns all logged-in Microsoft accounts.
      this._account.set(accounts[0] ?? null);    // If one exists, stores in Angular signal.
      if (redirectResult) this._justCompletedRedirect.set(true);
    }
    if (this.local) {
      await this.local.initialize();
    }
  }

  // One-shot read: true only immediately after a fresh MSAL login redirect completes.
  consumeRedirectFlag(): boolean {
    const was = this._justCompletedRedirect();
    this._justCompletedRedirect.set(false);
    return was;
  }

  // ── Auth actions ─────────────────────────────────────────────────────────────

  // Default login: MSAL if configured, otherwise local login page.
  login(): void {
    if (this.msal) { // checks whether the MsalService object exists.
      this.msal.loginRedirect({ scopes: environment.msal.scopes }); // it redirects the browser to Microsoft.
    } else {
      this.local?.login();
    }
  }

  // Explicit local login — navigates to /login regardless of MSAL state.
  loginLocal(): void {
    this.local?.login();
  }

  logout(): void {
    if (this.local?.isAuthenticated()) {
      this.local.logout();
      return;
    }
    if (this.msal) {
      this.msal.logoutRedirect();
    }
  }

  // ── Token acquisition ─────────────────────────────────────────────────────────
  // Local JWT takes priority when the user authenticated via local auth.

  async getAccessToken(): Promise<string | null> {        // Returns Local JWT or MSAL Access Token
    if (this.local?.isAuthenticated()) {                  // Check which login method is being used
      return this.local.getAccessToken();                   // returns local JWT from memory
    }
    return this._acquireMsalToken(false);                 // Get the Microsoft Access Token
  }  // false bcz Try to use a cached Access Token first. Don't immediately ask Microsoft for a new one.

  async getAccessTokenForced(): Promise<string | null> { //If the token is expired, force MSAL or Local authentication to obtain a fresh token.
    if (this.local?.isAuthenticated()) {
      return this.local.getAccessTokenForced();
    }
    return this._acquireMsalToken(true);
  }

  // Called by LocalLoginComponent after a successful /api/v1/auth/login response.
  setLocalAccessToken(token: string): void {   // The LocalAuthStrategy stores the JWT in memory and optionally in localStorage.
    this.local?.setAccessToken(token);
  }

  // ── Private helpers ───────────────────────────────────────────────────────────

  private async _acquireMsalToken(forceRefresh: boolean): Promise<string | null> {
    const account = this._account();
    if (!account || !this.msal) return null; // check  Logged-in Account and should be msal
    try {
      const result = await this.msal.instance.acquireTokenSilent({ // I need an Access Token for this user
        scopes: environment.msal.scopes,      // silent means no pop-up or redirect
        account,
        forceRefresh,
      });
      return result.accessToken;
    } catch (err) {
      if (err instanceof InteractionRequiredAuthError) {
        await this.msal.instance.acquireTokenRedirect({
          scopes: environment.msal.scopes,
          account,
        });
      }
      return null;
    }
  }
}
