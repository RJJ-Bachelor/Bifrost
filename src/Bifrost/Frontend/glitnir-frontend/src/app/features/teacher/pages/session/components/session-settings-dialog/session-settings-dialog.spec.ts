// written primarily by AI
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Observable, of, throwError } from 'rxjs';
import { SessionApi, type TeacherSessionDetail } from '../../../../../session';
import { SessionSettingsDialog } from './session-settings-dialog';

interface SessionSettingsDialogInternals {
  studentCode: () => string | undefined;
  teacherCode: () => string | undefined;
  renameModel: {
    (): string;
    set: (value: string) => void;
  };
  renaming: () => boolean;
  renameError: () => string | null;
  close: () => void;
  updateRenameTitle: (event: Event) => void;
  submitRename: (event: Event) => void;
  requestDelete: () => void;
  requestReset: () => void;
}

function makeSession(overrides: Partial<TeacherSessionDetail> = {}): TeacherSessionDetail {
  return {
    id: 'session-1',
    title: 'E26SWBAD',
    currentGeneration: 1,
    lastClearedAtUtc: null,
    code: 'STUD-123',
    teacherCode: 'TEACH-456',
    ...overrides,
  };
}

describe('SessionSettingsDialog', () => {
  // jsdom does not implement the native <dialog> methods used by Dialog.
  beforeAll(() => {
    HTMLDialogElement.prototype.showModal = vi.fn();
    HTMLDialogElement.prototype.close = vi.fn();
  });

  const sessionApiMock = {
    renameSession: vi.fn<(id: string, title: string) => Observable<TeacherSessionDetail>>(),
  };

  beforeEach(() => {
    sessionApiMock.renameSession.mockReset();
    sessionApiMock.renameSession.mockImplementation((id, title) => of(makeSession({ id, title })));
    TestBed.configureTestingModule({
      providers: [{ provide: SessionApi, useValue: sessionApiMock }],
    });
  });

  function setup(
    open: boolean,
    session: TeacherSessionDetail | null = makeSession(),
  ): {
    fixture: ComponentFixture<SessionSettingsDialog>;
    component: SessionSettingsDialogInternals;
  } {
    const fixture = TestBed.createComponent(SessionSettingsDialog);
    fixture.componentRef.setInput('open', open);
    fixture.componentRef.setInput('session', session ?? undefined);
    fixture.detectChanges();

    return {
      fixture,
      component: fixture.componentInstance as unknown as SessionSettingsDialogInternals,
    };
  }

  describe('studentCode', () => {
    it('returns the session code', () => {
      const { component } = setup(true, makeSession({ code: 'STUD-123' }));
      expect(component.studentCode()).toBe('STUD-123');
    });

    it('returns undefined when the session is undefined', () => {
      const { component } = setup(true, null);
      expect(component.studentCode()).toBeUndefined();
    });
  });

  describe('teacherCode', () => {
    it('returns the session teacherCode', () => {
      const { component } = setup(true, makeSession({ teacherCode: 'TEACH-456' }));
      expect(component.teacherCode()).toBe('TEACH-456');
    });

    it('returns undefined when the session is undefined', () => {
      const { component } = setup(true, null);
      expect(component.teacherCode()).toBeUndefined();
    });
  });

  describe('renameModel', () => {
    it('is prefilled with the session title when opened', () => {
      const { component } = setup(true, makeSession({ title: 'E26SWBAD' }));
      expect(component.renameModel()).toBe('E26SWBAD');
    });

    it('is empty when closed', () => {
      const { component } = setup(false);
      expect(component.renameModel()).toBe('');
    });

    it('resets to the session title when reopened', () => {
      const { fixture, component } = setup(true, makeSession({ title: 'E26SWBAD' }));

      component.renameModel.set('Draft title');
      expect(component.renameModel()).toBe('Draft title');

      fixture.componentRef.setInput('open', false);
      fixture.detectChanges();
      fixture.componentRef.setInput('open', true);
      fixture.detectChanges();

      expect(component.renameModel()).toBe('E26SWBAD');
    });

    it('does not reset when the session changes while open', () => {
      const { fixture, component } = setup(true, makeSession({ title: 'E26SWBAD' }));

      component.renameModel.set('Draft title');

      fixture.componentRef.setInput('session', makeSession({ title: 'F27SWBAD' }));
      fixture.detectChanges();

      expect(component.renameModel()).toBe('Draft title');
    });
  });

  describe('close', () => {
    it('emits closed', () => {
      const { fixture, component } = setup(true);

      const closedSpy = vi.fn();
      fixture.componentInstance.closed.subscribe(closedSpy);

      component.close();

      expect(closedSpy).toHaveBeenCalled();
    });
  });

  describe('updateRenameTitle', () => {
    it('updates renameModel from the input event target value', () => {
      const { component } = setup(true);
      const input = document.createElement('input');
      input.value = 'F27SWBAD';

      component.updateRenameTitle({ target: input } as unknown as Event);

      expect(component.renameModel()).toBe('F27SWBAD');
    });
  });

  describe('submitRename', () => {
    it('does nothing when the title is empty', () => {
      const { component } = setup(true);
      component.renameModel.set('   ');

      component.submitRename(new Event('submit'));

      expect(component.renaming()).toBe(false);
      expect(sessionApiMock.renameSession).not.toHaveBeenCalled();
    });

    it('calls renameSession with the session id and trimmed title', () => {
      const { component } = setup(true, makeSession({ id: 'session-1' }));
      component.renameModel.set('  F27SWBAD  ');

      component.submitRename(new Event('submit'));

      expect(sessionApiMock.renameSession).toHaveBeenCalledWith('session-1', 'F27SWBAD');
    });

    it('emits renamed with the updated session on success', () => {
      const { fixture, component } = setup(true, makeSession({ id: 'session-1' }));
      component.renameModel.set('F27SWBAD');

      const renamedSpy = vi.fn();
      fixture.componentInstance.renamed.subscribe(renamedSpy);

      component.submitRename(new Event('submit'));

      expect(renamedSpy).toHaveBeenCalledWith(expect.objectContaining({ title: 'F27SWBAD' }));
      expect(component.renaming()).toBe(false);
      expect(component.renameError()).toBeNull();
    });

    it('sets renameError and clears renaming when the request fails', () => {
      sessionApiMock.renameSession.mockReturnValue(throwError(() => new Error('boom')));
      const { component } = setup(true, makeSession({ id: 'session-1' }));
      component.renameModel.set('F27SWBAD');

      component.submitRename(new Event('submit'));

      expect(component.renaming()).toBe(false);
      expect(component.renameError()).toBe('Kunne ikke omdøbe sessionen. Prøv igen.');
    });
  });

  describe('requestDelete', () => {
    it('emits deleteRequested', () => {
      const { fixture, component } = setup(true);

      const deleteSpy = vi.fn();
      fixture.componentInstance.deleteRequested.subscribe(deleteSpy);

      component.requestDelete();

      expect(deleteSpy).toHaveBeenCalled();
    });
  });

  describe('requestReset', () => {
    it('emits resetRequested', () => {
      const { fixture, component } = setup(true);

      const resetSpy = vi.fn();
      fixture.componentInstance.resetRequested.subscribe(resetSpy);

      component.requestReset();

      expect(resetSpy).toHaveBeenCalled();
    });
  });
});
