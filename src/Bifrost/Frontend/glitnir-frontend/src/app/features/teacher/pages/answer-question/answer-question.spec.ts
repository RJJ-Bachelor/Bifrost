import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router } from '@angular/router';
import { of, Subject, throwError } from 'rxjs';
import {
  HelpRequestApi,
  type HelpRequestDetail,
  type HelpRequestStatus,
} from '../../../help-request';
import type { FaqAnswerSubmission } from '../../../faq';
import {
  NotificationEventType,
  type NotificationMessage,
} from '../../../../core/realtime/notification.model';
import { RealtimeHub } from '../../../../core/realtime/services/realtime-hub';
import { SessionApi } from '../../../session';
import { fakeResource } from '../../../../../test-utils/fake-resource';
import { AnswerQuestion } from './answer-question';

type AnswerViewState =
  | 'loading'
  | 'digital-chat'
  | 'faq-answer'
  | 'physical-prepare'
  | 'physical-active'
  | 'cancelled'
  | 'closed'
  | 'unsupported';

interface ComponentAccess {
  viewState: () => AnswerViewState;
  busy: () => boolean;
  actionError: () => string | null;
  sendAnswer: (text: string) => void;
  submitFaqAnswer: (submission: FaqAnswerSubmission) => void;
  start: () => void;
  complete: () => void;
  cancel: () => void;
}

interface Mocks {
  answerTeacherRequest: ReturnType<typeof vi.fn>;
  changeTeacherStatus: ReturnType<typeof vi.fn>;
  reload: ReturnType<typeof vi.fn>;
  navigate: ReturnType<typeof vi.fn>;
  notifications$: Subject<NotificationMessage>;
}

interface SetupResult {
  component: ComponentAccess;
  mocks: Mocks;
  hostElement: HTMLElement;
}

function makeDetail(overrides: Partial<HelpRequestDetail> = {}): HelpRequestDetail {
  return {
    id: 'request-1',
    displayNumber: 'BF-001',
    isFaq: false,
    status: 'pending',
    helpType: 'physical',
    requestNumber: 1,
    queuedAt: '2026-01-01T10:00:00Z',
    assignedTeacherName: null,
    messages: [],
    question: 'Hvordan starter jeg Docker?',
    ...overrides,
  };
}

interface SetupOptions {
  answerError?: boolean;
  statusError?: boolean;
}

function setup(detail: HelpRequestDetail | undefined, options: SetupOptions = {}): SetupResult {
  const requestResource = fakeResource(detail);
  const sessionResource = fakeResource({
    id: 'session-1',
    title: 'SWBAD',
    currentGeneration: 1,
    lastClearedAtUtc: null,
  });
  const reload = requestResource.reload as ReturnType<typeof vi.fn>;
  const navigate = vi.fn();

  const answerTeacherRequest = vi.fn(() =>
    options.answerError ? throwError(() => new Error('boom')) : of(makeDetail()),
  );
  const changeTeacherStatus = vi.fn(() =>
    options.statusError ? throwError(() => new Error('boom')) : of(makeDetail()),
  );

  const helpRequestApi = {
    getTeacherRequest: vi.fn(() => requestResource),
    answerTeacherRequest,
    changeTeacherStatus,
  };
  const sessionApi = {
    getTeacherSession: vi.fn(() => sessionResource),
  };
  const notifications$ = new Subject<NotificationMessage>();

  TestBed.configureTestingModule({
    providers: [
      { provide: Router, useValue: { navigate } },
      { provide: ActivatedRoute, useValue: { snapshot: { params: { id: 'session-1' } } } },
      { provide: HelpRequestApi, useValue: helpRequestApi },
      { provide: SessionApi, useValue: sessionApi },
      { provide: RealtimeHub, useValue: { notifications$: notifications$.asObservable() } },
    ],
  });

  const fixture = TestBed.createComponent(AnswerQuestion);
  fixture.componentRef.setInput('id', 'session-1');
  fixture.componentRef.setInput('requestId', 'request-1');
  fixture.detectChanges();

  return {
    component: fixture.componentInstance as unknown as ComponentAccess,
    mocks: { answerTeacherRequest, changeTeacherStatus, reload, navigate, notifications$ },
    hostElement: fixture.nativeElement as HTMLElement,
  };
}

function makeNotification(overrides: Partial<NotificationMessage> = {}): NotificationMessage {
  return {
    notificationId: 'notif-1',
    userId: 'teacher-1',
    message: 'Sessionen er opdateret.',
    createdAt: '2026-01-01T10:00:00Z',
    sessionId: 'session-1',
    helpRequestId: null,
    generation: 2,
    change: 'Cancelled',
    status: null,
    eventType: NotificationEventType.SessionChanged,
    deliveryType: 'RealtimeOnly',
    ...overrides,
  };
}

describe('AnswerQuestion', () => {
  describe('view state', () => {
    it('returns loading while the request detail is not yet available', () => {
      const { component } = setup(undefined);
      expect(component.viewState()).toBe('loading');
    });

    it('maps cancelled to cancelled', () => {
      const { component } = setup(makeDetail({ status: 'cancelled' }));
      expect(component.viewState()).toBe('cancelled');
    });

    it.each<{ status: HelpRequestStatus }>([
      { status: 'completedByDigital' },
      { status: 'completedByPhysical' },
      { status: 'completedByFaq' },
    ])('maps $status to closed', ({ status }) => {
      const { component } = setup(makeDetail({ status }));
      expect(component.viewState()).toBe('closed');
    });

    it.each<{ status: HelpRequestStatus }>([
      { status: 'awaitingFaq' },
      { status: 'awaitingConfirmation' },
    ])('maps $status to unsupported', ({ status }) => {
      const { component } = setup(makeDetail({ status }));
      expect(component.viewState()).toBe('unsupported');
    });

    it('maps a pending physical request to physical-prepare', () => {
      const { component } = setup(makeDetail({ helpType: 'physical', status: 'pending' }));
      expect(component.viewState()).toBe('physical-prepare');
    });

    it('maps an active physical request to physical-active', () => {
      const { component } = setup(makeDetail({ helpType: 'physical', status: 'active' }));
      expect(component.viewState()).toBe('physical-active');
    });

    it('maps a digital request to digital-chat regardless of active status', () => {
      const { component } = setup(makeDetail({ helpType: 'digital', status: 'active' }));
      expect(component.viewState()).toBe('digital-chat');
    });

    it('prefers faq-answer over digital-chat when the request is a FAQ', () => {
      const { component } = setup(
        makeDetail({ isFaq: true, helpType: 'digital', status: 'pending' }),
      );
      expect(component.viewState()).toBe('faq-answer');
    });

    it('prefers faq-answer over physical-active when the request is a FAQ', () => {
      const { component } = setup(
        makeDetail({ isFaq: true, helpType: 'physical', status: 'active' }),
      );
      expect(component.viewState()).toBe('faq-answer');
    });

    it('treats cancelled as taking precedence over the FAQ flag', () => {
      const { component } = setup(makeDetail({ isFaq: true, status: 'cancelled' }));
      expect(component.viewState()).toBe('cancelled');
    });

    it('treats closed as taking precedence over the FAQ flag', () => {
      const { component } = setup(makeDetail({ isFaq: true, status: 'completedByFaq' }));
      expect(component.viewState()).toBe('closed');
    });

    it('treats unsupported statuses as taking precedence over the FAQ flag', () => {
      const { component } = setup(makeDetail({ isFaq: true, status: 'awaitingConfirmation' }));
      expect(component.viewState()).toBe('unsupported');
    });
  });

  describe('sendAnswer', () => {
    it('posts the answer and returns to the session on success', () => {
      const { component, mocks } = setup(makeDetail({ helpType: 'digital', status: 'active' }));

      component.sendAnswer('Here is the answer');

      expect(mocks.answerTeacherRequest).toHaveBeenCalledWith('request-1', 'Here is the answer');
      expect(mocks.navigate).toHaveBeenCalledWith(['/teacher/sessions', 'session-1']);
      expect(mocks.reload).not.toHaveBeenCalled();
    });

    it('shows an error and stays on the page when the API fails', () => {
      const { component, mocks } = setup(
        makeDetail({ helpType: 'digital', status: 'active' }),
        { answerError: true },
      );

      component.sendAnswer('Here is the answer');

      expect(component.actionError()).toBe('Kunne ikke sende svaret. Prøv igen.');
      expect(component.busy()).toBe(false);
      expect(mocks.navigate).not.toHaveBeenCalled();
    });
  });

  describe('submitFaqAnswer', () => {
    it('passes the edited question through and returns to the session', () => {
      const { component, mocks } = setup(makeDetail({ isFaq: true }));

      component.submitFaqAnswer({ text: 'FAQ answer', question: 'Revised question' });

      expect(mocks.answerTeacherRequest).toHaveBeenCalledWith(
        'request-1',
        'FAQ answer',
        'Revised question',
      );
      expect(mocks.navigate).toHaveBeenCalledWith(['/teacher/sessions', 'session-1']);
    });

    it('passes undefined when the question was not edited', () => {
      const { component, mocks } = setup(makeDetail({ isFaq: true }));

      component.submitFaqAnswer({ text: 'FAQ answer' });

      expect(mocks.answerTeacherRequest).toHaveBeenCalledWith(
        'request-1',
        'FAQ answer',
        undefined,
      );
    });
  });

  describe('start', () => {
    it('starts the help and reloads the request', () => {
      const { component, mocks } = setup(makeDetail({ helpType: 'physical', status: 'pending' }));

      component.start();

      expect(mocks.changeTeacherStatus).toHaveBeenCalledWith('request-1', 'start');
      expect(mocks.reload).toHaveBeenCalled();
      expect(mocks.navigate).not.toHaveBeenCalled();
    });
  });

  describe('complete', () => {
    it('completes the help and returns to the session', () => {
      const { component, mocks } = setup(makeDetail({ helpType: 'physical', status: 'active' }));

      component.complete();

      expect(mocks.changeTeacherStatus).toHaveBeenCalledWith('request-1', 'complete');
      expect(mocks.navigate).toHaveBeenCalledWith(['/teacher/sessions', 'session-1']);
    });

    it('shows an error and stays on the page when the API fails', () => {
      const { component, mocks } = setup(
        makeDetail({ helpType: 'physical', status: 'active' }),
        { statusError: true },
      );

      component.complete();

      expect(component.actionError()).toBe('Kunne ikke afslutte hjælpen. Prøv igen.');
      expect(mocks.navigate).not.toHaveBeenCalled();
    });
  });

  describe('cancel', () => {
    it('cancels the request and returns to the session', () => {
      const { component, mocks } = setup(makeDetail({ helpType: 'physical', status: 'pending' }));

      component.cancel();

      expect(mocks.changeTeacherStatus).toHaveBeenCalledWith('request-1', 'cancel');
      expect(mocks.navigate).toHaveBeenCalledWith(['/teacher/sessions', 'session-1']);
    });
  });

  describe('busy guard', () => {
    it('does not run a second action while the first is still in flight', () => {
      const pending = new Subject<HelpRequestDetail>();
      const { component, mocks } = setup(
        makeDetail({ helpType: 'digital', status: 'active' }),
      );
      mocks.answerTeacherRequest.mockReturnValueOnce(pending);

      component.sendAnswer('first');
      component.sendAnswer('second');

      expect(component.busy()).toBe(true);
      expect(mocks.navigate).not.toHaveBeenCalled();

      pending.next(makeDetail());
      pending.complete();

      expect(component.busy()).toBe(false);
      expect(mocks.navigate).toHaveBeenCalledTimes(1);
    });
  });

  describe('realtime updates', () => {
    it.each(['Cancelled', 'Cleared', 'Archived'])(
      'reloads the request when SessionChanged (%s) arrives for the active session',
      (change) => {
        const { mocks } = setup(makeDetail({ status: 'pending' }));

        mocks.notifications$.next(makeNotification({ change }));

        expect(mocks.reload).toHaveBeenCalledTimes(1);
      },
    );

    it('ignores SessionChanged events for other sessions or unrelated changes', () => {
      const { mocks } = setup(makeDetail({ status: 'pending' }));

      mocks.notifications$.next(makeNotification({ sessionId: 'other-session', change: 'Cancelled' }));
      mocks.notifications$.next(makeNotification({ change: 'Reserved' }));

      expect(mocks.reload).not.toHaveBeenCalled();
    });

    it('renders a cancelled message when the request status is cancelled', () => {
      const { hostElement } = setup(makeDetail({ status: 'cancelled' }));

      expect(hostElement.textContent).toContain('Spørgsmålet blev annulleret.');
      expect(hostElement.textContent).not.toContain('Spørgsmålet er afsluttet.');
    });

    it('renders a completed message for non-cancelled closed statuses', () => {
      const { hostElement } = setup(makeDetail({ status: 'completedByPhysical' }));

      expect(hostElement.textContent).toContain('Spørgsmålet er afsluttet.');
      expect(hostElement.textContent).not.toContain('Spørgsmålet blev annulleret.');
    });
  });
});
