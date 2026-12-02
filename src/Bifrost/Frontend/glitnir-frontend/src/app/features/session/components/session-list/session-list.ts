import { Component, computed, input, output } from '@angular/core';
import { SessionListItem } from '../../session.model';
import { ListRow } from '../../../../shared/components/list-row/list-row';

@Component({
  selector: 'bifrost-session-list',
  imports: [ListRow],
  templateUrl: './session-list.html',
  styleUrl: './session-list.scss',
})
export class SessionList {
  readonly sessions = input.required<readonly SessionListItem[]>();
  readonly sessionSelected = output<SessionListItem>();

  protected readonly showWaiting = computed(() =>
    this.sessions().some((session) => session.waitingCount !== undefined),
  );
}
