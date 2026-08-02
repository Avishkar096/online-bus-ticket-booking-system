import { Injectable } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';

export interface TokenResponse {     // service does the api registration
  accessToken: string;
  expiresIn: number;
  tokenType: 'Bearer';
}

export interface RegisterResponse {   // This interface tells TypeScript exactly what to expect for type safety.
  message: string;
  userId: string;
}

@Injectable({ providedIn: 'root' })   // tells angular that this class is service and participate it in DI "providedIn: 'root'" creates a single instance of the service that is shared across the entire application.
export class LocalAuthApiService {
  constructor(private readonly http: HttpClient) {}  // Angular provides HttpClient for: Get,post. Without HttpClient, your Angular application cannot communicate with the backend API.

  register(email: string, password: string, displayName: string) {
    return firstValueFrom(                                    // HttpClient returns an Observable.I converted the Observable into a Promise using firstValueFrom(). lets me use async/await
      this.http.post<RegisterResponse>('/api/v1/auth/register', { email, password, displayName }),     // The request has only been constructed
    );
  }

  login(email: string, password: string) {
    return firstValueFrom(
      this.http.post<TokenResponse>('/api/v1/auth/login', { email, password }, { withCredentials: true }), // tells the browser This request may use cookies
    );     // if server sends cookie, prwithout withCredentials: true the browser ignores it.
  }

  refresh() {        // Server sends cookie to refresh
    return firstValueFrom(
      this.http.post<TokenResponse>('/api/v1/auth/refresh', {}, { withCredentials: true }),
    );
  }

  logout() {         // Browser sends cookie to logout
    return firstValueFrom(
      this.http.post<void>('/api/v1/auth/logout', {}, { withCredentials: true }),
    );
  }

  verifyEmail(token: string) {
    return firstValueFrom(
      this.http.get<{ message: string }>(`/api/v1/auth/verify-email?token=${encodeURIComponent(token)}`),
    );
  }

  forgotPassword(email: string) {
    return firstValueFrom(
      this.http.post<{ message: string }>('/api/v1/auth/forgot-password', { email }),
    );
  }

  resetPassword(token: string, newPassword: string) {
    return firstValueFrom(
      this.http.post<{ message: string }>('/api/v1/auth/reset-password', { token, newPassword }),
    );
  }

  // ── Account linking ─────────────────────────────────────────────────────────

  getLinkedAccounts() {     // returs a list of linked accounts microsoft, local auth.
    return firstValueFrom(
      this.http.get<{ provider: string; linkedAt: string }[]>('/api/v1/users/me/linked-accounts'),
    );
  }

  linkLocal(password: string) {
    return firstValueFrom(
      this.http.post<void>('/api/v1/users/me/link-local', { password }),
    );
  }

  unlinkProvider(provider: string) {
    return firstValueFrom(
      this.http.delete<void>(`/api/v1/users/me/linked-accounts/${provider}`),
    );
  }
}
