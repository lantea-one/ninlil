import { DnsStatisticsPoint } from '../../../api-client-legacy';

/** Splits every bucket into the three mutually exclusive outcomes on the traffic chart. */
export function queryOutcomes(point: DnsStatisticsPoint) {
  const blocked = point.blocked ?? 0;
  const cached = point.cached ?? 0;
  return { allowed: Math.max(0, (point.total ?? 0) - blocked - cached), cached, blocked };
}

/** Formats the percentage of DNS queries in one outcome. */
export function queryShare(count: number, total: number): string {
  return `${total > 0 ? new Intl.NumberFormat(undefined, { maximumFractionDigits: 1 }).format((100 * count) / total) : '0'} %`;
}

/** Formats a UTC chart bucket in the viewer's local time. */
export function bucketLabel(ms: number | string, compact = false): string {
  const date = new Date(ms);
  return Number.isFinite(date.getTime())
    ? date.toLocaleString(undefined, {
        month: 'short',
        day: 'numeric',
        hour: 'numeric',
        minute: '2-digit',
        ...(compact ? {} : { timeZoneName: 'short' }),
      })
    : '';
}
