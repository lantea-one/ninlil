import { DOCUMENT } from '@angular/common';
import { Injectable, computed, effect, inject, signal } from '@angular/core';
import type { ChartOptions } from 'chart.js';
import { ThemeService } from '../../core/theme/theme.service';

/** Reads CoreUI colors after the active theme applies its document attributes. */
@Injectable()
export class ChartThemeService {
  private readonly document = inject(DOCUMENT);
  private readonly theme = inject(ThemeService);
  private readonly active = signal(this.read());

  /** Supplies CSS colors to chart datasets. */
  readonly colors = this.active.asReadonly();

  /** Gives each chart a shared legible legend, tooltip and canvas layout. */
  readonly options = computed<ChartOptions>(() => ({
    responsive: true,
    maintainAspectRatio: false,
    animation: false,
    color: this.colors().text,
    plugins: { legend: { labels: { color: this.colors().text } } },
  }));

  constructor() {
    effect((cleanup) => {
      this.theme.resolvedColorScheme();
      this.theme.palette();
      let current = true;
      cleanup(() => {
        current = false;
      });
      queueMicrotask(() => {
        if (current) this.active.set(this.read());
      });
    });
  }

  private read() {
    const style = this.document.defaultView?.getComputedStyle(this.document.documentElement);
    const color = (name: string, fallback: string) =>
      style?.getPropertyValue('--cui-' + name).trim() || fallback;
    return {
      text: color('body-color', '#212529'),
      grid: color('border-color', '#dee2e6'),
      primary: color('primary', '#5856d6'),
      success: color('success', '#2e7d32'),
      danger: color('danger', '#c62828'),
      warning: color('warning', '#936700'),
      info: color('info', '#01728e'),
    };
  }
}
