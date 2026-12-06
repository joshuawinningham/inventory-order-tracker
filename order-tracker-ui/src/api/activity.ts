// Tracks requests that are taking long enough that the visitor deserves an explanation.
// The API scales to zero and its database pauses when idle, so the first request after a
// quiet spell can take the better part of a minute.

const SLOW_AFTER_MS = 3500;

let slow = 0;
const listeners = new Set<() => void>();

function change(delta: number) {
  slow += delta;
  listeners.forEach(l => l());
}

export function subscribe(listener: () => void): () => void {
  listeners.add(listener);
  return () => { listeners.delete(listener); };
}

export function isWaking(): boolean {
  return slow > 0;
}

/** Wraps one request. The "waking up" notice shows while it runs longer than a few seconds. */
export async function track<T>(work: (markSlow: () => void) => Promise<T>): Promise<T> {
  let marked = false;
  const markSlow = () => {
    if (!marked) { marked = true; change(+1); }
  };
  const timer = setTimeout(markSlow, SLOW_AFTER_MS);
  try {
    return await work(markSlow);
  } finally {
    clearTimeout(timer);
    if (marked) change(-1);
  }
}
