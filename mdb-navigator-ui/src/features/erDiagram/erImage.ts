// The diagram saved as a picture. The SVG on screen is copied, so there is only one piece of code that draws a diagram.

export type DiagramImageFormat = 'png' | 'svg';

// Room around the drawing.
export const IMAGE_MARGIN = 20;

const MAX_PNG_SCALE = 2;
const MAX_PNG_SIDE = 16_000;
const MAX_PNG_PIXELS = 40_000_000;

const SVG_NS = 'http://www.w3.org/2000/svg';

// The elements that put paint on the picture, and what of their style a file on its own has to carry: the app's classes
// and stylesheet don't come with it.
const PAINTED = 'rect, path, line, text, tspan';
const STYLE_PROPERTIES = [
  'fill', 'stroke', 'stroke-width', 'stroke-dasharray', 'font-family', 'font-size', 'font-weight', 'font-style', 'text-anchor',
];

// Pixels per unit of the drawing: at most 2, 16,000 pixels a side and 40 million in all. Beyond that browsers give an
// empty picture.
export function pngScale(width: number, height: number): number {
  return Math.min(
    MAX_PNG_SCALE, MAX_PNG_SIDE / width, MAX_PNG_SIDE / height, Math.sqrt(MAX_PNG_PIXELS / (width * height)));
}

// The drawing as an SVG document of its own, with its size. The SVG must be on screen: both the computed styles and the
// drawing's size come from there.
export function diagramSvg(svg: SVGSVGElement): { text: string; width: number; height: number } {
  const copy = svg.cloneNode(true) as SVGSVGElement;

  // The copy has no styles of its own yet (it isn't in the page), so they are read from the original, element by element.
  const originals = svg.querySelectorAll('*');
  const copies = copy.querySelectorAll('*');
  originals.forEach((original, index) => {
    if (!original.matches(PAINTED)) {
      return;
    }
    const style = getComputedStyle(original);
    STYLE_PROPERTIES.forEach(property => copies[index].setAttribute(property, style.getPropertyValue(property)));
  });

  // The group with the pan and zoom. Its box is in its own coordinates, so without them; it also holds the lines, which
  // can go outside the tables.
  const bounds = svg.querySelector('g')!.getBBox();
  const x = bounds.x - IMAGE_MARGIN;
  const y = bounds.y - IMAGE_MARGIN;
  const width = Math.ceil(bounds.width + 2 * IMAGE_MARGIN);
  const height = Math.ceil(bounds.height + 2 * IMAGE_MARGIN);

  copy.querySelector('g')!.removeAttribute('transform');
  // The wide transparent lines that make relations easy to hover: other programs draw a transparent color as a thick
  // black line.
  copy.querySelectorAll('[data-er-hit]').forEach(element => element.remove());
  [copy, ...Array.from(copy.querySelectorAll('*'))].forEach(element => {
    element.removeAttribute('class');
    element.removeAttribute('style');
    element.getAttributeNames()
      .filter(name => name.startsWith('data-er-'))
      .forEach(name => element.removeAttribute(name));
  });

  copy.setAttributeNS('http://www.w3.org/2000/xmlns/', 'xmlns', SVG_NS);
  copy.setAttribute('width', String(width));
  copy.setAttribute('height', String(height));
  copy.setAttribute('viewBox', `${x} ${y} ${width} ${height}`);

  // The canvas's color behind everything, as on screen: a file has no page under it.
  const background = document.createElementNS(SVG_NS, 'rect');
  background.setAttribute('x', String(x));
  background.setAttribute('y', String(y));
  background.setAttribute('width', String(width));
  background.setAttribute('height', String(height));
  background.setAttribute('fill', getComputedStyle(svg).getPropertyValue('--canvas').trim());
  copy.insertBefore(background, copy.firstChild);

  // The serializer escapes every name and title, so a table called <b>& stays text.
  return { text: new XMLSerializer().serializeToString(copy), width, height };
}

// The SVG document drawn into a PNG, and the pixels per unit it got.
export async function svgToPng(text: string, width: number, height: number): Promise<{ blob: Blob; scale: number }> {
  const image = new Image();
  await new Promise<void>((resolve, reject) => {
    image.onload = () => resolve();
    image.onerror = () => reject(new Error("The drawing couldn't be loaded as a picture."));
    // A data: address, not a blob: one: the app's img-src allows 'self' and data: only.
    image.src = `data:image/svg+xml;charset=utf-8,${encodeURIComponent(text)}`;
  });

  const scale = pngScale(width, height);
  const canvas = document.createElement('canvas');
  canvas.width = Math.floor(width * scale);
  canvas.height = Math.floor(height * scale);
  const context = canvas.getContext('2d');
  if (!context) {
    throw new Error('The browser gave no canvas to draw on.');
  }
  context.drawImage(image, 0, 0, canvas.width, canvas.height);

  const blob = await new Promise<Blob | null>(resolve => canvas.toBlob(resolve, 'image/png'));
  if (!blob) {
    throw new Error("The browser couldn't write the PNG.");
  }
  return { blob, scale };
}
