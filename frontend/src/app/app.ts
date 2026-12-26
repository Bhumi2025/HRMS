import { Component } from '@angular/core';
import { RouterOutlet } from '@angular/router';
import { ToastsComponent } from './shared/toasts.component';
import { ConfirmDialogComponent } from './shared/confirm-dialog.component';

@Component({
  selector: 'app-root',
  imports: [RouterOutlet, ToastsComponent, ConfirmDialogComponent],
  templateUrl: './app.html',
})
export class App {
  constructor() {
    // Older versions kept face templates and payroll figures in the browser. Remove what they left behind.
    try {
      Object.keys(localStorage)
        .filter((key) => key.startsWith('hrms_face_') || key.startsWith('hrms_payroll_'))
        .forEach((key) => localStorage.removeItem(key));
    } catch {
      /* storage is blocked: nothing was kept */
    }
  }
}
