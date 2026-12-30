// A file the client holds (a package from an export's result, a person's exported data) saved to the browser's downloads.

/** Saves a file to the browser's downloads. A browser without object addresses (a test's) saves nothing. */
export function saveFile(fileName: string, blob: Blob): void {
  if (typeof URL.createObjectURL !== 'function') return;
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = fileName;
  a.click();
  setTimeout(() => URL.revokeObjectURL(url), 0);
}

/** A name safe as a file's: what is no letter, digit, dot, hyphen or underscore becomes a hyphen. */
export function fileNamePart(text: string): string {
  return text.replace(/[^A-Za-z0-9._-]+/g, '-').replace(/^-+|-+$/g, '') || 'file';
}
