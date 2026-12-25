// The one toaster's identifier, and the queue of toasts asked for before the toaster's own module has loaded: they are shown as soon as
// it mounts, so that nothing said in the first moments after a load is lost.
export const toasterId = 'studio-toaster';

let mounted = false;
const waiting: (() => void)[] = [];

/** Runs `show` now if the toaster is there, or as soon as it is. */
export function whenToasterReady(show: () => void): void {
  if (mounted) show();
  else waiting.push(show);
}

/** Called by the toaster once it listens; also when it leaves, so that a later one queues again. */
export function setToasterMounted(value: boolean): void {
  mounted = value;
  if (value) waiting.splice(0).forEach((show) => show());
}
