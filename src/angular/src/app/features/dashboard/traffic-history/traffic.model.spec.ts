import { queryOutcomes, queryShare } from './traffic.model';

describe('DNS traffic statistics', () => {
  it('shows separate allowed, cached and blocked counts', () => {
    expect(queryOutcomes({ total: 10, blocked: 3, cached: 4 })).toEqual({
      allowed: 3,
      cached: 4,
      blocked: 3,
    });
  });
  it('shows 25 percent when one of four queries was blocked', () => {
    expect(queryShare(1, 4)).toBe('25 %');
  });
});
