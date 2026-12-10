import { Component, inject, input, linkedSignal, output, signal } from '@angular/core';
import { Dialog } from '../../../../../../shared/components/dialog/dialog';
import { delayedSignal } from '../../../../../../shared/utils/delayed-signal';
import { SessionApi } from '../../../../../session';

@Component({
  selector: 'bifrost-session-delete-dialog',
  imports: [Dialog],
  templateUrl: './session-delete-dialog.html',
  styleUrl: './session-delete-dialog.scss',
})
export class SessionDeleteDialog {
  private readonly sessionApi = inject(SessionApi);

  readonly open = input.required<boolean>();
  readonly sessionId = input.required<string>();

  readonly deleted = output<void>();
  readonly cancelled = output<void>();

  protected readonly deleting = signal(false);
  protected readonly showDeleting = delayedSignal(this.deleting);
  protected readonly error = linkedSignal<boolean, string | null>({
    source: () => this.open(),
    computation: () => null,
  });

  protected cancel(): void {
    this.cancelled.emit();
  }

  protected confirm(): void {
    if (this.deleting()) return;

    this.deleting.set(true);
    this.error.set(null);

    this.sessionApi.deleteSession(this.sessionId()).subscribe({
      next: () => {
        this.deleting.set(false);
        this.deleted.emit();
      },
      error: () => {
        this.deleting.set(false);
        this.error.set('Kunne ikke slette sessionen. Prøv igen.');
      },
    });
  }
}
