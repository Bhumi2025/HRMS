export interface PasswordCheckResult {
  valid: boolean;
  minLength: boolean;
  hasUpper: boolean;
  hasLower: boolean;
  hasDigit: boolean;
  hasSpecial: boolean;
  error: string | null;
}

export function validatePasswordStrength(password: string): PasswordCheckResult {
  const pwd = password || '';
  const minLength = pwd.length >= 8;
  const hasUpper = /[A-Z]/.test(pwd);
  const hasLower = /[a-z]/.test(pwd);
  const hasDigit = /\d/.test(pwd);
  const hasSpecial = /[^A-Za-z0-9]/.test(pwd);

  let error: string | null = null;
  if (!minLength) {
    error = 'Password must be at least 8 characters long.';
  } else if (!hasUpper) {
    error = 'Password must contain at least one uppercase letter (A-Z).';
  } else if (!hasLower) {
    error = 'Password must contain at least one lowercase letter (a-z).';
  } else if (!hasDigit) {
    error = 'Password must contain at least one number (0-9).';
  } else if (!hasSpecial) {
    error = 'Password must contain at least one special character (e.g. @, #, $, !, %).';
  }

  return {
    valid: minLength && hasUpper && hasLower && hasDigit && hasSpecial,
    minLength,
    hasUpper,
    hasLower,
    hasDigit,
    hasSpecial,
    error,
  };
}
