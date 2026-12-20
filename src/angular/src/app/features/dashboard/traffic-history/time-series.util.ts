import type { ChartOptions } from 'chart.js';
import { bucketLabel } from './traffic.model';

/** Configures a bucket chart with proportional time gaps and local-time tooltips. */
export function timeAxis(
  options: ChartOptions,
  theme: { text: string; grid: string },
  range: { fromUtc: string; toUtc: string; bucket: 'Minute' | 'Hour' },
  stacked = false,
  integer = false,
): ChartOptions {
  const step = range.bucket === 'Minute' ? 60_000 : 3_600_000;
  const start = Math.floor(Date.parse(range.fromUtc) / step) * step;
  const end = Math.ceil(Date.parse(range.toUtc) / step) * step;
  return {
    ...options,
    interaction: { mode: 'nearest', axis: 'x', intersect: false },
    scales: {
      x: {
        type: 'linear',
        stacked,
        min: start,
        max: end,
        ticks: {
          color: theme.text,
          maxTicksLimit: 5,
          callback: (value) => bucketLabel(Number(value), true),
        },
        grid: { color: theme.grid },
      },
      y: {
        beginAtZero: true,
        stacked,
        ticks: { color: theme.text, precision: integer ? 0 : undefined },
        grid: { color: theme.grid },
      },
    },
    plugins: {
      ...options.plugins,
      tooltip: { callbacks: { title: (items) => bucketLabel(items[0]?.parsed.x ?? 0) } },
    },
  };
}
