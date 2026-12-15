import React, { useEffect, useState } from "react";
import { isAxiosError } from "axios";
import { MainLayout } from "../components/layout/MainLayout";
import { Card } from "../components/common/Card";
import { Button } from "../components/common/Button";
import { LoadingSpinner } from "../components/common/LoadingSpinner";
import { ErrorPage } from "../components/common/ErrorPage";
import {
  billingEconomicsService,
  SubscriptionEconomicsDashboard,
  SubscriptionEconomicsReport,
} from "../services/api/billingService";
import { formatLocalDateTime } from "../utils/dateTime";
import { formatCount, formatMoney } from "../utils/revenueFormat";

const PLAN_LABELS: Record<string, string> = {
  professional: "Professional",
  recruiter_pro: "Recruiter Pro",
  free: "Free",
  unknown: "Unknown plan",
};

function monthLabel(report: SubscriptionEconomicsReport): string {
  return new Intl.DateTimeFormat(undefined, { month: "short", year: "numeric", timeZone: "UTC" })
    .format(new Date(report.periodStartUtc));
}

function primaryCurrency(report: SubscriptionEconomicsReport) {
  return report.currencies.find((c) => c.currency === "USD") ?? report.currencies[0];
}

const ReportColumn: React.FC<{ title: string; report: SubscriptionEconomicsReport }> = ({ title, report }) => {
  const money = primaryCurrency(report);
  const currency = money?.currency ?? "USD";
  const rows: Array<[string, string]> = [
    ["Contracted MRR", formatMoney(report.contractedMrrMinor, currency)],
    ["Contracted ARR", formatMoney(report.contractedArrMinor, currency)],
    ["Paid active subscriptions", formatCount(report.paidActive)],
    ["Trials started", formatCount(report.trialsStarted)],
    ["Cash collected", formatMoney(money?.cashCollectedMinor ?? null, currency)],
    ["Tax included in payments", formatMoney(money?.taxMinor ?? null, currency)],
    ["Refunds", formatMoney(money?.refundsMinor ?? null, currency)],
    ["Stripe fees", formatMoney(money?.stripeFeesMinor ?? null, currency)],
    ["Failed payments", formatCount(report.failedPaymentInvoices)],
    ["Failed payments recovered", formatCount(report.recoveredPaymentInvoices)],
    ["AI cost", formatMoney(money?.aiCostMinor ?? null, currency)],
    ["Contribution (cash basis)", formatMoney(money?.contributionMinor ?? null, currency)],
  ];
  return (
    <Card className="p-4">
      <h2 className="text-lg font-semibold">{title}</h2>
      <p className="text-sm text-gray-600">
        {formatLocalDateTime(report.periodStartUtc)} to {formatLocalDateTime(report.periodEndUtc)}
      </p>
      <dl className="mt-3 grid grid-cols-2 gap-x-4 gap-y-1 text-sm">
        {rows.map(([label, value]) => (
          <React.Fragment key={label}>
            <dt className="text-gray-700">{label}</dt>
            <dd className="text-right font-medium">{value}</dd>
          </React.Fragment>
        ))}
      </dl>
      {report.warnings.length > 0 && (
        <div className="mt-3">
          <h3 className="text-sm font-semibold">Data warnings</h3>
          <ul className="list-disc pl-5 text-sm text-amber-800">
            {report.warnings.map((warning) => <li key={warning}><code>{warning}</code></li>)}
          </ul>
        </div>
      )}
    </Card>
  );
};

export const OwnerRevenue: React.FC = () => {
  const [dashboard, setDashboard] = useState<SubscriptionEconomicsDashboard | null>(null);
  const [status, setStatus] = useState<"loading" | "ready" | "not-found" | "error">("loading");
  const [message, setMessage] = useState("");
  const [isBackfilling, setIsBackfilling] = useState(false);

  const [reloadKey, setReloadKey] = useState(0);

  useEffect(() => {
    let active = true;
    billingEconomicsService.getDashboard(6).then(
      (response) => {
        if (!active) return;
        setDashboard(response.data);
        setStatus("ready");
      },
      (error: unknown) => {
        if (!active) return;
        setStatus(isAxiosError(error) && error.response?.status === 404 ? "not-found" : "error");
      },
    );
    return () => { active = false; };
  }, [reloadKey]);

  const backfill = async () => {
    setIsBackfilling(true);
    setMessage("");
    try {
      const { data } = await billingEconomicsService.backfill();
      setMessage(`Stripe sync recorded ${data.subscriptionStates} subscription states, ${data.paidInvoices} paid invoices and ${data.refunds} refunds.`);
      setReloadKey((key) => key + 1);
    } catch {
      setMessage("Stripe sync failed. Try again later.");
    } finally {
      setIsBackfilling(false);
    }
  };

  if (status === "not-found") return <ErrorPage status={404} />;

  return (
    <MainLayout>
      <div className="mx-auto max-w-6xl space-y-6 p-4">
        <h1 className="text-2xl font-bold">Revenue</h1>
        {status === "loading" && <LoadingSpinner />}
        {status === "error" && <p role="alert">The revenue report could not be loaded.</p>}
        {dashboard && (
          <>
            <p className="text-sm text-gray-700">
              Stripe {dashboard.mode === "live" ? "live" : "test"} mode. Data as of{" "}
              {dashboard.current.dataFreshnessUtc ? formatLocalDateTime(dashboard.current.dataFreshnessUtc) : "no Stripe events yet"}.
              Stripe is the source of truth; "Unknown" means the data is missing, not zero.
            </p>
            <div className="flex items-center gap-3">
              <Button onClick={backfill} disabled={isBackfilling}>
                {isBackfilling ? "Syncing from Stripe…" : "Sync history from Stripe"}
              </Button>
              <p aria-live="polite" className="text-sm">{message}</p>
            </div>
            <div className="grid gap-4 md:grid-cols-2">
              <ReportColumn title="This month to date" report={dashboard.current} />
              <ReportColumn title="Last month" report={dashboard.prior} />
            </div>
            <Card className="overflow-x-auto p-4">
              <table className="w-full text-sm">
                <caption className="mb-2 text-left text-lg font-semibold">Monthly trend</caption>
                <thead>
                  <tr>
                    <th scope="col" className="text-left">Month</th>
                    <th scope="col" className="text-right">MRR</th>
                    <th scope="col" className="text-right">Paid active</th>
                    <th scope="col" className="text-right">Trials</th>
                    <th scope="col" className="text-right">Cash collected</th>
                    <th scope="col" className="text-right">Refunds</th>
                  </tr>
                </thead>
                <tbody>
                  {dashboard.trend.map((report) => {
                    const money = primaryCurrency(report);
                    const currency = money?.currency ?? "USD";
                    return (
                      <tr key={report.periodStartUtc}>
                        <th scope="row" className="text-left font-normal">{monthLabel(report)}</th>
                        <td className="text-right">{formatMoney(report.contractedMrrMinor, currency)}</td>
                        <td className="text-right">{formatCount(report.paidActive)}</td>
                        <td className="text-right">{formatCount(report.trialsStarted)}</td>
                        <td className="text-right">{formatMoney(money?.cashCollectedMinor ?? null, currency)}</td>
                        <td className="text-right">{formatMoney(money?.refundsMinor ?? null, currency)}</td>
                      </tr>
                    );
                  })}
                </tbody>
              </table>
            </Card>
            {dashboard.current.plans && dashboard.current.plans.length > 0 && (
              <Card className="overflow-x-auto p-4">
                <table className="w-full text-sm">
                  <caption className="mb-2 text-left text-lg font-semibold">By plan, this month</caption>
                  <thead>
                    <tr>
                      <th scope="col" className="text-left">Plan</th>
                      <th scope="col" className="text-right">Paid active</th>
                      <th scope="col" className="text-right">MRR</th>
                      <th scope="col" className="text-right">Cash collected</th>
                      <th scope="col" className="text-right">AI cost</th>
                      <th scope="col" className="text-right">Refunds</th>
                      <th scope="col" className="text-right">Stripe fees</th>
                      <th scope="col" className="text-right">Contribution</th>
                    </tr>
                  </thead>
                  <tbody>
                    {dashboard.current.plans.map((plan) => (
                      <tr key={plan.plan}>
                        <th scope="row" className="text-left font-normal">{PLAN_LABELS[plan.plan] ?? plan.plan}</th>
                        <td className="text-right">{plan.paidActive}</td>
                        <td className="text-right">{formatMoney(plan.contractedMrrMinor)}</td>
                        <td className="text-right">{formatMoney(plan.cashCollectedMinorByCurrency.USD ?? null)}</td>
                        <td className="text-right">{formatMoney(plan.aiCostMinor)}</td>
                        <td className="text-right">{formatMoney(plan.usdRefundsMinor)}</td>
                        <td className="text-right">{formatMoney(plan.usdStripeFeesMinor)}</td>
                        <td className="text-right">{formatMoney(plan.usdContributionMinor)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </Card>
            )}
          </>
        )}
      </div>
    </MainLayout>
  );
};
