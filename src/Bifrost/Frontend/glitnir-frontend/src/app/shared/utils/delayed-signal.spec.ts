// written primarily by AI
import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { delayedSignal } from './delayed-signal';

@Component({
  template: '',
})
class TestHost {
  readonly source = signal(false);
  readonly delayed = delayedSignal(this.source);
  readonly customDelayed = delayedSignal(this.source, 500);
}

describe('delayedSignal', () => {
  beforeEach(() => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  function setup() {
    const fixture = TestBed.createComponent(TestHost);
    fixture.detectChanges();
    return {
      fixture,
      host: fixture.componentInstance,
    };
  }

  it('stays false until the 200ms delay has elapsed', () => {
    const { fixture, host } = setup();

    expect(host.delayed()).toBe(false);

    host.source.set(true);
    fixture.detectChanges();
    expect(host.delayed()).toBe(false);

    vi.advanceTimersByTime(199);
    expect(host.delayed()).toBe(false);

    vi.advanceTimersByTime(1);
    expect(host.delayed()).toBe(true);
  });

  it('supports a custom delay duration', () => {
    const { fixture, host } = setup();

    host.source.set(true);
    fixture.detectChanges();

    vi.advanceTimersByTime(200);
    expect(host.delayed()).toBe(true);
    expect(host.customDelayed()).toBe(false);

    vi.advanceTimersByTime(300);
    expect(host.customDelayed()).toBe(true);
  });

  it('does not flicker to true when source resets before the delay elapses', () => {
    const { fixture, host } = setup();

    host.source.set(true);
    fixture.detectChanges();

    vi.advanceTimersByTime(100);
    host.source.set(false);
    fixture.detectChanges();

    vi.advanceTimersByTime(200);
    expect(host.delayed()).toBe(false);
  });

  it('resets immediately to false when source becomes false after activating', () => {
    const { fixture, host } = setup();

    host.source.set(true);
    fixture.detectChanges();
    vi.advanceTimersByTime(200);
    expect(host.delayed()).toBe(true);

    host.source.set(false);
    fixture.detectChanges();
    expect(host.delayed()).toBe(false);
  });

  it('cleans up pending timers when destroyed', () => {
    const clearTimeoutSpy = vi.spyOn(globalThis, 'clearTimeout');
    const { fixture, host } = setup();

    host.source.set(true);
    fixture.detectChanges();
    fixture.destroy();

    expect(clearTimeoutSpy).toHaveBeenCalled();
  });
});
