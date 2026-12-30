import { Directive, ElementRef, OnDestroy, OnInit, inject, input } from '@angular/core';
import { ToastService } from '../core/services/toast.service';

/**
 * For a Save button: while `unchanged` is true it looks disabled, and pressing it only says that nothing was
 * changed. A really disabled button gets no clicks, so it could not say anything.
 */
@Directive({
  selector: 'button[unchanged]',
  host: { '[attr.aria-disabled]': 'unchanged() ? "true" : null', '[class.btn-unchanged]': 'unchanged()' },
})
export class UnchangedDirective implements OnInit, OnDestroy {
  readonly unchanged = input.required<boolean>();
  private readonly toast = inject(ToastService);
  private readonly button = inject<ElementRef<HTMLButtonElement>>(ElementRef).nativeElement;

  /** Runs before the button's own click, which includes pressing Enter in a form. */
  private readonly stop = (event: Event): void => {
    if (!this.unchanged()) return;
    event.preventDefault();
    event.stopImmediatePropagation();
    this.toast.show("You haven't changed anything.", 'info');
  };

  ngOnInit(): void {
    this.button.addEventListener('click', this.stop, true);
  }

  ngOnDestroy(): void {
    this.button.removeEventListener('click', this.stop, true);
  }
}
