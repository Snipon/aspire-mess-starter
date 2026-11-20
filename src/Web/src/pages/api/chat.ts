import type { APIRoute } from 'astro';
import { apiBaseUrl, type ChatRequest, type ChatTurn } from '../../lib/api/client';
import { randomUUID } from 'node:crypto';
import type { AstroCookies } from 'astro';
import { log } from '../../lib/log';
import { seal, unseal } from '../../lib/sealed-cookie';
import { chatEnabled, cookieOptions } from '../../lib/site';

const NO_STORE = { 'Cache-Control': 'no-store' };
/** The API's limits are 20 messages of 2000 characters; larger bodies are refused before they are read in full. */
const MAX_BODY_BYTES = 64_000;
/** A CPU-bound model can take a while; the visitor leaving (request.signal) ends the answer earlier. */
const ANSWER_TIMEOUT_MS = 180_000;
/** Questions per visitor and window. The API limits concurrent answers for all visitors. */
const VISITOR_LIMIT = 10;
const VISITOR_WINDOW_MS = 60_000;
/**
 * Identifies the visitor for the limit. Under the AppHost the web is reached through Aspire's TCP proxy, so the client
 * address is the proxy's for everyone; a sealed (unforgeable) random id tells browsers apart. Requests without it
 * count against their address, which is how an id is obtained, so ids cannot be minted faster than that limit.
 */
const VISITOR_COOKIE = 'chat_visitor';
const VISITOR_COOKIE_MAX_AGE = 60 * 60 * 24;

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

/** The visitor's sealed id, if their browser has one. */
function visitorId(cookies: AstroCookies): string | undefined {
  try {
    return unseal<string>(VISITOR_COOKIE, cookies.get(VISITOR_COOKIE)?.value);
  } catch {
    return undefined;
  }
}

/** Gives the browser an id, after a question its address was allowed to ask. */
function issueVisitorId(cookies: AstroCookies, url: URL) {
  try {
    cookies.set(VISITOR_COOKIE, seal(VISITOR_COOKIE, randomUUID()), cookieOptions(url, '/api/chat', VISITOR_COOKIE_MAX_AGE));
  } catch (error) {
    log.warn('Chat visitor id unavailable; limiting by address', error); // no SESSION_SECRET
  }
}

/** The body as text, or undefined once it is larger than MAX_BODY_BYTES (stops reading there). */
async function readBody(request: Request): Promise<string | undefined> {
  if (Number(request.headers.get('Content-Length') ?? 0) > MAX_BODY_BYTES) return undefined;
  if (!request.body) return '';
  const reader = request.body.getReader();
  const chunks: Uint8Array[] = [];
  let size = 0;
  for (;;) {
    const { done, value } = await reader.read();
    if (done) break;
    size += value.byteLength;
    if (size > MAX_BODY_BYTES) {
      await reader.cancel();
      return undefined;
    }
    chunks.push(value);
  }
  return Buffer.concat(chunks).toString('utf8');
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
export const POST: APIRoute = async ({ request, cookies, url, clientAddress }) => {
  if (!chatEnabled()) return problem(404, 'Not found');
  if (!request.headers.get('Content-Type')?.startsWith('application/json')) return problem(415, 'Unsupported media type');
  const visitor = visitorId(cookies);
  if (!allow(visitor ? `id:${visitor}` : `ip:${clientAddress}`)) {
    return problem(429, 'Too many requests', { 'Retry-After': String(VISITOR_WINDOW_MS / 1000) });
  }
  if (!visitor) issueVisitorId(cookies, url);

  const text = await readBody(request);
  if (text === undefined) return problem(413, 'Content too large');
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
