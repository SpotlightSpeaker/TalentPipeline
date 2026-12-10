import { ApiException } from '../api.generated';

export function readApiErrors(error: unknown): string[] {
  if (error instanceof ApiException && error.status === 400) {
    const validation = (error.result ?? {}) as { errors?: Record<string, string[]> };
    if (validation.errors) return Object.values(validation.errors).flat();
  }
  return ['The pilot could not complete your request. Try again.'];
}
