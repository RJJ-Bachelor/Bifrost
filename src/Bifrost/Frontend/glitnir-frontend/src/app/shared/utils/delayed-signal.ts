import { effect, signal, type Signal } from '@angular/core';

/**
 * Delays showing a loading state (default 200 ms) to avoid visual flicker
 * on fast responses that feel instantaneous (Nielsen, 1993, Usability Engineering).
 */
export function delayedSignal(source: Signal<boolean>, delayMs = 200): Signal<boolean> {
  const delayed = signal(false);

  effect((onCleanup) => {
    if (!source()) {
      delayed.set(false);
      return;
    }

    const timer = setTimeout(() => delayed.set(true), delayMs);
    onCleanup(() => clearTimeout(timer));
  });

  return delayed.asReadonly();
}
