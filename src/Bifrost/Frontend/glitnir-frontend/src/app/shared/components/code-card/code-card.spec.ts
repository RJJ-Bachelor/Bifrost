// written primarily by AI
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { CodeCard } from './code-card';

interface CodeCardInternals {
  copied: () => boolean;
  copy: () => Promise<void>;
}

describe('CodeCard', () => {
  let writeTextMock: ReturnType<typeof vi.fn>;

  beforeEach(() => {
    vi.useFakeTimers();
    writeTextMock = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, 'clipboard', {
      value: { writeText: writeTextMock },
      configurable: true,
    });
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  function setup(
    options: {
      label?: string;
      code?: string | null;
      loading?: boolean;
    } = {},
  ): {
    fixture: ComponentFixture<CodeCard>;
    component: CodeCardInternals;
    button: HTMLButtonElement;
  } {
    const fixture = TestBed.createComponent(CodeCard);
    fixture.componentRef.setInput('label', options.label ?? 'Studerende-kode');
    if ('code' in options) {
      fixture.componentRef.setInput('code', options.code);
    }
    if ('loading' in options) {
      fixture.componentRef.setInput('loading', options.loading);
    }
    fixture.detectChanges();

    return {
      fixture,
      component: fixture.componentInstance as unknown as CodeCardInternals,
      button: fixture.nativeElement.querySelector('button') as HTMLButtonElement,
    };
  }

  it('copies the code to the clipboard and resets copied state after 2 seconds', async () => {
    const { fixture, component } = setup({ code: 'ABCD1234' });

    await component.copy();
    fixture.detectChanges();

    expect(writeTextMock).toHaveBeenCalledWith('ABCD1234');
    expect(component.copied()).toBe(true);
    expect(fixture.nativeElement.textContent).toContain('Kopieret!');

    vi.advanceTimersByTime(1999);
    expect(component.copied()).toBe(true);

    vi.advanceTimersByTime(1);
    fixture.detectChanges();
    expect(component.copied()).toBe(false);
    expect(fixture.nativeElement.textContent).toContain('Tryk for at kopiere');
  });

  it('resets copied state immediately when the code input changes', async () => {
    const { fixture, component } = setup({ code: 'ABCD1234' });

    await component.copy();
    expect(component.copied()).toBe(true);

    fixture.componentRef.setInput('code', 'WXYZ9876');
    fixture.detectChanges();

    expect(component.copied()).toBe(false);
  });

  it('does not copy when loading or when code is empty', async () => {
    const loadingCard = setup({ code: 'ABCD1234', loading: true });
    expect(loadingCard.button.disabled).toBe(true);
    await loadingCard.component.copy();
    expect(writeTextMock).not.toHaveBeenCalled();

    const emptyCard = setup({ code: null });
    expect(emptyCard.button.disabled).toBe(true);
    await emptyCard.component.copy();
    expect(writeTextMock).not.toHaveBeenCalled();
  });

  it('resets the 2-second timer when copied again before expiration', async () => {
    const { component } = setup({ code: 'ABCD1234' });

    await component.copy();
    vi.advanceTimersByTime(1500);
    expect(component.copied()).toBe(true);

    await component.copy();
    vi.advanceTimersByTime(1500);
    expect(component.copied()).toBe(true);

    vi.advanceTimersByTime(500);
    expect(component.copied()).toBe(false);
  });

  it('handles clipboard rejection gracefully without setting copied', async () => {
    writeTextMock.mockRejectedValueOnce(new Error('Clipboard blocked'));
    const { component } = setup({ code: 'ABCD1234' });

    await expect(component.copy()).resolves.toBeUndefined();
    expect(component.copied()).toBe(false);
  });

  it('clears any pending reset timer when destroyed', async () => {
    const clearTimeoutSpy = vi.spyOn(globalThis, 'clearTimeout');
    const { fixture, component } = setup({ code: 'ABCD1234' });

    await component.copy();
    fixture.destroy();

    expect(clearTimeoutSpy).toHaveBeenCalled();
  });
});
