import apiClient from "./apiClient";

export interface SupportTicket {
  id: string;
  status: "open" | "resolved";
  message: string;
  createdAt: string;
  resolvedAt: string | null;
}

export interface SupportSource {
  path: string;
  section: string;
}

export type SupportVerdict = "correct" | "incorrect" | "needs-review";

export interface SupportReviewItem {
  id: string;
  userId: string;
  customerEmail: string;
  message: string;
  status: "open" | "resolved";
  outcome: "draft" | "escalate";
  reason: string;
  category: string;
  articleId: string | null;
  confidence: number;
  draftText: string;
  sources: SupportSource[];
  knowledgeVersion: string;
  reviewVerdict: SupportVerdict | null;
  createdAt: string;
  resolvedAt: string | null;
}

export interface SupportReviewMetrics {
  tickets: number;
  open: number;
  escalated: number;
  escalationRate: number;
  reviewed: number;
  correct: number;
  incorrect: number;
  needsReview: number;
  draftAccuracy: number | null;
  medianHoursToResolve: number | null;
  knowledgeVersion: string;
}

/** Support intake (#656). Every route answers 404 while the support feature is off. */
export const supportService = {
  createTicket: (message: string) => apiClient.post<SupportTicket>("/support/tickets", { message }),
  listTickets: () => apiClient.get<SupportTicket[]>("/support/tickets"),
  /** Reviewer-only. Other users get 404. */
  reviewQueue: (status: "open" | "resolved" = "open") =>
    apiClient.get<SupportReviewItem[]>("/support/review", { params: { status } }),
  recordReview: (id: string, verdict: SupportVerdict | null, resolve: boolean) =>
    apiClient.post<SupportReviewItem>(`/support/review/${id}`, { verdict, resolve }),
  reviewMetrics: () => apiClient.get<SupportReviewMetrics>("/support/review/metrics"),
};
