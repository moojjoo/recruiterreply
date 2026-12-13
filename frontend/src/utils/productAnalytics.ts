/** Privacy-safe GA4 adapter. Event payloads are closed, bounded allowlists. */
export type ProductEventMap = {
  sign_up: { method: "password" | "google" | "cognito" };
  login: { method: "password" | "google" | "cognito" };
  analysis_completed: { feature: "analyze" };
  reply_generated: { feature: "generate" };
  offer_compared: { feature: "compare" };
  pricing_viewed: undefined;
  begin_checkout: { plan_tier: "professional" | "recruiter_pro"; billing_interval: "month" | "year" };
  subscription_upgrade_started: { from_tier: "professional"; to_tier: "recruiter_pro" };
  feature_error: { feature: "analyze" | "generate" | "compare"; error_code: "quota_exceeded" | "request_failed" };
  subscription_cancelled: undefined;
  page_view: { page_path: string; page_title: string };
};
export type ProductEvent = keyof ProductEventMap;
const CONSENT_KEY = "rr-cookie-consent-v1";
const PRODUCTION_HOST = "recruiterreply.com";
let previousPagePath: string | null = null;

function analyticsAvailable(): boolean {
  if (typeof window === "undefined" || typeof localStorage === "undefined") return false;
  if (window.location.protocol !== "https:" || window.location.hostname !== PRODUCTION_HOST) return false;
  try {
    const consent = JSON.parse(localStorage.getItem(CONSENT_KEY) || "null");
    return consent?.version === 1 && consent?.analytics === true && typeof window.gtag === "function";
  } catch {
    return false;
  }
}

export function trackProductEvent<E extends Exclude<ProductEvent, "page_view">>(
  event: E,
  ...args: ProductEventMap[E] extends undefined ? [] : [ProductEventMap[E]]
): void {
  if (!analyticsAvailable()) return;
  try {
    window.gtag?.("event", event, args[0] ?? {});
  } catch {
    // Analytics must never interrupt a user workflow.
  }
}

export function trackPageView(pathname: string, title: string): void {
  if (!analyticsAvailable()) return;
  const safePath = pathname.startsWith("/") ? pathname.split(/[?#]/, 1)[0] : "/";
  if (previousPagePath === safePath) return;
  previousPagePath = safePath;
  try {
    window.gtag?.("event", "page_view", { page_path: safePath, page_title: title.slice(0, 100) });
  } catch {
    // Analytics must never interrupt navigation.
  }
}

const NOT_PRODUCT_ERRORS = [400, 401, 403];

/**
 * Reports a failed AI request as one of two fixed codes. Invalid input, an expired session and
 * denied access are expected states, not product errors. Nothing from the error itself is sent.
 */
export function trackFeatureError(feature: ProductEventMap["feature_error"]["feature"], error: unknown): void {
  const details = error as { status?: number; response?: { status?: number } } | null | undefined;
  const status = details?.response?.status ?? details?.status;
  if (status !== undefined && NOT_PRODUCT_ERRORS.includes(status)) return;
  trackProductEvent("feature_error", { feature, error_code: status === 402 ? "quota_exceeded" : "request_failed" });
}

/**
 * Counts a cancellation that the server confirmed from a signed Stripe event. The server lets one
 * browser claim each event, so reloads, tabs and devices cannot count it twice. Nothing is claimed
 * or sent without consent, and the event ID never leaves RecruiterReply.
 */
export async function trackSubscriptionCancelled(
  eventId: string | null | undefined,
  claim: (eventId: string) => Promise<boolean>,
): Promise<void> {
  if (!eventId || !analyticsAvailable()) return;
  try {
    if (await claim(eventId)) trackProductEvent("subscription_cancelled");
  } catch {
    // An uncounted cancellation is better than one counted twice.
  }
}
