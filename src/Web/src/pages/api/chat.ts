import type { APIRoute } from 'astro';
import { apiBaseUrl, type ChatRequest, type ChatTurn } from '../../lib/api/client';
import { log } from '../../lib/log';
import { chatEnabled } from '../../lib/site';

const NO_STORE = { 'Cache-Control': 'no-store' };
/** The API's limits are 20 messages of 2000 characters; this only stops oversized bodies before parsing them. */
const MAX_BODY_LENGTH = 64_000;
/** A CPU-bound model can take a while; the visitor leaving (request.signal) ends the answer earlier. */
const ANSWER_TIMEOUT_MS = 180_000;
/** Questions per visitor (client address) and window. The API limits concurrent answers for all visitors. */
const VISITOR_LIMIT = 10;
const VISITOR_WINDOW_MS = 60_000;

const recent = new Map<string, number[]>();

/** Counts a question against the visitor's window; false when they are over the limit. */
function allow(visitor: string, now = Date.now()): boolean {
  if (recent.size > 10_000) recent.clear(); // bounded memory; a reset only forgets recent questions
  const times = (recent.get(visitor) ?? []).filter((t) => now - t < VISITOR_WINDOW_MS);
  if (times.length >= VISITOR_LIMIT) return false;
  times.push(now);
  recent.set(visitor, times);
  return true;
}

/** Only `role` and `content` of each message are passed on; the API validates the rest. */
function toRequest(body: unknown): ChatRequest | undefined {
  const messages = (body as { messages?: unknown } | null)?.messages;
  if (!Array.isArray(messages)) return undefined;
  return {
    messages: messages.map((m: Partial<ChatTurn> | null) => ({ role: m?.role as ChatTurn['role'], content: String(m?.content ?? '') })),
  };
}

const problem = (status: number, title: string, headers: Record<string, string> = {}) =>
  Response.json({ status, title }, { status, headers: { ...NO_STORE, ...headers } });

/**
 * The site assistant (ChatWidget.astro): proxies the conversation to the API and streams its server-sent events
 * through unchanged. The browser never calls the API itself; answers are per visitor, so never cached.
 */
export const POST: APIRoute = async ({ request, clientAddress }) => {
  if (!chatEnabled()) return problem(404, 'Not found');
  if (!request.headers.get('Content-Type')?.startsWith('application/json')) return problem(415, 'Unsupported media type');
  if (!allow(clientAddress)) return problem(429, 'Too many requests', { 'Retry-After': String(VISITOR_WINDOW_MS / 1000) });

  const text = await request.text();
  if (text.length > MAX_BODY_LENGTH) return problem(413, 'Content too large');
  let body: ChatRequest | undefined;
  try {
    body = toRequest(JSON.parse(text));
  } catch {
    body = undefined;
  }
  if (!body) return problem(400, 'Bad request');

  let upstream: Response;
  try {
    upstream = await fetch(`${apiBaseUrl()}/api/chat`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', Accept: 'text/event-stream' },
      body: JSON.stringify(body),
      signal: AbortSignal.any([request.signal, AbortSignal.timeout(ANSWER_TIMEOUT_MS)]),
    });
  } catch (error) {
    log.warn('Chat API unreachable', error);
    return problem(502, 'Bad gateway');
  }

  const contentType = upstream.headers.get('Content-Type') ?? 'application/octet-stream';
  const retryAfter = upstream.headers.get('Retry-After');
  return new Response(upstream.body, {
    status: upstream.status,
    headers: { ...NO_STORE, 'Content-Type': contentType, ...(retryAfter ? { 'Retry-After': retryAfter } : {}) },
  });
};
