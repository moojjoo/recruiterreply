import React, { useEffect, useState } from "react";
import { isAxiosError } from "axios";
import { MainLayout } from "../components/layout/MainLayout";
import { Card } from "../components/common/Card";
import { Button } from "../components/common/Button";
import { LoadingSpinner } from "../components/common/LoadingSpinner";
import { ErrorPage } from "../components/common/ErrorPage";
import {
  supportService,
  SupportReviewItem,
  SupportReviewMetrics,
  SupportVerdict,
} from "../services/api/supportService";
import { formatLocalDateTime } from "../utils/dateTime";

const VERDICTS: Array<[SupportVerdict, string]> = [
  ["correct", "Draft correct"],
  ["incorrect", "Draft incorrect"],
  ["needs-review", "Needs more review"],
];

const percent = (value: number | null) => (value === null ? "Unknown" : `${Math.round(value * 100)}%`);

/**
 * Reviewer-only queue for the draft-only support agent (#656). Drafts are suggestions for a
 * person to check and send from their own email; nothing here contacts the customer.
 */
export const OwnerSupport: React.FC = () => {
  const [view, setView] = useState<"open" | "resolved">("open");
  const [items, setItems] = useState<SupportReviewItem[]>([]);
  const [metrics, setMetrics] = useState<SupportReviewMetrics | null>(null);
  const [status, setStatus] = useState<"loading" | "ready" | "not-found" | "error">("loading");
  const [notice, setNotice] = useState("");
  const [busyId, setBusyId] = useState<string | null>(null);
  const [reloadKey, setReloadKey] = useState(0);

  useEffect(() => {
    let active = true;
    Promise.all([supportService.reviewQueue(view), supportService.reviewMetrics()]).then(
      ([queue, summary]) => {
        if (!active) return;
        setItems(queue.data);
        setMetrics(summary.data);
        setStatus("ready");
      },
      (error: unknown) => {
        if (!active) return;
        setStatus(isAxiosError(error) && error.response?.status === 404 ? "not-found" : "error");
      },
    );
    return () => { active = false; };
  }, [view, reloadKey]);

  const record = async (item: SupportReviewItem, verdict: SupportVerdict | null, resolve: boolean) => {
    setBusyId(item.id);
    setNotice("");
    try {
      await supportService.recordReview(item.id, verdict, resolve);
      setNotice(resolve ? "Request marked resolved." : "Review saved.");
      setReloadKey((key) => key + 1);
    } catch {
      setNotice("The review could not be saved. Try again.");
    } finally {
      setBusyId(null);
    }
  };

  if (status === "not-found") return <ErrorPage status={404} />;

  return (
    <MainLayout>
      <div className="mx-auto max-w-5xl space-y-6 p-4">
        <h1 className="text-2xl font-bold">Support review</h1>
        <p className="text-sm text-gray-700">
          Drafts are suggestions only. Check each one, reply to the customer from your own email, then mark the request resolved.
          Billing, refunds, account deletion and security requests always need a person.
        </p>
        {metrics && (
          <Card className="p-4">
            <h2 className="text-lg font-semibold">Measurements</h2>
            <dl className="mt-2 grid grid-cols-2 gap-x-4 gap-y-1 text-sm md:grid-cols-4">
              <dt>Requests</dt><dd className="font-medium">{metrics.tickets}</dd>
              <dt>Open</dt><dd className="font-medium">{metrics.open}</dd>
              <dt>Escalation rate</dt><dd className="font-medium">{percent(metrics.escalationRate)}</dd>
              <dt>Draft accuracy (reviewed)</dt><dd className="font-medium">{percent(metrics.draftAccuracy)}</dd>
              <dt>Reviewed</dt><dd className="font-medium">{metrics.reviewed}</dd>
              <dt>Median hours to resolve</dt>
              <dd className="font-medium">{metrics.medianHoursToResolve === null ? "Unknown" : metrics.medianHoursToResolve.toFixed(1)}</dd>
              <dt>Knowledge version</dt><dd className="font-medium"><code>{metrics.knowledgeVersion}</code></dd>
            </dl>
          </Card>
        )}
        <div role="group" aria-label="Show requests" className="flex gap-2">
          <Button variant={view === "open" ? "primary" : "secondary"} aria-pressed={view === "open"} onClick={() => setView("open")}>Open</Button>
          <Button variant={view === "resolved" ? "primary" : "secondary"} aria-pressed={view === "resolved"} onClick={() => setView("resolved")}>Resolved</Button>
        </div>
        <p aria-live="polite" role="status" className="text-sm">{notice}</p>
        {status === "loading" && <LoadingSpinner />}
        {status === "error" && <p role="alert">The support queue could not be loaded.</p>}
        {status === "ready" && items.length === 0 && <p className="text-sm text-gray-700">No {view} requests.</p>}
        <ul className="space-y-4">
          {items.map((item) => (
            <li key={item.id}>
              <Card className="p-4">
                <h2 className="text-base font-semibold">
                  {item.customerEmail} · {formatLocalDateTime(item.createdAt)}
                </h2>
                <p className="mt-2 whitespace-pre-wrap break-words">{item.message}</p>
                <p className="mt-3 text-sm">
                  <strong>{item.outcome === "escalate" ? "Needs a person" : "Suggested draft"}</strong>
                  {" · "}{item.category} · {item.reason}
                  {item.outcome === "draft" && ` · confidence ${percent(item.confidence)}`}
                </p>
                <p className="mt-1 whitespace-pre-wrap rounded bg-gray-100 p-2 text-sm text-gray-900">{item.draftText}</p>
                {item.sources.length > 0 && (
                  <ul className="mt-1 list-disc pl-5 text-xs text-gray-700">
                    {item.sources.map((source) => (
                      <li key={`${source.path}#${source.section}`}><code>{source.path}</code>: {source.section}</li>
                    ))}
                  </ul>
                )}
                <div className="mt-3 flex flex-wrap gap-2" role="group" aria-label="Review this draft">
                  {VERDICTS.map(([verdict, label]) => (
                    <Button
                      key={verdict}
                      variant={item.reviewVerdict === verdict ? "primary" : "secondary"}
                      aria-pressed={item.reviewVerdict === verdict}
                      disabled={busyId === item.id}
                      onClick={() => record(item, verdict, false)}
                    >
                      {label}
                    </Button>
                  ))}
                  {item.status === "open" && (
                    <Button disabled={busyId === item.id} onClick={() => record(item, null, true)}>Mark resolved</Button>
                  )}
                </div>
              </Card>
            </li>
          ))}
        </ul>
      </div>
    </MainLayout>
  );
};
