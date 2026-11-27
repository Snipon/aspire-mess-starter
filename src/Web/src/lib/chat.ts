// Browser-side helpers of the site assistant (ChatWidget.astro): the event stream of /api/chat and the small Markdown
// subset its answers use. Pure functions, so they are tested with node --test (chat.test.mjs).

/** A message of the conversation, as the API takes it (`ChatTurn`). */
export type Turn = { role: 'user' | 'assistant'; content: string };

export type ServerEvent = { event: string; data: string };

/** Splits the complete server-sent events off the front of `buffer`; `rest` is the incomplete tail to keep. */
export function takeEvents(buffer: string): { events: ServerEvent[]; rest: string } {
  const blocks = buffer.replace(/\r\n/g, '\n').split('\n\n');
  const rest = blocks.pop() ?? '';
  const events: ServerEvent[] = [];
  for (const block of blocks) {
    let event = 'message';
    const data: string[] = [];
    for (const line of block.split('\n')) {
      if (line === '' || line.startsWith(':')) continue; // comments keep connections alive
      const colon = line.indexOf(':');
      const field = colon < 0 ? line : line.slice(0, colon);
      const value = colon < 0 ? '' : line.slice(colon + 1).replace(/^ /, '');
      if (field === 'event') event = value;
      else if (field === 'data') data.push(value);
    }
    if (data.length > 0) events.push({ event, data: data.join('\n') });
  }
  return { events, rest };
}

export type Inline =
  | { kind: 'text'; text: string }
  | { kind: 'code'; text: string }
  | { kind: 'strong'; content: Inline[] }
  | { kind: 'em'; content: Inline[] }
  | { kind: 'link'; text: string; href: string };
export type Block = { kind: 'p'; content: Inline[] } | { kind: 'ul' | 'ol'; items: Inline[][] };

/** A same-site path (`/shop/x?y#z`), or undefined for anything that could leave the site. */
export function sitePath(href: string): string | undefined {
  if (!href.startsWith('/') || href.startsWith('//') || href.includes('\\')) return undefined;
  const url = new URL(href, 'http://site.invalid');
  // Dot segments ("/.//evil.test") can normalise into a protocol-relative path.
  if (url.origin !== 'http://site.invalid' || url.pathname.startsWith('//')) return undefined;
  return url.pathname + url.search + url.hash;
}

const LIST_ITEM = /^\s*(?:([-*+])|\d+[.)])\s+(.*)$/;
// **strong**, `code`, [text](href), *em*.
const INLINE = /\*\*(.+?)\*\*|`([^`]+)`|\[([^\]]+)\]\(([^)\s]+)\)|\*([^*\s][^*]*?)\*/g;

/**
 * Parses the Markdown subset of the assistant's answers: paragraphs (line breaks kept), bullet and numbered lists,
 * strong, emphasis, code and links. Anything else stays text, headings lose their #, and links that do not point at a
 * site path keep only their text. The result is rendered with textContent and href only, so it cannot inject markup.
 */
export function parseMarkdown(markdown: string): Block[] {
  const blocks: Block[] = [];
  let paragraph: string[] = [];
  const flush = () => {
    if (paragraph.length > 0) blocks.push({ kind: 'p', content: parseInline(paragraph.join('\n')) });
    paragraph = [];
  };

  for (const raw of markdown.replace(/\r\n/g, '\n').split('\n')) {
    const line = raw.replace(/^\s*#{1,6}\s+/, '').trimEnd();
    const item = LIST_ITEM.exec(line);
    if (item) {
      flush();
      const kind = item[1] ? 'ul' : 'ol';
      const last = blocks.at(-1);
      const content = parseInline(item[2]);
      if (last?.kind === kind) last.items.push(content);
      else blocks.push({ kind, items: [content] });
    } else if (line.trim() === '') {
      flush();
    } else {
      paragraph.push(line.trim());
    }
  }
  flush();
  return blocks;
}

export function parseInline(text: string): Inline[] {
  const parts: Inline[] = [];
  const addText = (value: string) => {
    const last = parts.at(-1);
    if (last?.kind === 'text') last.text += value;
    else if (value) parts.push({ kind: 'text', text: value });
  };
  let index = 0;
  for (const m of text.matchAll(INLINE)) {
    addText(text.slice(index, m.index));
    if (m[1] !== undefined) parts.push({ kind: 'strong', content: parseInline(m[1]) }); // "**[Title](/path)**" is common
    else if (m[2] !== undefined) parts.push({ kind: 'code', text: m[2] });
    else if (m[3] !== undefined) {
      const href = sitePath(m[4]);
      if (href) parts.push({ kind: 'link', text: m[3], href });
      else addText(m[3]);
    } else parts.push({ kind: 'em', content: parseInline(m[5]) });
    index = m.index + m[0].length;
  }
  addText(text.slice(index));
  return parts;
}

/** A page or product the answer may name (the API's `sources` event). */
export type SourceLink = { title: string; path: string };

// Existing links and inline code are left alone; only the text between them gets links.
const LINKED = /\[[^\]]+\]\([^)\s]+\)|`[^`]+`/g;

/**
 * Links the source titles the model named without a link ("The Juniper Studio 300 costs…"), longest title first so
 * "Acme Pro 14 Max" wins over "Acme Pro 14". Whole words only, exact case; titles with brackets are skipped, since they
 * cannot be link text. Paths go through `sitePath` again when the result is parsed.
 */
export function linkSources(markdown: string, sources: SourceLink[]): string {
  const byTitle = new Map(
    sources.filter((s) => s.title.trim() && !/[[\]]/.test(s.title) && sitePath(s.path)).map((s) => [s.title.trim(), s.path]),
  );
  if (byTitle.size === 0) return markdown;
  const escape = (title: string) => title.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
  const titles = new RegExp(
    `(?<![\\p{L}\\p{N}])(?:${[...byTitle.keys()].sort((a, b) => b.length - a.length).map(escape).join('|')})(?![\\p{L}\\p{N}])`,
    'gu',
  );
  const link = (text: string) => text.replace(titles, (title) => `[${title}](${byTitle.get(title)})`);

  let result = '';
  let index = 0;
  for (const m of markdown.matchAll(LINKED)) {
    result += link(markdown.slice(index, m.index)) + m[0];
    index = m.index + m[0].length;
  }
  return result + link(markdown.slice(index));
}

/** The text of parsed Markdown, for screen reader announcements. */
export function plainText(blocks: Block[]): string {
  const inline = (parts: Inline[]): string => parts.map((p) => ('content' in p ? inline(p.content) : p.text)).join('');
  return blocks.map((b) => (b.kind === 'p' ? inline(b.content) : b.items.map(inline).join('\n'))).join('\n');
}
