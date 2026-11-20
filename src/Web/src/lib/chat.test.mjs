// node --test (npm test): Node strips the TypeScript types of the imported module.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { parseMarkdown, plainText, sitePath, takeEvents } from './chat.ts';

test('complete events are taken, the incomplete tail is kept', () => {
  const { events, rest } = takeEvents('data: {"text":"Hel"}\n\nevent: error\ndata: {"text":"x"}\n\ndata: {"te');
  assert.deepEqual(events, [
    { event: 'message', data: '{"text":"Hel"}' },
    { event: 'error', data: '{"text":"x"}' },
  ]);
  assert.equal(rest, 'data: {"te');
});

test('multi-line data is joined and comments are skipped', () => {
  const { events } = takeEvents(': keep-alive\n\ndata: a\ndata: b\n\n');
  assert.deepEqual(events, [{ event: 'message', data: 'a\nb' }]);
});

test('only site paths survive as links', () => {
  assert.equal(sitePath('/shop/x?y=1#z'), '/shop/x?y=1#z');
  for (const href of ['https://evil.test', '//evil.test', '/\\evil.test', '/.//evil.test', 'javascript:alert(1)', 'shop']) {
    assert.equal(sitePath(href), undefined, href);
  }
});

test('paragraphs, lists and inline marks are parsed', () => {
  const blocks = parseMarkdown('## Picks\nTry **these**:\nline two\n\n- [Studio](/shop/studio) for `$149`\n- *quiet* one\n1. first');
  assert.deepEqual(blocks, [
    {
      kind: 'p',
      content: [
        { kind: 'text', text: 'Picks\nTry ' },
        { kind: 'strong', content: [{ kind: 'text', text: 'these' }] },
        { kind: 'text', text: ':\nline two' },
      ],
    },
    {
      kind: 'ul',
      items: [
        [
          { kind: 'link', text: 'Studio', href: '/shop/studio' },
          { kind: 'text', text: ' for ' },
          { kind: 'code', text: '$149' },
        ],
        [
          { kind: 'em', content: [{ kind: 'text', text: 'quiet' }] },
          { kind: 'text', text: ' one' },
        ],
      ],
    },
    { kind: 'ol', items: [[{ kind: 'text', text: 'first' }]] },
  ]);
});

test('off-site links and HTML stay plain text', () => {
  const blocks = parseMarkdown('[click](https://evil.test) <img src=x onerror=alert(1)>');
  assert.deepEqual(blocks, [{ kind: 'p', content: [{ kind: 'text', text: 'click <img src=x onerror=alert(1)>' }] }]);
});

test('links inside strong text stay links', () => {
  assert.deepEqual(parseMarkdown('**[Studio](/shop/studio)**'), [
    { kind: 'p', content: [{ kind: 'strong', content: [{ kind: 'link', text: 'Studio', href: '/shop/studio' }] }] },
  ]);
});

test('plain text drops the marks', () => {
  assert.equal(plainText(parseMarkdown('See **[Studio](/shop/studio)**\n\n- a\n- b')), 'See Studio\na\nb');
});
