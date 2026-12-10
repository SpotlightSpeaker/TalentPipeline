import { Router } from '@angular/router';
import { ApiException, HttpValidationProblemDetails, ProblemDetails } from '../api.generated';

export async function eventApiErrors(router: Router, error: unknown, fallback: string): Promise<string[]> {
  if (error instanceof ApiException) {
    if (error.status === 401) {
      await router.navigateByUrl('/sign-in');
      return [];
    }
    if (error.status === 403) return ['Your account does not have access to this page.'];
    if (error.status === 404) return ['This event or registration is no longer available.'];
    if (error.status === 409) {
      return [(error.result as ProblemDetails | undefined)?.detail ?? fallback];
    }
    if (error.status === 400) {
      const errors = (error.result as HttpValidationProblemDetails | undefined)?.errors;
      if (errors) return Object.values(errors).flat();
      const detail = (error.result as ProblemDetails | undefined)?.detail;
      if (detail) return [detail];
    }
  }
  return [fallback];
}
