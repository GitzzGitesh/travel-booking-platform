import { TestBed } from '@angular/core/testing';
import { installDialogShim } from '../ui/dialog.testing';
import { NameCheck } from './name-check';

async function open() {
  installDialogShim();
  const fixture = TestBed.createComponent(NameCheck);
  const element = fixture.nativeElement as HTMLElement;
  document.body.append(element); // focus needs the page
  const events: string[] = [];
  fixture.componentInstance.confirmed.subscribe(() => events.push('confirmed'));
  fixture.componentInstance.editing.subscribe(() => events.push('editing'));
  await fixture.whenStable();

  fixture.componentInstance.open([
    { given: 'Amina', surname: 'Test' },
    { given: 'Karim Ali', surname: 'Sample' },
  ]);
  await fixture.whenStable();
  const dialog = element.querySelector('dialog')!;
  const press = (name: string) =>
    [...dialog.querySelectorAll('button')].find((b) => b.textContent?.trim() === name)!.click();
  return { dialog, events, press };
}

describe('NameCheck', () => {
  afterEach(() => TestBed.resetTestingModule());

  it('shows every name in order, and moves focus to the question', async () => {
    const { dialog, events } = await open();

    expect(dialog.hasAttribute('open')).toBe(true);
    expect([...dialog.querySelectorAll('dd')].map((dd) => dd.textContent)).toEqual([
      'Amina',
      'Test',
      'Karim Ali',
      'Sample',
    ]);
    expect(document.activeElement?.id).toBe('name-check-heading');
    expect(events).toEqual([]);
  });

  it('closes and confirms once', async () => {
    const { dialog, events, press } = await open();

    press('Confirm');

    expect(dialog.hasAttribute('open')).toBe(false);
    expect(events).toEqual(['confirmed']);
  });

  it('closes to edit without confirming', async () => {
    const { dialog, events, press } = await open();

    press('Edit');

    expect(dialog.hasAttribute('open')).toBe(false);
    expect(events).toEqual(['editing']);
  });

  it('closed any other way (Escape), it confirms nothing', async () => {
    const { dialog, events } = await open();

    dialog.close();

    expect(events).toEqual([]);
  });
});
