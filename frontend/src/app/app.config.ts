import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { ApplicationConfig, provideBrowserGlobalErrorListeners } from '@angular/core';
import { provideRouter, withNavigationErrorHandler, withPreloading, withRouterConfig } from '@angular/router';
import { authInterceptor } from './core/interceptors/auth.interceptor';
import { SignedInPreloading, reloadAfterUpdate } from './core/page-preloading';
import { routes } from './app.routes';

export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    provideRouter(
      routes,
      withRouterConfig({ onSameUrlNavigation: 'reload' }),
      withPreloading(SignedInPreloading),
      withNavigationErrorHandler(reloadAfterUpdate),
    ),
    provideHttpClient(withInterceptors([authInterceptor])),
  ],
};
