import { InjectionToken } from '@angular/core';

/**
 * Runtime configuration loaded from `/config.json` before bootstrap, so one build can be
 * deployed to any environment. Contains no secrets.
 */
export interface AppConfig {
  /** API origin, e.g. `https://api.example.com` (no trailing slash). */
  apiBaseUrl: string;
  /** Client-side pre-check only; the API enforces the real limit. */
  maxFileSizeBytes: number;
}

export const APP_CONFIG = new InjectionToken<AppConfig>('APP_CONFIG');

export async function loadAppConfig(url = '/config.json'): Promise<AppConfig> {
  const response = await fetch(url, { cache: 'no-store' });
  if (!response.ok) {
    throw new Error(`Cannot load ${url}: HTTP ${response.status}`);
  }
  const raw = (await response.json()) as Partial<AppConfig>;
  if (typeof raw.apiBaseUrl !== 'string' || raw.apiBaseUrl.length === 0) {
    throw new Error('config.json: apiBaseUrl is required');
  }
  return {
    apiBaseUrl: raw.apiBaseUrl.replace(/\/+$/, ''),
    maxFileSizeBytes:
      typeof raw.maxFileSizeBytes === 'number' ? raw.maxFileSizeBytes : 40 * 1024 ** 2,
  };
}
