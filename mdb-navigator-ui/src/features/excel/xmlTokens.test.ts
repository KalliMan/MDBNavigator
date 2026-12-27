import { describe, expect, it } from 'vitest';
import { CANT_READ } from './excelFileError';
import { readXml, XmlTokenizer, type XmlToken } from './xmlTokens';

const open = (name: string, attributes: Record<string, string> = {}, selfClosing = false): XmlToken =>
  ({ kind: 'open', name, attributes, selfClosing });
const close = (name: string): XmlToken => ({ kind: 'close', name });
const text = (value: string): XmlToken => ({ kind: 'text', text: value });

function tokenize(...pieces: string[]): XmlToken[] {
  const tokens: XmlToken[] = [];
  const tokenizer = new XmlTokenizer(token => tokens.push(token));
  pieces.forEach(piece => tokenizer.push(piece));
  tokenizer.end();
  return tokens;
}

// The whole document at once, then cut in two at every place.
function expectTokens(document: string, expected: XmlToken[]) {
  expect(tokenize(document)).toEqual(expected);
  for (let cut = 0; cut <= document.length; cut++) {
    expect(tokenize(document.slice(0, cut), document.slice(cut)), `cut at ${cut}`).toEqual(expected);
  }
}

describe('XmlTokenizer', () => {
  it('reads tags, attributes and text, with local names for elements', () => {
    expectTokens('<x:row r="1" x:spans=\'1:2\'><c r = "A1" t="s"><v>0</v></c></x:row>', [
      open('row', { r: '1', 'x:spans': '1:2' }),
      open('c', { r: 'A1', t: 's' }),
      open('v'), text('0'), close('v'),
      close('c'),
      close('row'),
    ]);
    expectTokens('<sheet r:id="rId1"/>', [open('sheet', { 'r:id': 'rId1' }, true)]);
  });

  it('gives one token for a self-closing tag', () => {
    expectTokens('<a><b /><c x="/"/></a>', [open('a'), open('b', {}, true), open('c', { x: '/' }, true), close('a')]);
  });

  it('decodes the five entities and character numbers, in text and attributes', () => {
    expectTokens('<a t="&lt;&quot;&#65;">&amp;&gt;&apos;&#x1F642;&#1046;</a>', [
      open('a', { t: '<"A' }), text("&>'🙂Ж"), close('a'),
    ]);
  });

  it('keeps white space and doesn\'t trim', () => {
    expectTokens('<a>  </a>\n<b> x </b>', [open('a'), text('  '), close('a'), text('\n'), open('b'), text(' x '), close('b')]);
  });

  it('ends a tag at the first ">" outside a quoted value', () => {
    expectTokens('<a f="1>0" g=\'"x>"\'>y</a>', [open('a', { f: '1>0', g: '"x>"' }), text('y'), close('a')]);
  });

  it('skips the declaration and comments, and gives CDATA as it is', () => {
    expectTokens('<?xml version="1.0"?><!-- <b> --><a><![CDATA[<x>&amp;]]]></a><?pi ?>', [
      open('a'), text('<x>&amp;]'), close('a'),
    ]);
    expectTokens('<a><![CDATA[]]></a>', [open('a'), close('a')]);
  });

  it('turns the file\'s line ends into LF, but keeps a CR written as a number', () => {
    expectTokens('<a t="1\r\n2">x\r\ny\rz&#13;<![CDATA[\r\n]]></a>', [
      open('a', { t: '1\n2' }), text('x\ny\nz\r'), text('\n'), close('a'),
    ]);
  });

  it('refuses a DOCTYPE, unknown entities and unfinished text', () => {
    for (const document of [
      '<!DOCTYPE a [<!ENTITY x "y">]><a/>', '<!ELEMENT a>', '<a>&nbsp;</a>', '<a>x &amp y</a>', '<a t="&x;"/>', '<a>&#x110000;</a>',
      '<a><b', '<a b="1>', '<!-- never', '<![CDATA[never', '<?xml', '<', '<!', 'text &am',
    ]) {
      expect(() => tokenize(document), document).toThrow(CANT_READ);
    }
  });

  it('gives the text after the last tag at the end', () => {
    expectTokens('<a/>\n', [open('a', {}, true), text('\n')]);
  });
});

describe('readXml', () => {
  const bytesStream = (...chunks: number[][]) => new ReadableStream<Uint8Array>({
    start(controller) {
      chunks.forEach(chunk => controller.enqueue(new Uint8Array(chunk)));
      controller.close();
    },
  });

  async function read(stream: ReadableStream<Uint8Array>, signal?: AbortSignal): Promise<XmlToken[]> {
    const tokens: XmlToken[] = [];
    await readXml(stream, token => tokens.push(token), signal);
    return tokens;
  }

  it('decodes UTF-8 cut inside a character, and drops a byte order mark', async () => {
    const bytes = [0xef, 0xbb, 0xbf, ...new TextEncoder().encode('<a>Ж🙂</a>')];

    expect(await read(bytesStream(...bytes.map(b => [b])))).toEqual([open('a'), text('Ж🙂'), close('a')]);
  });

  it('refuses UTF-16', async () => {
    await expect(read(bytesStream([0xff, 0xfe, 0x3c, 0x00]))).rejects.toThrow(CANT_READ);
    await expect(read(bytesStream([0xfe], [0xff, 0x00, 0x3c]))).rejects.toThrow(CANT_READ);
  });

  it('stops with the reason of an abort, between chunks', async () => {
    const controller = new AbortController();
    const tokens: XmlToken[] = [];
    const reading = readXml(bytesStream([0x3c, 0x61, 0x3e], [0x3c, 0x62, 0x3e]), token => {
      tokens.push(token);
      controller.abort();
    }, controller.signal);

    await expect(reading).rejects.toHaveProperty('name', 'AbortError');
    expect(tokens).toEqual([open('a')]);
  });
});
