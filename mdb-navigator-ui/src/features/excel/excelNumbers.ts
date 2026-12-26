// The text of a number cell as a database reads it best: the shortest decimal text of the double, without an exponent.
// "1.1000000000000001" → "1.1", "1E-7" → "0.0000001", "1.2345678901234567E+19" → "12345678901234567000".
// Text that isn't a finite number is returned as it is.
// Why: Excel stores 1.1 as 1.1000000000000001, and SQL Server's decimal doesn't take an exponent.
export function numberText(raw: string): string {
  const value = Number(raw);
  if (raw.trim() === '' || !Number.isFinite(value)) {
    return raw;
  }
  const text = String(value);
  const exponential = /^(-?)(\d+)(?:\.(\d+))?e([+-]\d+)$/.exec(text);
  if (!exponential) {
    return text;
  }
  // The point is moved by hand: toFixed would round.
  const [, sign, whole, fraction = '', exponent] = exponential;
  const digits = whole + fraction;
  const point = whole.length + Number(exponent);
  if (point <= 0) {
    return `${sign}0.${'0'.repeat(-point)}${digits}`;
  }
  return point >= digits.length
    ? sign + digits + '0'.repeat(point - digits.length)
    : `${sign}${digits.slice(0, point)}.${digits.slice(point)}`;
}
