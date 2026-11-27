import createClient from 'openapi-fetch';
import type { components, paths } from './schema';
import { log } from '../log';

export type Page = components['schemas']['Page'];
export type Block = components['schemas']['Block'];
export type Article = components['schemas']['Article'];
export type ArticleSummary = components['schemas']['ArticleSummary'];
export type BlogPost = components['schemas']['BlogPost'];
export type BlogPostSummary = components['schemas']['BlogPostSummary'];
export type Product = components['schemas']['Product'];
export type ProductSummary = components['schemas']['ProductSummary'];
export type ProductSearchResult = components['schemas']['ProductSearchResult'];
export type Money = components['schemas']['Money'];
export type Cart = components['schemas']['Cart'];
export type CartItem = components['schemas']['CartItem'];
export type OrderReceipt = components['schemas']['OrderReceipt'];
export type Order = components['schemas']['Order'];
export type OrderPage = components['schemas']['OrderPage'];
export type Link = components['schemas']['Link'];
export type TagCount = components['schemas']['TagCount'];
export type Image = components['schemas']['Image'];
export type Sitemap = components['schemas']['Sitemap'];
export type Video = components['schemas']['Video'];
export type NavItem = components['schemas']['NavItem'];
export type SearchResult = components['schemas']['SearchResult'];
export type SearchHit = components['schemas']['SearchHit'];
export type FacetCount = components['schemas']['FacetCount'];
export type ProblemDetails = components['schemas']['ProblemDetails'];
export type StatusReport = components['schemas']['StatusReport'];
export type HealthState = components['schemas']['HealthState'];
export type ChatRequest = components['schemas']['ChatRequest'];
export type ChatTurn = components['schemas']['ChatTurn'];

/** Timeout for calls whose failure the page can survive (navigation, status). */
const API_TIMEOUT_MS = 3000;
/** Upper bound for every other call, so an API that accepts connections but never answers cannot hold pages open. */
const DEFAULT_TIMEOUT_MS = 10000;

let client: ReturnType<typeof createClient<paths>> | undefined;

/**
 * Typed client for the Content API. Server-side only: the base URL comes from the
 * API_URL environment variable (injected by Aspire / the container platform).
 */
export function api() {
  if (!client) {
    client = createClient<paths>({
      baseUrl: apiBaseUrl(),
      // Keeps a shorter per-call signal (navigation, status) and adds the default bound.
      fetch: (request) =>
        fetch(request, { signal: AbortSignal.any([request.signal, AbortSignal.timeout(DEFAULT_TIMEOUT_MS)]) }),
    });
  }
  return client;
}

/** The API's base URL (server-side only), also for calls the typed client cannot make, like streaming the chat. */
export function apiBaseUrl(): string {
  const baseUrl = process.env.API_URL;
  if (!baseUrl) throw new Error('API_URL environment variable is not set.');
  return baseUrl.replace(/\/+$/, '');
}

/** Navigation for the layout; a failing API must not take every page down with it. */
export async function getNavigation(): Promise<NavItem[]> {
  try {
    // Bounded so a hanging API cannot hold every page (including /status) open.
    const { data } = await api().GET('/api/navigation', { signal: AbortSignal.timeout(API_TIMEOUT_MS) });
    return data ?? [];
  } catch (error) {
    log.error('Failed to load navigation', error);
    return [];
  }
}

/** All tags with their article counts; used for optional filters, so failures degrade to an empty list. */
/** Throws rather than returning an empty sitemap, so a failing API never tells crawlers the site is empty. */
export async function getSitemap(): Promise<Sitemap> {
  const { data, response } = await api().GET('/api/sitemap');
  if (!data) throw new Error(`Failed to load the sitemap: ${response.status}`);
  return data;
}

export async function getTags(): Promise<TagCount[]> {
  try {
    const { data } = await api().GET('/api/tags');
    return data ?? [];
  } catch (error) {
    log.error('Failed to load tags', error);
    return [];
  }
}

/**
 * The API's dependency report plus the measured round trip. `report` is undefined when the API is unreachable,
 * times out (`httpStatus` undefined) or answers with anything but 200; the status page then shows the API as down.
 */
export async function getStatus(): Promise<{ report?: StatusReport; httpStatus?: number; latencyMs: number }> {
  const started = performance.now();
  try {
    const { data, response } = await api().GET('/api/status', { signal: AbortSignal.timeout(API_TIMEOUT_MS) });
    const latencyMs = Math.round(performance.now() - started);
    if (!data) log.warn('Status API returned no report', undefined, { 'http.response.status_code': response.status });
    return { report: data, httpStatus: response.status, latencyMs };
  } catch (error) {
    log.warn('Status API unreachable', error);
    return { latencyMs: Math.round(performance.now() - started) };
  }
}

/**
 * The draft of a page for the staff preview (/preview/[id]); undefined when there is none. PREVIEW_API_KEY stays on
 * the server. Any other failure throws: a 401 means the web and the API disagree on the key.
 */
export async function previewPage(id: string, culture: string | null): Promise<Page | undefined> {
  const key = process.env.PREVIEW_API_KEY;
  if (!key) throw new Error('PREVIEW_API_KEY environment variable is not set.');
  const { data, response } = await api().GET('/api/preview/content/{id}', {
    params: { path: { id }, query: { culture: culture ?? undefined }, header: { 'X-Preview-Key': key } },
  });
  if (response.status === 404 || response.status === 400) return undefined;
  if (!data) throw new Error(`Preview API returned ${response.status} for ${id}`);
  return data;
}
