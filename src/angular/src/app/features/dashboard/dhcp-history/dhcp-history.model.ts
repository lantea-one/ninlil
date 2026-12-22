import {
  DhcpStatisticsMode,
  DhcpStatisticsScope,
  DhcpStatisticsSummary,
  InternetProtocolVersionEnum,
} from '../../../api-client-legacy';

/** Selects protocols with a local engine or relay. */
export function enabledProtocols(summary: DhcpStatisticsSummary): InternetProtocolVersionEnum[] {
  return [InternetProtocolVersionEnum.Ipv4, InternetProtocolVersionEnum.Ipv6].filter(
    (protocol) => dhcpMode(summary, protocol) !== DhcpStatisticsMode.Off,
  );
}

/** Identifies a heavily utilized pool using the server's occupied-slot ratio. */
export function busyPool(scope: DhcpStatisticsScope): boolean {
  return (scope.utilizationPercent ?? 0) >= 90;
}

/** Uses the listener's configured mode to select local or relayed traffic. */
export function dhcpMode(
  summary: DhcpStatisticsSummary,
  protocol: InternetProtocolVersionEnum,
): DhcpStatisticsMode {
  return (
    (protocol === InternetProtocolVersionEnum.Ipv4 ? summary.dhcpv4Mode : summary.dhcpv6Mode) ??
    DhcpStatisticsMode.Off
  );
}

/** Expands special type keys without changing the protocol's message names. */
export function messageLabel(key: string): string {
  switch (key) {
    case 'NONE':
      return 'No reply';
    case 'INFORMATIONREQUEST':
      return 'INFORMATION-REQUEST';
    default:
      return key;
  }
}

/** Uses exclusive in-range percentages for the bar and keeps API counts as context. */
export function poolSegments(scope: DhcpStatisticsScope) {
  const parts = [
    {
      label: 'Leased',
      tone: 'bg-primary',
      percent: scope.leasedPercent ?? 0,
      count: scope.leasedCount ?? 0,
    },
    {
      label: 'Offered',
      tone: 'bg-info',
      percent: scope.offeredPercent ?? 0,
      count: scope.offeredCount ?? 0,
    },
    {
      label: 'Reserved',
      tone: 'bg-success',
      percent: scope.reservedPercent ?? 0,
      count: scope.reservedCount ?? 0,
    },
  ];
  const other = scope.otherOccupiedPercent ?? 0;
  return [
    ...parts,
    ...(other > 0
      ? [{ label: 'Other occupied', tone: 'bg-danger', percent: other, count: null }]
      : []),
    {
      label: 'Available',
      tone: 'bg-body-secondary',
      percent:
        Number(scope.totalSlots ?? '0') > 0
          ? Math.max(0, 100 - (scope.utilizationPercent ?? 0))
          : 0,
      count: scope.availableSlots ?? '0',
    },
  ];
}
