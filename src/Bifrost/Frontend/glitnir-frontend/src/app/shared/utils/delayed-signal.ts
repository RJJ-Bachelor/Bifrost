import { effect, signal, type Signal } from '@angular/core';

/**
 * Prevents loading-state flicker on fast responses (< 100–200 ms), which users perceive
 * as instantaneous (Nielsen, 1993, *Usability Engineering*; Card et al., 1983).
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
