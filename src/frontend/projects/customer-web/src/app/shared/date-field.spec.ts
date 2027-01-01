import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { FormControl, ReactiveFormsModule } from '@angular/forms';
import { DateField, isoDate, readDate } from './date-field';

@Component({
  imports: [ReactiveFormsModule, DateField],
  template: `<app-date-field label="Date of birth" [formControl]="date" />`,
})
class Host {
  readonly date = new FormControl('', { nonNullable: true });
}

describe('DateField', () => {
  function open() {
    const fixture = TestBed.createComponent(Host);
    document.body.append(fixture.nativeElement);
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    const box = (part: string) => element.querySelector<HTMLInputElement>(`.${part}`)!;
    const type = (part: string, value: string, inputType = 'insertText') => {
      box(part).focus();
      box(part).value = value;
      box(part).dispatchEvent(new InputEvent('input', { inputType, bubbles: true }));
      fixture.detectChanges();
    };
    return { fixture, element, box, type, date: fixture.componentInstance.date };
  }

  afterEach(() => document.body.replaceChildren());

  it('moves on as each part is complete and gives the form one date', () => {
    const { box, type, date } = open();

    type('day', '17');
    expect(document.activeElement).toBe(box('month'));
    type('month', '5'); // no month starts with a 5: it is May
    expect(box('month').value).toBe('05');
    expect(document.activeElement).toBe(box('year'));
    expect(date.value).toBe(''); // not a date yet
    type('year', '1990');
    expect(date.value).toBe('1990-05-17');
  });

  it('keeps digits only, and steps back with Backspace in an empty part', () => {
    const { box, type } = open();

    type('day', '1a');
    expect(box('day').value).toBe('1');
    box('month').focus();
    box('month').dispatchEvent(new KeyboardEvent('keydown', { key: 'Backspace', bubbles: true }));
    expect(document.activeElement).toBe(box('day'));
  });

  it('says so when the date does not exist, and never gives it to the form', () => {
    const { element, type, date } = open();

    type('day', '31');
    type('month', '02');
    type('year', '1990');

    expect(date.value).toBe('');
    expect(element.querySelector('.field-error')?.textContent).toContain('does not exist');
    expect(element.querySelector('input')?.getAttribute('aria-invalid')).toBe('true');
  });

  it('shows a date the form sets, and is touched only once the focus leaves all three parts', () => {
    const { fixture, box, date } = open();
    date.setValue('1985-01-02');
    fixture.detectChanges();
    expect([box('day').value, box('month').value, box('year').value]).toEqual(['02', '01', '1985']);

    box('day').focus();
    box('month').focus();
    expect(date.touched).toBe(false);
    box('month').blur();
    expect(date.touched).toBe(true);
  });

  it('reads pasted dates, day first', () => {
    expect(readDate('17/05/1990')).toEqual({ day: '17', month: '05', year: '1990' });
    expect(readDate('7.5.1990')).toEqual({ day: '07', month: '05', year: '1990' });
    expect(readDate('1990-05-17')).toEqual({ day: '17', month: '05', year: '1990' });
    expect(readDate('May 1990')).toBeNull();
  });

  it('knows leap days', () => {
    expect(isoDate('29', '02', '2024')).toBe('2024-02-29');
    expect(isoDate('29', '02', '2023')).toBe('');
  });
});
