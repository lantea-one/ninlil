import { upstreamRows } from './upstream.model';

describe('Upstream latency', () => {
  it('keeps two upstreams in name order for the chart and its table', () => {
    expect(upstreamRows([{ name: 'west' }, { name: 'east' }])).toEqual([
      { name: 'east' },
      { name: 'west' },
    ]);
  });
});
