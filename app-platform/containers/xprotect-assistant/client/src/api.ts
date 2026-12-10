// Calls to the backend-for-frontend served next to this microfrontend (../../app/src/main.py).
// No credentials here: inside Smart Client the shell adds the operator's session token to each request.

declare const __webpack_public_path__: string;

// With publicPath 'auto' this is the folder remote-entry.js came from, e.g. /mfe/xpa/assistant/
const apiBase = `${__webpack_public_path__}api`;

export type ReportResult = {
  report: string | null;
  answer?: string;
  title?: string;
  summary?: string;
  columns?: string[];
  rows?: string[][];
  chart?: { title: string; unit: string; items: { label: string; value: number }[] } | null;
};

export type ReportInfo = { id: string; label: string };

async function call<T>(method: string, path: string, body?: unknown): Promise<T> {
  const response = await fetch(`${apiBase}${path}`, {
    method,
    headers: body === undefined ? undefined : { 'Content-Type': 'application/json' },
    body: body === undefined ? undefined : JSON.stringify(body),
  });
  const text = await response.text();
  let data: unknown = null;
  try {
    data = text ? JSON.parse(text) : null;
  } catch {
    data = text;
  }
  if (!response.ok) {
    const detail = (data as { detail?: string } | null)?.detail;
    throw new Error(detail || `The assistant answered ${response.status}`);
  }
  return data as T;
}

export const listReports = () => call<ReportInfo[]>('GET', '/reports');
export const runReport = (id: string) => call<ReportResult>('POST', `/reports/${encodeURIComponent(id)}`);
export const ask = (text: string) => call<ReportResult>('POST', '/ask', { text });
