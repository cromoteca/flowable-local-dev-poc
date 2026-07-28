import { Injectable } from '@angular/core';
import Keycloak from 'keycloak-js';

@Injectable({ providedIn: 'root' })
export class AuthService {
  private kc = new Keycloak({
    url: 'http://localhost:8180',
    realm: 'juice-bar',
    clientId: 'angular-app'
  });

  get token(): string | undefined {
    return this.kc.token;
  }

  get username(): string | undefined {
    return this.kc.tokenParsed?.['preferred_username'] as string | undefined;
  }

  get email(): string | undefined {
    return this.kc.tokenParsed?.['email'] as string | undefined;
  }

  get fullName(): string | undefined {
    return (this.kc.tokenParsed?.['name'] as string | undefined)
      ?? this.username;
  }

  get groups(): string[] {
    return (this.kc.tokenParsed?.['groups'] as string[] | undefined) ?? [];
  }

  get isAuthenticated(): boolean {
    return !!this.kc.authenticated;
  }

  get isCustomer(): boolean { return this.groups.includes('customer'); }
  get isBarista(): boolean  { return this.groups.includes('barista'); }
  get isStockroom(): boolean { return this.groups.includes('stockroom'); }
  get isManager(): boolean  { return this.groups.includes('manager'); }
  get isStaff(): boolean    { return this.isBarista || this.isStockroom || this.isManager; }

  async init(): Promise<void> {
    await this.kc.init({
      onLoad: 'check-sso',
      silentCheckSsoRedirectUri: window.location.origin + '/silent-check-sso.html'
    });
    // Schedule background token refresh
    this.kc.onTokenExpired = () => this.kc.updateToken(60).catch(() => this.kc.login());
  }

  login(): void {
    this.kc.login();
  }

  logout(): void {
    this.kc.logout({ redirectUri: window.location.origin });
  }
}
