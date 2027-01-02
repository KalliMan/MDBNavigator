const pad = (n: number) => n.toString().padStart(2, '0');

// Anything but letters, digits, _ and - becomes _, so the name is safe on every file system.
const safe = (text: string) => text.replace(/[^A-Za-z0-9_-]+/g, '_');

// The name of a file the app writes: {database}_{what}_{yyyyMMdd}_{HHmmss}.{extension}, in local time. "what" says which
// of the database's things it is ("result2", "diagram"); a schema's name can be in it, so it is cleaned the same way.
export function exportName(databaseName: string, what: string, at: Date, extension: string): string {
  const date = `${at.getFullYear()}${pad(at.getMonth() + 1)}${pad(at.getDate())}`;
  const time = `${pad(at.getHours())}${pad(at.getMinutes())}${pad(at.getSeconds())}`;
  return `${safe(databaseName) || 'query'}_${safe(what)}_${date}_${time}.${extension}`;
}
