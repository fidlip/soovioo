import { inject } from '@angular/core';
import {
  ActivatedRouteSnapshot,
  CanActivateFn,
  Router,
  RouterStateSnapshot,
} from '@angular/router';
import { AuthApiService } from '@soovioo/shared';
import { isPathBasedTenant } from './school-context';

// Reads `schoolSlug` from the guard's own candidate route rather than from
// SchoolContextService — the service only updates on NavigationEnd, which
// hasn't fired yet for the navigation this guard is deciding.
//
// A school's page (other than Home) goes to the login with `?returnUrl=` (e.g. a link from the
// daily e-mail), which the login page returns to.
export const authGuard: CanActivateFn = (
  route: ActivatedRouteSnapshot,
  state: RouterStateSnapshot,
) => {
  const authApi = inject(AuthApiService);
  const router = inject(Router);

  if (!authApi.isLoggedIn()) {
    const slug = route.paramMap.get('schoolSlug');
    const home = router.serializeUrl(
      router.createUrlTree(slug ? ['/', slug, 'home'] : ['/', 'home']),
    );
    const returnUrl =
      state.url === home ? {} : { queryParams: { returnUrl: state.url } };
    if (isPathBasedTenant() && slug) {
      return router.createUrlTree(['/', slug, 'login'], returnUrl);
    }
    return router.createUrlTree(['/', 'login'], returnUrl);
  }

  // An Admin assigned this account's current password (new account or
  // reset) and its owner hasn't picked their own yet — every destination
  // except Settings itself (where the change-password form lives) bounces
  // there first, or the forced change could be dodged by just not visiting
  // it.
  const isSettingsRoute = route.routeConfig?.path === 'settings';
  if (authApi.mustChangePassword() && !isSettingsRoute) {
    const slug = route.paramMap.get('schoolSlug');
    return router.createUrlTree(
      isPathBasedTenant() && slug ? ['/', slug, 'settings'] : ['/', 'settings'],
    );
  }

  return true;
};
