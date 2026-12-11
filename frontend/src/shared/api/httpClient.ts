export class ApiError extends Error {
  constructor(
    readonly status: number,
    readonly code: string,
    message: string,
    readonly fieldErrors?: Record<string, string[]>,
  ) {
    super(message || Object.values(fieldErrors ?? {}).flat().join(' ') || 'Request failed.');
  }
}
const ACCESS_KEY = 'ebank.accessToken';
const REFRESH_KEY = 'ebank.refreshToken';
export const getAccessToken = () => window.localStorage.getItem(ACCESS_KEY);
export const getRefreshToken = () => window.localStorage.getItem(REFRESH_KEY);
export function setTokens(accessToken: string, refreshToken?: string) {
  window.localStorage.setItem(ACCESS_KEY, accessToken);
  if (refreshToken) window.localStorage.setItem(REFRESH_KEY, refreshToken);
}
export function clearTokens() {
  window.localStorage.removeItem(ACCESS_KEY);
  window.localStorage.removeItem(REFRESH_KEY);
}
export async function apiFetch<T>(path: string, options: RequestInit = {}, retry = true): Promise<T> {
  const headers = new Headers(options.headers || {});
  if (!headers.has('Content-Type') && options.body) headers.set('Content-Type', 'application/json');
  const token = getAccessToken();
  if (token) headers.set('Authorization', `Bearer ${token}`);
  const res = await fetch(path, { ...options, headers });
  if (res.status === 401 && retry && getRefreshToken()) {
    const r = await fetch('/api/v1/auth/refresh', {
      method: 'POST', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ refreshToken: getRefreshToken() }),
    });
    if (r.ok) {
      const data = (await r.json()) as { accessToken?: string };
      if (data?.accessToken) { setTokens(data.accessToken); return apiFetch<T>(path, options, false); }
    }
    clearTokens();
  }
  if (!res.ok) {
    const body = await res.json().catch(() => null) as {
      error?: { code?: string; message?: string };
      errors?: Record<string, string[]>;
      detail?: string;
      title?: string;
    } | null;
    if (body?.error?.code || body?.error?.message) {
      throw new ApiError(
        res.status,
        body.error.code || `HTTP_${res.status}`,
        body.error.message || body.title || res.statusText || 'Request failed.',
      );
    }
    if (body?.errors && typeof body.errors === 'object') {
      const fieldErrors = Object.fromEntries(
        Object.entries(body.errors).map(([field, messages]) => [
          field.replace(/^\$\.?/, '').split('.').pop()?.replace(/\[\d+\]$/, '') || field,
          Array.isArray(messages) ? messages.map(String) : [String(messages)],
        ]),
      );
      throw new ApiError(
        res.status,
        'VALIDATION_ERROR',
        body.detail || body.title || '',
        fieldErrors,
      );
    }
    if (body?.detail || body?.title) {
      throw new ApiError(res.status, `HTTP_${res.status}`, body.detail || body.title || 'Request failed.');
    }
    throw new ApiError(res.status, `HTTP_${res.status}`, res.statusText || 'Request failed');
  }
  if (res.status === 204) return undefined as T;
  const txt = await res.text();
  return (txt ? JSON.parse(txt) : undefined) as T;
}
