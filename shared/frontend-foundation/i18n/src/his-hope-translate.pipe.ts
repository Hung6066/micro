import { Pipe, PipeTransform, inject } from '@angular/core';
import { HisHopeI18nService } from './his-hope-i18n.service';

type HisHopeTranslateParams = Record<string, string | number>;

const EMPTY_PARAMS: HisHopeTranslateParams = Object.freeze({}) as HisHopeTranslateParams;

function sameParams(a: HisHopeTranslateParams, b: HisHopeTranslateParams): boolean {
  if (a === b) return true;
  const keys = Object.keys(a);
  if (keys.length !== Object.keys(b).length) return false;
  for (const key of keys) {
    if (!Object.prototype.hasOwnProperty.call(b, key) || a[key] !== b[key]) return false;
  }
  return true;
}

/**
 * Translates a key with the active His.Hope dictionary.
 *
 * The pipe is impure so it is re-evaluated when its view is checked, but it
 * never marks the view dirty itself. Reading `locale()` and `version()` makes
 * the host view a consumer of those signals, so locale switches and remote
 * dictionary loads re-render OnPush and zoneless views. Between those changes
 * the last result is returned while key, fallback and params are unchanged
 * (params compared shallowly against a copy of the last params).
 */
@Pipe({ name: 'hhTranslate', standalone: true, pure: false })
export class HisHopeTranslatePipe implements PipeTransform {
  private readonly i18n = inject(HisHopeI18nService);
  private hasValue = false;
  private lastKey = '';
  private lastFallback = '';
  private lastParams: HisHopeTranslateParams = EMPTY_PARAMS;
  private lastLocale = '';
  private lastVersion = -1;
  private lastValue = '';

  transform(key: string, fallback = key, params: HisHopeTranslateParams = EMPTY_PARAMS): string {
    const locale = this.i18n.locale();
    // Optional call: test doubles of HisHopeI18nService may not implement version().
    const version = typeof this.i18n.version === 'function' ? this.i18n.version() : 0;
    const effectiveParams = params ?? EMPTY_PARAMS;
    if (
      this.hasValue &&
      key === this.lastKey &&
      fallback === this.lastFallback &&
      version === this.lastVersion &&
      locale === this.lastLocale &&
      sameParams(effectiveParams, this.lastParams)
    ) {
      return this.lastValue;
    }
    this.lastValue = this.i18n.t(key, fallback, effectiveParams);
    this.lastKey = key;
    this.lastFallback = fallback;
    // Copy so in-place mutation of a reused params object is still detected.
    this.lastParams = effectiveParams === EMPTY_PARAMS ? EMPTY_PARAMS : { ...effectiveParams };
    this.lastLocale = locale;
    this.lastVersion = version;
    this.hasValue = true;
    return this.lastValue;
  }
}
