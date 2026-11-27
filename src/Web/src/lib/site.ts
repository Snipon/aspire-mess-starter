/** Public origin for redirect URIs (SITE_URL), falling back to the request's. */
export const siteUrl = (url: URL) => (process.env.SITE_URL || url.origin).replace(/\/+$/, '');

/** Options for the web's own cookies: httpOnly, and Secure whenever the public site is served over https. */
export const cookieOptions = (url: URL, path: string, maxAge: number) => ({
  path,
  maxAge,
  httpOnly: true,
  sameSite: 'lax' as const,
  secure: siteUrl(url).startsWith('https:'),
});

/**
 * Whether the site assistant is on: the AppHost sets CHAT_ENABLED when it runs a chat model for the API. Elsewhere
 * (Azure has no model) the widget is not rendered and /api/chat answers 404. The same for every visitor.
 */
export const chatEnabled = () => process.env.CHAT_ENABLED === 'true';
