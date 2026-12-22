import { DnsStatisticsTopKind, StatisticsCount } from '../../../api-client-legacy';

/** Builds the filters for a query log drill-down. */
export function queryLogParams(
  kind: DnsStatisticsTopKind,
  key: string,
): Record<string, string> | null {
  if (!key || key === ':other:') return null;
  if (kind === DnsStatisticsTopKind.Client) return { clientAddress: key };
  if (kind === DnsStatisticsTopKind.BlockedDomain) return { name: key, blocked: 'true' };
  return { name: key };
}

/** Groups the small slices while preserving the total number of answers. */
export function foldSmallSlices(rows: StatisticsCount[]): StatisticsCount[] {
  const total = rows.reduce((sum, row) => sum + (row.count ?? 0), 0);
  let other = 0;
  const slices = rows.filter((row) => {
    const count = row.count ?? 0;
    if (count > 0 && count * 50 >= total && row.key !== 'Other') return true;
    other += count;
    return false;
  });
  return other ? [...slices, { key: 'Other', count: other }] : slices;
}

/** Keeps the start of each name visible while giving small charts room to draw the bars. */
export function compactRankLabel(label: string, chartWidth: number): string {
  const limit = Math.max(6, Math.min(23, Math.floor(chartWidth / 22)));
  return label.length <= limit ? label : label.slice(0, limit - 1) + '…';
}
