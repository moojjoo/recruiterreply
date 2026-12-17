import { useEffect, useState } from "react";

const sha = import.meta.env.VITE_BUILD_SHA;
const run = import.meta.env.VITE_BUILD_RUN;

const validBuild = /^[a-f0-9]{40}$/.test(sha) && /^\d+$/.test(run);
const unavailable = "Version unavailable";

interface PublishedBuild {
  sha: string;
  run: string;
  version: string;
  digest: string;
}

async function buildLabel(signal: AbortSignal): Promise<string> {
  if (!["recruiterreply.com", "www.recruiterreply.com"].includes(window.location.hostname)) {
    return validBuild ? `Dev build ${sha.slice(0, 8)}` : "Local build";
  }
  const api = window.__APP_CONFIG__?.API_BASE_URL;
  if (!api || api.startsWith("__RUNTIME_") || !validBuild) return unavailable;
  const options = { cache: "no-store", credentials: "omit", signal } as const;
  const [manifest, catalog] = await Promise.all([
    fetch("/frontend-build-manifest.json", options),
    fetch(`${api}/public-releases`, options),
  ]);
  if (!manifest.ok || !catalog.ok) return unavailable;
  const build = await manifest.json();
  if (build.repository !== "moojjoo/recruiterreply" || build.source_sha !== sha ||
      !/^sha256:[a-f0-9]{64}$/.test(build.frontend_digest)) return unavailable;
  const releases: PublishedBuild[] = await catalog.json();
  const matches = releases.filter(item => item.sha === sha);
  if (!matches.length) return "Production · Unreleased";
  const [release] = matches;
  if (matches.length !== 1 || release.run !== run || release.digest !== build.frontend_digest ||
      !/^v(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$/.test(release.version)) return unavailable;
  return `Version ${release.version}`;
}

export function BuildVersion() {
  const [label, setLabel] = useState("Checking version…");

  useEffect(() => {
    const controller = new AbortController();
    const timeout = window.setTimeout(() => controller.abort(), 6000);
    let active = true;
    buildLabel(controller.signal).catch(() => unavailable).then(value => {
      if (active) setLabel(value);
      window.clearTimeout(timeout);
    });
    return () => {
      active = false;
      window.clearTimeout(timeout);
      controller.abort();
    };
  }, []);

  return <p className="mt-2 break-words" data-testid="build-version">{label}</p>;
}
