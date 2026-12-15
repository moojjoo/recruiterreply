import React, { useEffect, useState } from "react";
import { isAxiosError } from "axios";
import { MainLayout } from "../components/layout/MainLayout";
import { Card } from "../components/common/Card";
import { Button } from "../components/common/Button";
import { TextArea } from "../components/common/TextArea";
import { LoadingSpinner } from "../components/common/LoadingSpinner";
import { ErrorPage } from "../components/common/ErrorPage";
import { supportService, SupportTicket } from "../services/api/supportService";
import { formatLocalDateTime } from "../utils/dateTime";

const MAX_LENGTH = 2000;

/**
 * Signed-in support requests (#656). A person reads every request and replies by email;
 * the page never shows an automated answer.
 */
export const Support: React.FC = () => {
  const [tickets, setTickets] = useState<SupportTicket[]>([]);
  const [status, setStatus] = useState<"loading" | "ready" | "not-found" | "error">("loading");
  const [message, setMessage] = useState("");
  const [fieldError, setFieldError] = useState("");
  const [notice, setNotice] = useState("");
  const [isSending, setIsSending] = useState(false);
  const [reloadKey, setReloadKey] = useState(0);

  useEffect(() => {
    let active = true;
    supportService.listTickets().then(
      (response) => {
        if (!active) return;
        setTickets(response.data);
        setStatus("ready");
      },
      (error: unknown) => {
        if (!active) return;
        setStatus(isAxiosError(error) && error.response?.status === 404 ? "not-found" : "error");
      },
    );
    return () => { active = false; };
  }, [reloadKey]);

  const submit = async (event: React.FormEvent) => {
    event.preventDefault();
    setNotice("");
    const trimmed = message.trim();
    if (!trimmed) {
      setFieldError("Describe what you need help with.");
      return;
    }
    setFieldError("");
    setIsSending(true);
    try {
      await supportService.createTicket(trimmed);
      setMessage("");
      setNotice("Thanks. We received your request and will reply by email.");
      setReloadKey((key) => key + 1);
    } catch (error: unknown) {
      const apiError = isAxiosError(error) ? (error.response?.data as { error?: string } | undefined)?.error : undefined;
      setNotice(apiError ?? "Your request could not be sent. Try again later.");
    } finally {
      setIsSending(false);
    }
  };

  if (status === "not-found") return <ErrorPage status={404} />;

  return (
    <MainLayout>
      <div className="mx-auto max-w-3xl space-y-6 p-4">
        <h1 className="text-2xl font-bold">Contact support</h1>
        <Card className="p-4">
          <form onSubmit={submit} noValidate>
            <TextArea
              label="How can we help?"
              value={message}
              onChange={(event) => setMessage(event.target.value)}
              maxLength={MAX_LENGTH}
              rows={6}
              required
              aria-invalid={fieldError ? true : undefined}
              error={fieldError}
              helper="Don't include passwords, payment card numbers or other secrets. A person reads every request."
            />
            <div className="mt-3 flex items-center gap-3">
              <Button type="submit" disabled={isSending}>
                {isSending ? "Sending…" : "Send request"}
              </Button>
              <p aria-live="polite" role="status" className="text-sm">{notice}</p>
            </div>
          </form>
        </Card>
        <section aria-labelledby="support-history">
          <h2 id="support-history" className="text-lg font-semibold">Your requests</h2>
          {status === "loading" && <LoadingSpinner />}
          {status === "error" && <p role="alert">Your requests could not be loaded.</p>}
          {status === "ready" && tickets.length === 0 && <p className="text-sm text-gray-700">You have no requests yet.</p>}
          {tickets.length > 0 && (
            <ul className="mt-2 space-y-2">
              {tickets.map((ticket) => (
                <li key={ticket.id}>
                  <Card className="p-3">
                    <p className="text-sm text-gray-700">
                      {formatLocalDateTime(ticket.createdAt)} · {ticket.status === "open" ? "Open" : "Resolved"}
                    </p>
                    <p className="mt-1 whitespace-pre-wrap break-words">{ticket.message}</p>
                  </Card>
                </li>
              ))}
            </ul>
          )}
        </section>
      </div>
    </MainLayout>
  );
};
