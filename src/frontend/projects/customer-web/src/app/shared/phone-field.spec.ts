import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { FormControl, ReactiveFormsModule } from '@angular/forms';
import { installDialogShim } from '../ui/dialog.testing';
import { PhoneField } from './phone-field';

@Component({
  imports: [ReactiveFormsModule, PhoneField],
  template: `<app-phone-field [formControl]="phone" />`,
})
class Host {
  readonly phone = new FormControl<string | null>('+21620123456');
}

describe('PhoneField', () => {
  it('finds a country by name or dialling code and puts its code before the number', () => {
    installDialogShim();
    const fixture = TestBed.createComponent(Host);
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    const code = element.querySelector<HTMLButtonElement>('.code')!;
    const names = () => [...element.querySelectorAll('.list .name')].map((n) => n.textContent);
    const seek = (text: string) => {
      const box = element.querySelector<HTMLInputElement>('.find input')!;
      box.value = text;
      box.dispatchEvent(new Event('input'));
      fixture.detectChanges();
    };

    code.click();
    fixture.detectChanges();
    expect(names().length).toBeGreaterThan(200);
    expect(names()[0]).toBe('Tunisia');
    seek('zzz');
    expect(element.querySelector('.none')?.textContent).toContain('No country matches');
    seek('+33');
    expect(names()).toContain('France');
    seek('france');
    element
      .querySelector('.find input')!
      .dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));
    fixture.detectChanges();

    expect(fixture.componentInstance.phone.value).toBe('+3320123456');
    expect(code.querySelector('.visually-hidden')?.textContent).toBe('Country code: France');
    expect(code.querySelector('.dial')?.textContent).toBe('+33');
    expect(element.querySelector('dialog')!.open).toBe(false);
  });
});
