/**
 * One quick-stat tile on the Dashboard. The count comes from a paged list or a resource
 * summary. A null count displays as a dash when the resource is unavailable.
 */
export interface QuickStat {
  /** The tile label, e.g. `Zones`. */
  label: string;

  /** The `@coreui/icons` icon shown with the count; it must be registered in `core/icons/core-ui-icons.ts`. */
  icon: string;

  /** The total count, or `null` if it could not be fetched. */
  count: number | null;
}

/**
 * This interface describes one row of the Dashboard's "Getting Started" checklist: an onboarding
 * step and whether the server state shows it done. `GettingStartedChecklistService.fetchItems`
 * computes each row; a row whose read permission the user lacks is left out.
 */
export interface GettingStartedItem {
  /** A stable id for `@for` tracking (the card is dismissed as a whole, not per row). */
  id: string;

  /** The row label, e.g. `Add your first zone`. */
  label: string;

  /** Whether the step is done. */
  complete: boolean;

  /** The route the row links to. */
  routerLink: string;
}
