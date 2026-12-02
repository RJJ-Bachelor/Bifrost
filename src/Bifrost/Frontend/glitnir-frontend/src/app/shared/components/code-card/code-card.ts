import { Component, DestroyRef, inject, input, linkedSignal } from '@angular/core';

@Component({
  selector: 'bifrost-code-card',
  templateUrl: './code-card.html',
  styleUrl: './code-card.scss',
})
export class CodeCard {
  private readonly destroyRef = inject(DestroyRef);

  readonly label = input.required<string>();
  readonly code = input<string | null | undefined>(null);
  readonly loading = input(false);
  readonly size = input<'md' | 'lg'>('md');

  protected readonly copied = linkedSignal<string | null | undefined, boolean>({
    source: () => this.code(),
    computation: () => false,
  });

  private resetTimer: ReturnType<typeof setTimeout> | null = null;

  constructor() {
    this.destroyRef.onDestroy(() => {
      if (this.resetTimer) {
        clearTimeout(this.resetTimer);
      }
    });
  }

  protected async copy(): Promise<void> {
    const value = this.code();
    if (!value || this.loading()) return;

    try {
      await navigator.clipboard.writeText(value);
      this.copied.set(true);
      this.scheduleReset();
    } catch {
      // Clipboard access may be blocked in restricted contexts.
    }
  }

  private scheduleReset(): void {
    if (this.resetTimer) {
      clearTimeout(this.resetTimer);
    }
    this.resetTimer = setTimeout(() => {
      this.copied.set(false);
      this.resetTimer = null;
    }, 2000);
  }
}
