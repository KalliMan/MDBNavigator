// A small reader for SQL Server's showplan XML, instead of the browser's DOMParser: it runs in Node too, where the unit
// tests do; it has no limit on nesting (an expression of 700 terms is more than 1,400 levels deep); and it knows nothing
// but elements and attributes. A DOCTYPE with entities of its own can't do any harm: it is refused like anything else.

export interface XmlElement {
  name: string;
  attributes: Record<string, string>;
  children: XmlElement[];
}

// One tag at the place the reader is. Groups: "/" of a closing tag, the name, the attributes, "/" of an empty element.
const TAG = /<(\/?)([A-Za-z_][\w.:-]*)((?:\s+[\w.:-]+\s*=\s*(?:"[^"<]*"|'[^'<]*'))*)\s*(\/?)>/y;
const ATTRIBUTE = /([\w.:-]+)\s*=\s*(?:"([^"]*)"|'([^']*)')/g;
const ENTITY = /&(?:#x([0-9a-f]+)|#([0-9]+)|(lt|gt|amp|quot|apos));/gi;
const ENTITIES: Record<string, string> = { lt: '<', gt: '>', amp: '&', quot: '"', apos: "'" };

// The indentation stops growing here, so a very deep plan doesn't become megabytes of blanks.
const MAX_INDENT = 40;

function decode(value: string): string {
  return value.replace(ENTITY, (whole: string, hex?: string, decimal?: string, name?: string) => {
    if (name) {
      return ENTITIES[name.toLowerCase()];
    }
    const code = hex ? parseInt(hex, 16) : parseInt(decimal ?? '', 10);
    return code <= 0x10ffff ? String.fromCodePoint(code) : whole;
  });
}

// indented: the same document with one tag on each line. Throws an Error whose message says what is wrong.
export function readXml(text: string): { root: XmlElement; indented: string } {
  const open: XmlElement[] = [];
  const lines: string[] = [];
  let root: XmlElement | null = null;
  let position = 0;

  while ((position = text.indexOf('<', position)) !== -1) {
    TAG.lastIndex = position;
    const match = TAG.exec(text);
    if (!match) {
      throw new Error('unexpected format.');
    }
    const [tag, closing, name, attributes, empty] = match;
    position = TAG.lastIndex;

    if (closing) {
      if (open.pop()?.name !== name) {
        throw new Error(`unexpected </${name}>.`);
      }
      lines.push('  '.repeat(Math.min(open.length, MAX_INDENT)) + tag);
      continue;
    }

    const element: XmlElement = { name, attributes: {}, children: [] };
    for (const [, key, double, single] of attributes.matchAll(ATTRIBUTE)) {
      element.attributes[key] = decode(double ?? single);
    }
    if (open.length > 0) {
      open[open.length - 1].children.push(element);
    } else if (root === null) {
      root = element;
    } else {
      throw new Error('unexpected format.');
    }
    lines.push('  '.repeat(Math.min(open.length, MAX_INDENT)) + tag);
    if (!empty) {
      open.push(element);
    }
  }

  if (root === null) {
    throw new Error('unexpected format.');
  }
  if (open.length > 0) {
    throw new Error('it is cut off.');
  }
  return { root, indented: lines.join('\n') };
}
