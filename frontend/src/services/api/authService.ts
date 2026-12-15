import apiClient from "./apiClient";
import { LinkedIdentity, PendingIdentityLink, SignInMethod, User } from "../../types/index";

export const authService = {
  login: (email: string, password: string) =>
    apiClient.post<{ token?: string; user: User }>("/auth/login", {
      email,
      password,
    }),

  register: (email: string, password: string, name: string) =>
    apiClient.post<{ token?: string; user: User }>("/auth/register", {
      email,
      password,
      name,
    }),
  requestPasswordRecovery: (email: string) =>
    apiClient.post("/auth/password-recovery/request", { email }),
  completePasswordRecovery: (email: string, password: string, code?: string, token?: string) =>
    apiClient.post("/auth/password-recovery/complete", { email, password, code, token }),
  googleLoginStart: () => apiClient.get<{ redirectUrl: string }>('/auth/google/start'),
  cognitoLoginStart: (provider?: "Google") => apiClient.get<{ authorizationUrl: string }>(
    '/auth/cognito/start',
    provider ? { params: { provider } } : undefined,
  ),
  cognitoLinkStart: (method: SignInMethod, replaceExisting = false) => apiClient.post<{ authorizationUrl: string }>(
    '/auth/cognito/link/start', undefined, { params: { method, replaceExisting } }),
  getIdentities: () => apiClient.get<LinkedIdentity[]>('/auth/identities'),
  getPendingLink: () => apiClient.get<PendingIdentityLink>('/auth/cognito/link/pending'),
  confirmPendingLink: () => apiClient.post<{ method: SignInMethod; outcome: string; signedOut: boolean }>(
    '/auth/cognito/link/confirm'),
  cancelPendingLink: () => apiClient.post('/auth/cognito/link/cancel'),
  getCurrentUser: () => apiClient.get<User>("/auth/me"),
  logout: () => apiClient.post("/auth/logout"),
};
