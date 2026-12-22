import { DnsUpstreamStatistics } from '../../../api-client-legacy';

/** Orders upstreams for the chart legend and its table. */
export function upstreamRows(rows: DnsUpstreamStatistics[]): DnsUpstreamStatistics[] {
  return [...rows].sort((a, b) => (a.name ?? '').localeCompare(b.name ?? ''));
}
