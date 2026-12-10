import { Component, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router } from '@angular/router';
import { AuthStore } from '../../../../core/auth/services/auth-store';
import { Topbar } from '../../../../core/layout/topbar/topbar';
import { PushNotificationService } from '../../../../core/pwa/services/push-notification.service';
import { Card } from '../../../../shared/components/card/card';
import { CodeCard } from '../../../../shared/components/code-card/code-card';
import { Dialog } from '../../../../shared/components/dialog/dialog';
import { SettingsDialog } from '../../../settings';
import { StatusDialog } from '../../../../shared/components/status-dialog/status-dialog';
import { SessionApi, SessionCreateForm, SessionJoinForm, SessionList, type SessionListItem, type TeacherSessionDetail } from '../../../session';

@Component({
  imports: [Topbar, Card, CodeCard, Dialog, SessionList, SessionJoinForm, SessionCreateForm, SettingsDialog, StatusDialog],
  selector: 'bifrost-teacher-sessions',
  styleUrl: './teacher-sessions.scss',
  templateUrl: './teacher-sessions.html',
})
export class TeacherSessions {
  private readonly sessionApi = inject(SessionApi);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly authStore = inject(AuthStore);
  private readonly push = inject(PushNotificationService);

  protected readonly sessions = this.sessionApi.getTeacherSessions();

  protected readonly settingsDialogOpen = signal(false);
  protected readonly joinDialogOpen = signal(false);
  protected readonly joining = signal(false);
  protected readonly joinError = signal<string | null>(null);
  protected readonly createDialogOpen = signal(false);
  protected readonly creating = signal(false);
  protected readonly createError = signal<string | null>(null);
  protected readonly createSuccess = signal(false);
  protected readonly createdSession = signal<TeacherSessionDetail | null>(null);

  protected readonly createSuccessMessage = computed(() => `Sessionen "${this.createdSession()?.title ?? ''}" er oprettet.`);

  protected readonly isEmpty = computed(() => this.sessions.value().length === 0);

  protected openJoinDialog(): void {
    this.joinDialogOpen.set(true);
    this.joinError.set(null);
  }

  protected closeJoinDialog(): void {
    this.joinDialogOpen.set(false);
    this.joinError.set(null);
  }

  protected openCreateDialog(): void {
    this.createDialogOpen.set(true);
    this.createError.set(null);
    this.createSuccess.set(false);
    this.createdSession.set(null);
  }

  protected closeCreateDialog(): void {
    this.createDialogOpen.set(false);
    this.createError.set(null);
    this.createSuccess.set(false);
    this.createdSession.set(null);
  }

  protected navigateToSession(session: SessionListItem): void {
    this.router.navigate(['sessions', session.id], {
      relativeTo: this.route,
    });
  }

  protected openSettingsDialog(): void {
    this.settingsDialogOpen.set(true);
  }

  protected closeSettingsDialog(): void {
    this.settingsDialogOpen.set(false);
  }

  protected async logout(): Promise<void> {
    await this.push.disable();
    this.authStore.logout('/teacher');
  }

  protected joinSession(code: string): void {
    if (this.joining()) return;

    this.joining.set(true);
    this.joinError.set(null);

    this.sessionApi.joinTeacherSession(code).subscribe({
      next: () => {
        this.joining.set(false);
        this.closeJoinDialog();
        this.sessions.reload();
      },
      error: () => {
        this.joining.set(false);
        this.joinError.set('Forkert kode – prøv igen');
      },
    });
  }

  protected createSession(title: string): void {
    if (this.creating()) return;

    this.creating.set(true);
    this.createError.set(null);

    this.sessionApi.createSession(title).subscribe({
      next: (session) => {
        this.creating.set(false);
        this.createDialogOpen.set(false);
        this.createdSession.set(session);
        this.createSuccess.set(true);
        this.sessions.reload();
      },
      error: () => {
        this.creating.set(false);
        this.createError.set('Kunne ikke oprette sessionen. Prøv igen.');
      },
    });
  }

  protected closeSuccessDialog(): void {
    this.createSuccess.set(false);
    this.createdSession.set(null);
  }
}
