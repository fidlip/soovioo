import { AuthApiService } from '@soovioo/shared';
import { isDemoSlug } from '../school-context';

/** A person's own accounts: not for support mode or a demo school, which
 * the API refuses anyway. */
export function canLinkAccounts(
  auth: AuthApiService,
  schoolSlug: string | null,
): boolean {
  return (
    !auth.getSupportInfo() &&
    !auth.mustChangePassword() &&
    !isDemoSlug(schoolSlug)
  );
}
