// A file fetched through the client (with its headers and its problems) saved to the browser's downloads: an audit export, a set's cases.

/** The name a response's Content-Disposition gives its file, or the fallback. */
export function fileNameOf(response: Response | undefined, fallback: string): string {
  const disposition = response?.headers.get('Content-Disposition') ?? '';
  const encoded = /filename\*=UTF-8''([^;]+)/i.exec(disposition);
  if (encoded) {
    try {
      return decodeURIComponent(encoded[1]!.trim());
    } catch {
      // A malformed name falls through to the plain one.
    }
  }
  const plain = /filename="?([^";]+)"?/i.exec(disposition);
  return plain ? plain[1]!.trim() : fallback;
}

/** Saves a file to the browser's downloads. */
export function saveBlob(fileName: string, blob: Blob): void {
  if (typeof URL.createObjectURL !== 'function') return;
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = fileName;
  a.click();
  setTimeout(() => URL.revokeObjectURL(url), 0);
}
