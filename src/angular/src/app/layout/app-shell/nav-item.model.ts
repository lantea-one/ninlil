import { SETTINGS_TAB_PERMISSIONS } from '../../features/settings/settings-shell/settings-nav';

/**
 * This interface describes one entry in the app shell's side navigation.
 */
export interface NavItem {
  /** The label shown in the nav. */
  label: string;

  /** The route path (relative to the shell) this item navigates to. */
  path: string;

  /** The `@coreui/icons` icon name (registered in `core/icons/core-ui-icons.ts`) shown alongside the label. */
  icon: string;

  /**
   * The permission (`resource:action`, as in the backend's `[RequirePermission("...")]`) needed
   * to see this item. A list means any one of them will do; `null` means any signed-in user. The
   * route in `app.routes.ts` must have a guard with the same permission.
   */
  permission: string | readonly string[] | null;
}

/**
 * This constant names the icon of the sidebar brand (the site logo's fallback). No nav item may
 * use it, so the brand and a menu entry are never told apart by their label alone.
 */
export const BRAND_ICON = 'cilLan';

/**
 * This constant lists the sidebar's nav items, in display order. Each permission is the read
 * permission of the controller behind the page. Icon names are `@coreui/icons` names and must be
 * registered in `core/icons/core-ui-icons.ts`.
 */
export const NAV_ITEMS: readonly NavItem[] = [
  { label: 'Dashboard', path: 'dashboard', icon: 'cilSpeedometer', permission: null },
  { label: 'Zones', path: 'zones', icon: 'cilGlobeAlt', permission: 'zones:read' },
  {
    label: 'DNS Rewrites',
    path: 'dns-rewrites',
    icon: 'cilSwapHorizontal',
    permission: 'dnsrewrites:read',
  },
  { label: 'TSIG Keys', path: 'tsig-keys', icon: 'cilLockLocked', permission: 'tsigkeys:read' },
  { label: 'Cluster', path: 'cluster', icon: 'cilSitemap', permission: 'clusternodes:read' },
  {
    label: 'Cloud Credentials',
    path: 'cloud-provider-credentials',
    icon: 'cilCloud',
    permission: 'cloudprovidercredentials:read',
  },
  {
    label: 'Filter Lists',
    path: 'filter-lists',
    icon: 'cilBan',
    permission: 'filterlists:read',
  },
  {
    label: 'Test a Domain',
    path: 'filter-check',
    icon: 'cilSearch',
    permission: 'filterlists:read',
  },
  {
    label: 'DNS Lookup',
    path: 'dns-lookup',
    icon: 'cilCompass',
    permission: 'dnslookup:manage',
  },
  {
    label: 'Clients',
    path: 'clients',
    icon: 'cilContact',
    permission: 'clients:read',
  },
  {
    label: 'Static Address Mappings',
    path: 'client-static-address-mappings',
    icon: 'cilAddressBook',
    permission: 'clients:read',
  },
  {
    label: 'Client Groups',
    path: 'client-groups',
    icon: 'cilGroup',
    permission: 'clientgroups:read',
  },
  {
    label: 'DHCP Services',
    path: 'dhcp-services',
    icon: 'cilRouter',
    permission: 'dhcpservices:read',
  },
  {
    label: 'DHCP Scopes',
    path: 'dhcp-scopes',
    icon: 'cilDevices',
    permission: 'dhcpscopes:read',
  },
  {
    label: 'DHCP Tag Rules',
    path: 'dhcp-tag-rules',
    icon: 'cilTags',
    permission: 'dhcptagrules:read',
  },
  {
    label: 'DHCP Leases',
    path: 'dhcp-leases',
    icon: 'cilClock',
    permission: 'dhcpleases:read',
  },
  {
    label: 'Forwarders',
    path: 'forwarders',
    icon: 'cilShareAll',
    permission: 'forwarders:read',
  },
  {
    label: 'Access Control Rules',
    path: 'access-control-rules',
    icon: 'cilCheckCircle',
    permission: 'accesscontrol:read',
  },
  { label: 'Query Log', path: 'query-log', icon: 'cilHistory', permission: 'querylog:read' },
  {
    label: 'Admin Audit Log',
    path: 'logs/audit',
    icon: 'cilListRich',
    permission: 'auditlog:read',
  },
  {
    label: 'Server Log',
    path: 'logs/server',
    icon: 'cilScreenDesktop',
    permission: 'serverlog:read',
  },
  {
    label: 'Notifications',
    path: 'notification-channels',
    icon: 'cilLink',
    permission: 'notifications:read',
  },
  {
    label: 'Presets & Settings',
    path: 'settings',
    icon: 'cilSettings',
    permission: SETTINGS_TAB_PERMISSIONS,
  },
  { label: 'Users', path: 'users', icon: 'cilUser', permission: 'users:read' },
  { label: 'Roles', path: 'roles', icon: 'cilShieldAlt', permission: 'roles:read' },
  { label: 'API Tokens', path: 'api-tokens', icon: 'cilLockUnlocked', permission: null },
  {
    label: 'Backup & Restore',
    path: 'backup',
    icon: 'cilCloudDownload',
    permission: 'backup:read',
  },
  { label: 'Services', path: 'services', icon: 'cilCog', permission: 'services:read' },
] as const;

/**
 * This function returns the icon of the nav item with the given route path. A page that stands
 * for a menu entry (the Dashboard's At a Glance tiles) calls it, so the tile and the entry cannot
 * drift apart. It throws for a path that is not a nav item, which a spec catches.
 */
export function navItemIcon(path: string): string {
  const item = NAV_ITEMS.find((candidate) => candidate.path === path);

  if (!item) {
    throw new Error(`No nav item has the path "${path}".`);
  }

  return item.icon;
}
