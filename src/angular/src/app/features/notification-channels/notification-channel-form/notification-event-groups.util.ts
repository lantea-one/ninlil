/** Display details for an event offered by the notification channel catalog. */
interface NotificationEventOption {
  name: string;
  label: string;
  description?: string;
}

/** A set of event choices presented together by the channel form. */
interface NotificationEventGroup {
  label: string;
  options: NotificationEventOption[];
}

/** Groups the server catalog for display while preserving event names for channel writes. */
export function groupNotificationEvents(eventNames: readonly string[]): NotificationEventGroup[] {
  const available = new Set(eventNames);
  const groups: NotificationEventGroup[] = [
    {
      label: 'Devices',
      options: [
        {
          name: 'ClientDiscovered',
          label: 'Device discovered',
          description: 'Ninlil finds a new device after establishing its initial inventory.',
        },
        {
          name: 'ClientWentOffline',
          label: 'Device went offline',
          description: 'A favourite has no recent sightings.',
        },
        {
          name: 'ClientCameOnline',
          label: 'Device came back online',
          description: 'Ninlil sees an offline favourite again.',
        },
        {
          name: 'ClientAddressChanged',
          label: 'Device address changed',
          description: 'Ninlil records a different IP address for a favourite.',
        },
      ],
    },
    {
      label: 'DHCP',
      options: [
        {
          name: 'DhcpLeaseChanged',
          label: 'DHCP lease changed',
          description: 'A lease is granted, renewed, released, declined or expires.',
        },
      ],
    },
  ];

  for (const group of groups) {
    group.options = group.options.filter((option) => available.delete(option.name));
  }

  groups.push({
    label: 'Other events',
    options: Array.from(available, (name) => ({ name, label: name })),
  });
  return groups.filter((group) => group.options.length > 0);
}
