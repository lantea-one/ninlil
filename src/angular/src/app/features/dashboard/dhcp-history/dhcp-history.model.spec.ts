import { DhcpStatisticsMode } from '../../../api-client';
import { busyPool, enabledProtocols } from './dhcp-history.model';

describe('DHCP history', () => {
  it('hides the section when both protocols are off', () => {
    expect(
      enabledProtocols({ dhcpv4Mode: DhcpStatisticsMode.Off, dhcpv6Mode: DhcpStatisticsMode.Off }),
    ).toEqual([]);
  });

  it('marks a pool at 90 percent utilization', () => {
    expect(busyPool({ totalSlots: '100', utilizationPercent: 90 })).toBe(true);
  });
});
