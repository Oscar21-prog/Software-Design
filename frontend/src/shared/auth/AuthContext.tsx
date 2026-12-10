import React, { createContext, useContext, useMemo, useState } from 'react';
import { Navigate, useLocation } from 'react-router-dom';
import { apiFetch, clearTokens, getAccessToken, getRefreshToken, setTokens } from '../api/httpClient';

export type EmployeeRole = 'COMPLIANCE' | 'SUPPORT' | 'LOAN_OFFICER' | 'ACCOUNTANT' | 'ADMIN';
export type UserRole = 'CUSTOMER' | EmployeeRole;
export interface AuthSession { userId: string; customerId?: string; role: UserRole; isEmployee: boolean; }

interface AuthContextValue {
  session: AuthSession | null;
  startLogin: (email: string, password: string, deviceName: string) => Promise<string>;
  verifyLogin: (challengeId: string, code: string) => Promise<AuthSession>;
  logout: () => Promise<void>;
}

const AuthContext = createContext<AuthContextValue | null>(null);

function decodeJwt(token: string): AuthSession | null {
  try {
    const b64 = token.split('.')[1].replace(/-/g, '+').replace(/_/g, '/');
    const claims = JSON.parse(atob(b64)) as Record<string, string>;
    const userId = claims.sub || claims['http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier'] || '';
    const role = (claims.role || claims['http://schemas.microsoft.com/ws/2008/06/identity/claims/role'] || 'CUSTOMER').toUpperCase();
    const ttype = (claims.token_type || claims.type || '').toUpperCase();
    const isEmployee = ttype === 'EMPLOYEE' || ['COMPLIANCE', 'SUPPORT', 'LOAN_OFFICER', 'ACCOUNTANT', 'ADMIN'].includes(role);
    return { userId, customerId: claims.customer_id || claims.customerId, role: role as UserRole, isEmployee };
  } catch { return null; }
}

export function AuthProvider({ children }: { children: React.ReactNode }) {
  const [session, setSession] = useState<AuthSession | null>(() => {
    const t = getAccessToken();
    return t ? decodeJwt(t) : null;
  });
  const value = useMemo<AuthContextValue>(() => ({
    session,
    async startLogin(email, password, deviceName) {
      const r = await apiFetch<{ challengeId: string }>('/api/v1/auth/login', { method: 'POST', body: JSON.stringify({ email, password, deviceName }) }, false);
      return r.challengeId;
    },
    async verifyLogin(challengeId, code) {
      const r = await apiFetch<{ accessToken: string; refreshToken: string }>('/api/v1/auth/verify', { method: 'POST', body: JSON.stringify({ challengeId, code }) }, false);
      setTokens(r.accessToken, r.refreshToken);
      const s = decodeJwt(r.accessToken);
      if (!s) throw new Error('Invalid token');
      setSession(s);
      return s;
    },
    async logout() {
      const rt = getRefreshToken();
      if (rt) { try { await apiFetch('/api/v1/auth/logout', { method: 'POST', body: JSON.stringify({ refreshToken: rt }) }, false); } catch {} }
      clearTokens();
      setSession(null);
    },
  }), [session]);
  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

export function useAuth() {
  const ctx = useContext(AuthContext);
  if (!ctx) throw new Error('Missing AuthProvider');
  return ctx;
}

export function RequireArea({ area, children }: { area: 'app' | 'backoffice'; children: React.ReactNode }) {
  const { session } = useAuth();
  const loc = useLocation();
  if (!session) return <Navigate to="/login" state={{ from: loc.pathname }} replace />;
  if (area === 'backoffice' && !session.isEmployee) return <Navigate to="/app/home" replace />;
  if (area === 'app' && session.isEmployee) return <Navigate to="/backoffice" replace />;
  return <>{children}</>;
}
