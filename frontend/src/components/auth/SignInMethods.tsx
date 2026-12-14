import React, { useCallback, useEffect, useState } from "react";
import { useSearchParams } from "react-router-dom";
import { Button } from "../common/Button";
import { Card } from "../common/Card";
import { LoadingSpinner } from "../common/LoadingSpinner";
import { useToast } from "../../hooks/useToast";
import { authService } from "../../services/api/authService";
import { LinkedIdentity, PendingIdentityLink, SignInMethod } from "../../types/index";
import { formatLocalDate } from "../../utils/dateTime";

const METHOD_LABELS: Record<SignInMethod, string> = {
  email: "Email",
  google: "Google",
};

// Lists the sign-in methods linked to this profile and links new ones (#712). A new method is
// only linked after the user signs in with it and then confirms here.
export const SignInMethods: React.FC = () => {
  const { showToast } = useToast();
  const [searchParams, setSearchParams] = useSearchParams();
  const [identities, setIdentities] = useState<LinkedIdentity[] | null>(null);
  const [pending, setPending] = useState<PendingIdentityLink | null>(null);
  const [busy, setBusy] = useState<string | null>(null);

  const loadIdentities = useCallback(() => authService.getIdentities()
    .then((response) => setIdentities(response.data))
    .catch(() => {
      setIdentities([]);
      showToast("Failed to load your sign-in methods.", "error");
    }), [showToast]);

  useEffect(() => {
    // State is set only in the promise callbacks, after the request completes.
    void authService.getIdentities()
      .then((response) => setIdentities(response.data))
      .catch(() => {
        setIdentities([]);
        showToast("Failed to load your sign-in methods.", "error");
      });
  }, [showToast]);

  useEffect(() => {
    if (searchParams.get("link") !== "confirm") return;
    authService.getPendingLink()
      .then((response) => setPending(response.data))
      .catch(() => showToast("That sign-in method could not be linked. No account changes were made.", "error", 0));
  }, [searchParams, showToast]);

  const clearLinkParam = () => {
    const next = new URLSearchParams(searchParams);
    next.delete("link");
    setSearchParams(next, { replace: true });
  };

  const startLink = async (method: SignInMethod, replaceExisting: boolean) => {
    setBusy(`start-${method}`);
    try {
      const response = await authService.cognitoLinkStart(method, replaceExisting);
      window.location.href = response.data.authorizationUrl;
    } catch (error) {
      const status = (error as { response?: { status?: number } }).response?.status;
      showToast(status === 401
        ? "For your security, sign out and sign in again, then add the sign-in method within 15 minutes."
        : "Linking sign-in methods is currently unavailable.", "error");
      setBusy(null);
    }
  };

  const confirm = async () => {
    setBusy("confirm");
    try {
      const response = await authService.confirmPendingLink();
      if (response.data.signedOut) {
        window.location.href = "/login";
        return;
      }
      showToast(`${METHOD_LABELS[response.data.method]} sign-in is now linked to this account.`, "success");
      setPending(null);
      clearLinkParam();
      await loadIdentities();
    } catch {
      showToast("That sign-in method could not be linked. No account changes were made.", "error", 0);
      setPending(null);
      clearLinkParam();
    } finally {
      setBusy(null);
    }
  };

  const cancel = async () => {
    setBusy("cancel");
    try {
      await authService.cancelPendingLink();
    } finally {
      setPending(null);
      clearLinkParam();
      setBusy(null);
      showToast("Linking cancelled. No account changes were made.", "info");
    }
  };

  const has = (method: SignInMethod) => identities?.some((identity) => identity.method === method) ?? false;

  return (
    <Card elevated className="mt-6">
      <h2 id="sign-in-methods-heading" className="text-2xl font-bold mb-2">Sign-in methods</h2>
      <p className="text-gray-600 mb-4">
        Sign in to this same account with email or Google. Your plan, billing and saved work stay with the account.
      </p>

      {pending && (
        <section
          aria-labelledby="pending-link-heading"
          className="mb-4 rounded border border-primary-300 bg-primary-50 p-4"
        >
          <h3 id="pending-link-heading" className="text-lg font-semibold">
            Confirm {METHOD_LABELS[pending.method]} sign-in
          </h3>
          <p className="mt-1 text-gray-800">
            Link the {METHOD_LABELS[pending.method]} sign-in for <strong>{pending.maskedEmail}</strong> to this account?
            {pending.replacesExisting && ` It replaces any ${METHOD_LABELS[pending.method]} sign-in already linked; that one will stop working.`}
          </p>
          <div className="mt-3 flex flex-wrap gap-3">
            <Button type="button" isLoading={busy === "confirm"} disabled={busy !== null} onClick={confirm}>
              Link {METHOD_LABELS[pending.method]} sign-in
            </Button>
            <Button type="button" variant="secondary" disabled={busy !== null} onClick={cancel}>
              Cancel
            </Button>
          </div>
        </section>
      )}

      {identities === null ? (
        <LoadingSpinner size="md" />
      ) : (
        <ul aria-label="Linked sign-in methods" className="mb-4 space-y-2">
          {identities.map((identity) => (
            <li key={`${identity.method}-${identity.linkedAt}`} className="text-gray-900">
              <span className="font-semibold">{identity.method ? METHOD_LABELS[identity.method] : "Sign-in"}</span>
              {" "}{identity.maskedEmail}
              {" · "}linked <time dateTime={identity.linkedAt}>{formatLocalDate(identity.linkedAt)}</time>
              {identity.currentSession && <span className="text-gray-600"> (signed in now)</span>}
            </li>
          ))}
        </ul>
      )}

      <div className="flex flex-wrap gap-3">
        {!has("email") && (
          <Button type="button" variant="secondary" isLoading={busy === "start-email"} disabled={busy !== null}
            onClick={() => void startLink("email", false)}>
            Add email sign-in
          </Button>
        )}
        <Button type="button" variant="secondary" isLoading={busy === "start-google"} disabled={busy !== null}
          onClick={() => void startLink("google", has("google"))}>
          {has("google") ? "Replace Google account" : "Link Google account"}
        </Button>
      </div>
    </Card>
  );
};
