import { DnsStatisticsTopKind } from '../../../api-client-legacy';
import { compactRankLabel, foldSmallSlices, queryLogParams } from './breakdown.model';

describe('DNS traffic breakdown', () => {
  it('retains distinct beginnings of domain names in a narrow bar chart', () => {
    expect(compactRankLabel('files.office.example.test', 260)).toBe('files.offi…');
    expect(compactRankLabel('mail.office.example.test', 260)).toBe('mail.offic…');
  });

  it('links a blocked domain to its blocked query log entries', () => {
    expect(queryLogParams(DnsStatisticsTopKind.BlockedDomain, 'example.com')).toEqual({
      name: 'example.com',
      blocked: 'true',
    });
  });

  it('does not link the rollup overflow bucket to the query log', () => {
    expect(queryLogParams(DnsStatisticsTopKind.Domain, ':other:')).toBeNull();
  });

  it('groups a slice under two percent under Other', () => {
    expect(
      foldSmallSlices([
        { key: 'A', count: 99 },
        { key: 'MX', count: 1 },
      ]),
    ).toEqual([
      { key: 'A', count: 99 },
      { key: 'Other', count: 1 },
    ]);
    expect(
      foldSmallSlices([
        { key: 'A', count: 97 },
        { key: 'MX', count: 3 },
      ]),
    ).toEqual([
      { key: 'A', count: 97 },
      { key: 'MX', count: 3 },
    ]);
  });
});
