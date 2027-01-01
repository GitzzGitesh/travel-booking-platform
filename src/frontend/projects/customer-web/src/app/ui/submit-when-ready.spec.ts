import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { SubmitWhenReady } from './submit-when-ready';

@Component({
  imports: [SubmitWhenReady],
  template: `<form (submit)="$event.preventDefault(); submits = submits + 1">
    <button appSubmitWhenReady>Search</button>
  </form>`,
})
class Host {
  submits = 0;
}

describe('SubmitWhenReady', () => {
  function render() {
    const fixture = TestBed.createComponent(Host);
    fixture.autoDetectChanges();
    const element = fixture.nativeElement as HTMLElement;
    document.body.append(element); // a form submits only in a document
    return { fixture, button: element.querySelector('button')! };
  }

  it('is a submit button once the page is interactive, and one click submits once', async () => {
    const { fixture, button } = render();
    await fixture.whenStable();
    expect(button.type).toBe('submit');

    button.click();
    expect(fixture.componentInstance.submits).toBe(1);
  });

  it('submits once for a click made before the page was interactive, when it is replayed', async () => {
    const { fixture, button } = render();
    await fixture.whenStable();

    const replayed = new MouseEvent('click', { cancelable: true });
    Object.defineProperty(replayed, 'timeStamp', { value: 0 });
    replayed.preventDefault(); // a replay only runs the listeners, never the browser's own action
    button.dispatchEvent(replayed);
    expect(fixture.componentInstance.submits).toBe(1);
  });
});
