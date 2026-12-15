import axios, { AxiosError } from 'axios';
import { AccountInfo, AuthSettings, CurrentUser } from '../models/auth/auth';
import { DemoVisits } from '../models/demo/demoVisits';

// Its own axios instance: the sign-in pages show errors inline, so the app-wide interceptors in apiAgent (toasts,
// the session-expired handling) must not run for these calls.
const http = axios.create({ baseURL: import.meta.env.VITE_API_URL, timeout: 30_000 });

const authApi = {
  getSettings: () => http.get<AuthSettings>('/auth/settings').then(r => r.data),

  // null when nobody is signed in.
  getMe: async (): Promise<CurrentUser | null> => {
    try {
      return (await http.get<CurrentUser>('/auth/me')).data;
    } catch (error) {
      if (error instanceof AxiosError && error.response?.status === 401) {
        return null;
      }
      throw error;
    }
  },

  // useCookies: the session lives in an HttpOnly cookie, so no token is ever visible to JavaScript.
  login: (email: string, password: string) =>
    http.post('/auth/login', { email, password }, { params: { useCookies: true } }).then(() => undefined),
  logout: () => http.post('/auth/logout').then(() => undefined),
  // captchaToken: when the server asks for a CAPTCHA (AuthSettings.captchaProvider).
  register: (email: string, password: string, captchaToken: string | null) =>
    http.post('/auth/register', { email, password }, { headers: captchaHeaders(captchaToken) }).then(() => undefined),

  resendConfirmation: (email: string) => http.post('/auth/resendConfirmationEmail', { email }).then(() => undefined),
  // The query of the link in the confirmation email (userId, code, and changedEmail when the address changed).
  confirmEmail: (query: URLSearchParams) => http.get('/auth/confirmEmail', { params: query }).then(() => undefined),

  forgotPassword: (email: string) => http.post('/auth/forgotPassword', { email }).then(() => undefined),
  resetPassword: (email: string, resetCode: string, newPassword: string) =>
    http.post('/auth/resetPassword', { email, resetCode, newPassword }).then(() => undefined),

  getAccount: () => http.get<AccountInfo>('/auth/account').then(r => r.data),
  // currentPassword: null when the account has no password yet (it gets its first one).
  setPassword: (currentPassword: string | null, newPassword: string) =>
    http.post('/auth/account/password', { currentPassword, newPassword }).then(() => undefined),
  unlinkProvider: (provider: string) => http.delete(`/auth/account/logins/${encodeURIComponent(provider)}`).then(() => undefined),
  // The password, or for an account without one, its email typed in as confirmation.
  deleteAccount: (proof: { password?: string; email?: string }) => http.post('/auth/account/delete', proof).then(() => undefined),

  // The public demo. termsVersion: DEMO_TERMS_VERSION, the terms the visitor agreed to.
  demoJoin: (inviteCode: string, name: string, email: string, termsVersion: string, captchaToken: string | null) =>
    http.post('/demo/join', { inviteCode, name, email, termsVersion }, { headers: captchaHeaders(captchaToken) }).then(() => undefined),
  demoSignInLink: (email: string, termsVersion: string, captchaToken: string | null) =>
    http.post('/demo/sign-in-link', { email, termsVersion }, { headers: captchaHeaders(captchaToken) }).then(() => undefined),
  // Writes to the demo's owner; the server sends an email and stores nothing.
  demoContact: (name: string, email: string, message: string, captchaToken: string | null) =>
    http.post('/demo/contact', { name, email, message }, { headers: captchaHeaders(captchaToken) }).then(() => undefined),
  // Signs this browser in as a new guest (sets the session cookie).
  demoStart: (token: string) => http.post('/demo/start', { token }).then(() => undefined),
  // The start page was opened (countVisit).
  demoVisit: () => http.post('/demo/visit').then(() => undefined),
  // For an admin only.
  getDemoVisits: () => http.get<DemoVisits>('/demo/visits').then(r => r.data),
};

// A solved CAPTCHA travels in a header: Identity's register endpoint has a fixed body.
export function captchaHeaders(captchaToken: string | null | undefined): Record<string, string> {
  return captchaToken ? { 'Captcha-Token': captchaToken } : {};
}

// Linking a provider is a full-page navigation too; the browser comes back to /account.
export function linkProviderUrl(provider: string) {
  return `${import.meta.env.VITE_API_URL}/auth/account/link/${encodeURIComponent(provider.toLowerCase())}`;
}

// Sign-in with a provider is a full-page navigation (to the provider and back), not an API call.
export function externalSignInUrl(provider: string, returnTo: string) {
  const query = new URLSearchParams({ returnTo });
  return `${import.meta.env.VITE_API_URL}/auth/external/${encodeURIComponent(provider.toLowerCase())}?${query.toString()}`;
}

export default authApi;
