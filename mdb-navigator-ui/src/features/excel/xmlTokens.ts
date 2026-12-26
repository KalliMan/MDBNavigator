import { CANT_READ, ExcelFileError } from './excelFileError';

// A streaming reader for the XML that Office writes. Not a general XML parser: no DTD, no custom entities, namespaces
// by prefix only. DOMParser would hold a whole sheet as a tree, which can take gigabytes.

export type XmlToken =
  | { kind: 'open'; name: string; attributes: Record<string, string>; selfClosing: boolean }
  | { kind: 'close'; name: string }
  | { kind: 'text'; text: string };

const COMMENT_START = '<!--';
const CDATA_START = '<![CDATA[';
const ENTITIES: Record<string, string> = { amp: '&', lt: '<', gt: '>', quot: '"', apos: "'" };

function cantRead(): ExcelFileError {
  return new ExcelFileError(CANT_READ);
}

function decodeEntity(body: string): string {
  if (Object.prototype.hasOwnProperty.call(ENTITIES, body)) {
    return ENTITIES[body];
  }
  const number = /^#(?:x([0-9a-fA-F]+)|([0-9]+))$/.exec(body);
  const code = number ? parseInt(number[1] ?? number[2], number[1] ? 16 : 10) : NaN;
  if (!(code <= 0x10ffff)) {
    throw cantRead();
  }
  return String.fromCodePoint(code);
}

// As every XML reader must: a CR LF or a lone CR in the file is a line end, which is LF. Excel writes the line breaks of
// a cell as CR LF; a CR that is part of a value is written as &#13; or _x000D_.
function normalizeLineEnds(text: string): string {
  return text.includes('\r') ? text.replace(/\r\n?/g, '\n') : text;
}

function decodeText(source: string): string {
  const text = normalizeLineEnds(source);
  if (!text.includes('&')) {
    return text;
  }
  return text.replace(/&([^;&]*)(;?)/g, (_match, body: string, semicolon: string) => {
    if (semicolon === '') {
      throw cantRead();
    }
    return decodeEntity(body);
  });
}

function localName(name: string): string {
  return name.slice(name.indexOf(':') + 1);
}

// Where the tag that starts at "from" ends: the first ">" outside a quoted value, or -1.
function tagEnd(text: string, from: number): number {
  let quote = '';
  for (let i = from + 1; i < text.length; i++) {
    const c = text[i];
    if (quote !== '') {
      if (c === quote) {
        quote = '';
      }
    } else if (c === '"' || c === "'") {
      quote = c;
    } else if (c === '>') {
      return i;
    }
  }
  return -1;
}

export class XmlTokenizer {
  private buffer = '';

  private readonly onToken: (token: XmlToken) => void;

  // Feed the document piece by piece (any cut is fine: inside a tag, an entity, a surrogate pair is the decoder's job).
  // Calls onToken for every complete token found so far.
  constructor(onToken: (token: XmlToken) => void) {
    this.onToken = onToken;
  }

  push(text: string): void {
    this.buffer += text;
    let at = 0;
    while (at < this.buffer.length) {
      const next = this.readToken(at);
      if (next === -1) {
        break;
      }
      at = next;
    }
    this.buffer = this.buffer.slice(at);
  }

  // The document is over. Throws ExcelFileError when a tag or an entity is unfinished.
  end(): void {
    if (this.buffer === '') {
      return;
    }
    if (this.buffer.startsWith('<')) {
      throw cantRead();
    }
    this.onToken({ kind: 'text', text: decodeText(this.buffer) });
    this.buffer = '';
  }

  // Reads the token at "at" and gives where the next one starts, or -1 when the buffer doesn't hold all of it yet.
  private readToken(at: number): number {
    const buffer = this.buffer;
    if (buffer[at] !== '<') {
      // Text is held until the next tag arrives, so an entity is never cut.
      const end = buffer.indexOf('<', at);
      if (end !== -1) {
        this.onToken({ kind: 'text', text: decodeText(buffer.slice(at, end)) });
      }
      return end;
    }
    if (at + 1 >= buffer.length) {
      return -1;
    }
    if (buffer[at + 1] === '?') {
      const end = buffer.indexOf('?>', at + 2);
      return end === -1 ? -1 : end + 2;
    }
    if (buffer[at + 1] === '!') {
      return this.readDeclaration(at);
    }
    const end = tagEnd(buffer, at);
    if (end === -1) {
      return -1;
    }
    this.readTag(buffer.slice(at + 1, end));
    return end + 1;
  }

  // A comment or CDATA. Anything else that starts with "<!" (a DOCTYPE) is refused.
  private readDeclaration(at: number): number {
    const start = this.buffer.slice(at, at + CDATA_START.length);
    if (start.startsWith(COMMENT_START)) {
      const end = this.buffer.indexOf('-->', at + COMMENT_START.length);
      return end === -1 ? -1 : end + 3;
    }
    if (start === CDATA_START) {
      const end = this.buffer.indexOf(']]>', at + CDATA_START.length);
      if (end === -1) {
        return -1;
      }
      if (end > at + CDATA_START.length) {
        this.onToken({ kind: 'text', text: normalizeLineEnds(this.buffer.slice(at + CDATA_START.length, end)) });
      }
      return end + 3;
    }
    if (COMMENT_START.startsWith(start) || CDATA_START.startsWith(start)) {
      return -1;
    }
    throw cantRead();
  }

  private readTag(tag: string): void {
    if (tag.startsWith('/')) {
      this.onToken({ kind: 'close', name: localName(tag.slice(1).trim()) });
      return;
    }
    const selfClosing = tag.endsWith('/');
    const body = selfClosing ? tag.slice(0, -1) : tag;
    const name = /^[^\s/]+/.exec(body)?.[0];
    if (name === undefined) {
      throw cantRead();
    }
    // Without a prototype: an attribute's name is the file's to choose.
    const attributes = Object.create(null) as Record<string, string>;
    const pattern = /([^\s=]+)\s*=\s*(?:"([^"]*)"|'([^']*)')/g;
    const rest = body.slice(name.length);
    for (let match = pattern.exec(rest); match !== null; match = pattern.exec(rest)) {
      attributes[match[1]] = decodeText(match[2] ?? match[3]);
    }
    this.onToken({ kind: 'open', name: localName(name), attributes, selfClosing });
  }
}

// The whole stream through a tokenizer, decoded as UTF-8 (TextDecoder with stream: true, fatal: false).
export async function readXml(stream: ReadableStream<Uint8Array>, onToken: (token: XmlToken) => void, signal?: AbortSignal): Promise<void> {
  const reader = stream.getReader();
  const decoder = new TextDecoder();
  const tokenizer = new XmlTokenizer(onToken);
  // UTF-16 can't be recognised after decoding it as UTF-8, so its byte order mark is looked for in the first two bytes.
  const head: number[] = [];
  try {
    for (;;) {
      signal?.throwIfAborted();
      const { done, value } = await reader.read();
      signal?.throwIfAborted();
      if (done) {
        break;
      }
      for (let i = 0; head.length < 2 && i < value.length; i++) {
        head.push(value[i]);
        if (head.length === 2 && ((head[0] === 0xff && head[1] === 0xfe) || (head[0] === 0xfe && head[1] === 0xff))) {
          throw cantRead();
        }
      }
      tokenizer.push(decoder.decode(value, { stream: true }));
    }
    tokenizer.push(decoder.decode());
    tokenizer.end();
  } catch (e) {
    void reader.cancel().catch(() => {});
    throw e;
  }
}
