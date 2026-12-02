import { Component, computed, effect, inject } from '@angular/core';
import { RouterOutlet } from '@angular/router';
import { AuthStore } from './core/auth/services/auth-store';
import { NotificationAlertDialog } from './core/realtime/components/notification-alert-dialog/notification-alert-dialog';
import { RealtimeHub } from './core/realtime/services/realtime-hub';

@Component({
  selector: 'bifrost-root',
  imports: [RouterOutlet, NotificationAlertDialog],
  templateUrl: './app.html',
  styleUrl: './app.scss',
  host: {
    '[class.theme-teacher]': 'authStore.isTeacher()',
  },
})
export class App {
  protected readonly authStore = inject(AuthStore);
  private readonly realtime = inject(RealtimeHub);

  // Derived so the effect only re-runs when the userId actually changes,
  // not every time loadIdentity() replaces the user object reference.
  private readonly userId = computed(() => this.authStore.user()?.userId ?? null);

  constructor() {
    effect(() => {
      const href = this.authStore.isTeacher() ? 'favicon-uv.svg' : 'favicon.svg';
      let link = document.querySelector<HTMLLinkElement>('link[rel="icon"]');
      if (!link) {
        link = document.createElement('link');
        link.rel = 'icon';
        link.type = 'image/svg+xml';
        document.head.appendChild(link);
      }
      link.href = href;
    });

    effect(() => {
      const role = this.authStore.role();
      const userId = this.userId();
      if (role === null || userId === null) {
        void this.realtime.disconnect();
      } else {
        void this.realtime.connect(role, userId);
      }
    });
  }
}
