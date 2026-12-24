import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import {
  AlertComponent,
  ButtonDirective,
  CardBodyComponent,
  CardComponent,
  CardFooterComponent,
  CardHeaderComponent,
  FormCheckComponent,
  FormCheckInputDirective,
  FormCheckLabelDirective,
  FormControlDirective,
  FormDirective,
  FormLabelDirective,
  SpinnerComponent,
} from '@coreui/angular';
import {
  PermissionsService,
  RoleSummary,
  RolesService,
  UsersService,
  ZoneDetail,
  ZonesService,
} from '../../../api-client';
import { extractErrorMessage } from '../../../shared/http-error/http-error.util';
import { NotificationService } from '../../../shared/notification/notification.service';
import {
  PermissionPickerComponent,
  PermissionToggleEvent,
} from '../../../shared/permission-picker/permission-picker.component';
import { AuthService } from '../../../core/auth/auth.service';
import {
  CoreuiPaginationComponent,
  PageChangeEvent,
} from '../../../shared/coreui-pagination/coreui-pagination.component';
import { DEFAULT_PAGE_SIZE } from '../../../shared/pagination/default-page-size';

/**
 * The page size requested from `GET /api/roles` for the role checkboxes. The checklist has no
 * paging, so it asks for the largest page the backend allows (500).
 */
const MAX_ROLES_PER_PAGE = 500;

/** Matches the limit for an account's allowedZoneIds in the users API. */
const MAX_ZONE_GRANTS = 500;

/**
 * This component is the create and edit page for a user account (`/users/new` and
 * `/users/:id/edit`, `users:write`); edit mode is chosen by the `id` route parameter. It saves with
 * `POST /api/users` or `PUT /api/users/{id}`. The user name and password are create-only: the
 * update request has neither, since a sign-in name is permanent and passwords are reset from the
 * Users page.
 *
 * <p>In edit mode the page also shows role checkboxes and a {@link PermissionPickerComponent} for
 * the user's direct permissions. Each change is saved at once with `POST` or `DELETE` on
 * `/api/users/{id}/roles` or `/api/users/{id}/permissions`, since there is no endpoint to replace
 * them all.
 */
@Component({
  selector: 'app-user-form',
  imports: [
    ReactiveFormsModule,
    RouterLink,
    AlertComponent,
    ButtonDirective,
    CardBodyComponent,
    CardComponent,
    CardFooterComponent,
    CardHeaderComponent,
    FormCheckComponent,
    FormCheckInputDirective,
    FormCheckLabelDirective,
    FormControlDirective,
    FormDirective,
    FormLabelDirective,
    SpinnerComponent,
    PermissionPickerComponent,
    CoreuiPaginationComponent,
  ],
  templateUrl: './user-form.component.html',
  styleUrl: './user-form.component.scss',
})
export class UserFormComponent implements OnInit {
  private readonly route = inject(ActivatedRoute);
  private readonly authService = inject(AuthService);
  private readonly router = inject(Router);
  private readonly usersApi = inject(UsersService);
  private readonly zonesApi = inject(ZonesService);
  private readonly rolesApi = inject(RolesService);
  private readonly permissionsApi = inject(PermissionsService);
  private readonly notification = inject(NotificationService);
  private readonly formBuilder = inject(NonNullableFormBuilder);

  private readonly userId = this.route.snapshot.paramMap.get('id');

  /** Whether this instance is editing an existing user rather than creating a new one. */
  readonly isEditMode = this.userId !== null;

  readonly loading = signal(this.isEditMode);
  readonly submitting = signal(false);
  readonly errorMessage = signal<string | null>(null);

  readonly allRoles = signal<RoleSummary[]>([]);

  /**
   * Whether {@link allRoles} couldn't be loaded (usually no `roles:read`). The role checkboxes
   * are replaced by the account's current role names and a note saying why they can't be changed.
   */
  readonly rolesUnavailable = signal(false);
  readonly assignedRoleNames = signal<string[]>([]);
  readonly togglingRoleName = signal<string | null>(null);

  readonly allPermissions = signal<string[]>([]);
  readonly grantedPermissions = signal<string[]>([]);
  readonly togglingPermission = signal<string | null>(null);

  /** An editor can assign existing zones to another account if it can read zones. */
  readonly canEditZoneAccess = computed(
    () =>
      !this.editingSelf() &&
      this.authService.hasPermission('users:write') &&
      this.authService.hasPermission('zones:read'),
  );

  /** The account cannot change its own restriction. */
  readonly editingSelf = computed(
    () =>
      this.userId !== null &&
      this.authService.claims()?.userId?.toLowerCase() === this.userId.toLowerCase(),
  );

  private initialZoneIds: string[] | null = null;
  private readonly accountLoaded = signal(!this.isEditMode);
  private readonly zoneNames = signal(new Map<string, string>());
  readonly limitZoneAccess = signal(false);
  readonly selectedZoneIds = signal<readonly string[]>([]);
  readonly zonePage = signal<ZoneDetail[]>([]);
  readonly zonePageIndex = signal(0);
  readonly zonePageSize = signal(DEFAULT_PAGE_SIZE);
  readonly zoneCount = signal(0);
  readonly zonesLoading = signal(false);
  readonly zonesError = signal<string | null>(null);
  readonly zoneLimitReached = computed(() => this.selectedZoneIds().length >= MAX_ZONE_GRANTS);

  /** Keep pending grant changes unsaved if the zone picker cannot load its page. */
  readonly zoneChangeBlocked = computed(
    () =>
      this.limitZoneAccess() &&
      (this.zonesLoading() || this.zonesError() !== null) &&
      this.zoneAccessChanged(),
  );

  readonly form = this.formBuilder.group({
    userName: ['', [Validators.required]],
    password: [''],
    displayName: [''],
    email: ['', [Validators.email]],
    isDisabled: [false],
  });

  ngOnInit(): void {
    if (this.isEditMode) {
      this.form.controls.userName.disable();
      void this.loadExistingUser();
      void this.loadRolesAndPermissions();
    } else {
      this.form.controls.password.addValidators(Validators.required);
    }
  }

  /** This method creates the account (`POST`) or updates its profile (`PUT`). */
  async save(): Promise<void> {
    if (this.form.invalid || this.submitting() || this.zoneChangeBlocked()) return;

    this.submitting.set(true);
    this.errorMessage.set(null);

    const value = this.form.getRawValue();
    const zoneAccess =
      this.canEditZoneAccess() && this.accountLoaded() && this.zoneAccessChanged()
        ? { allowedZoneIds: this.limitZoneAccess() ? [...this.selectedZoneIds()] : null }
        : {};

    try {
      if (this.isEditMode && this.userId) {
        await firstValueFrom(
          this.usersApi.apiUsersIdPut({
            id: this.userId,
            body: {
              displayName: value.displayName,
              email: value.email,
              isDisabled: value.isDisabled,
              ...zoneAccess,
            },
          }),
        );
        this.notification.success('Account saved.');
      } else {
        await firstValueFrom(
          this.usersApi.apiUsersPost({
            body: {
              userName: value.userName,
              password: value.password,
              email: value.email,
              displayName: value.displayName,
              ...zoneAccess,
            },
          }),
        );
        this.notification.success('Account created.');
      }
      await this.router.navigate(['/users']);
    } catch (error) {
      this.errorMessage.set(extractErrorMessage(error, 'Could not save this account.'));
    } finally {
      this.submitting.set(false);
    }
  }

  /** Opens the zone selector when an editor enables the account's restriction. */
  changeZoneLimit(event: Event): void {
    if (!this.canEditZoneAccess() || !this.accountLoaded()) return;
    const limited = (event.target as HTMLInputElement).checked;
    this.limitZoneAccess.set(limited);
    if (limited) void this.loadZonePage();
  }

  /** Applies a checkbox change to the account's zone selection. */
  onZoneChecked(id: string, event: Event): void {
    this.setZoneSelected(id, (event.target as HTMLInputElement).checked);
  }

  /** Adds a zone from the current page or removes an ID from the saved selection. */
  setZoneSelected(id: string, selected: boolean): void {
    const current = this.selectedZoneIds();
    if (!this.canEditZoneAccess() || !this.limitZoneAccess()) return;
    if (selected && (current.includes(id) || this.zoneLimitReached())) return;
    this.selectedZoneIds.set(
      selected ? [...current, id] : current.filter((zoneId) => zoneId !== id),
    );
  }

  /** Names selected zones once encountered while paging. An unseen grant remains removable by ID. */
  selectedZoneLabel(id: string): string {
    return this.zoneNames().get(id) ?? id;
  }

  /** Loads one server page without changing the selection if the request fails. */
  async loadZonePage(
    page: PageChangeEvent = { pageIndex: this.zonePageIndex(), pageSize: this.zonePageSize() },
  ): Promise<void> {
    if (!this.canEditZoneAccess() || this.zonesLoading()) return;
    this.zonesLoading.set(true);
    this.zonesError.set(null);
    this.zonePageIndex.set(page.pageIndex);
    this.zonePageSize.set(page.pageSize);
    try {
      const result = await firstValueFrom(
        this.zonesApi.apiZonesGet({ skip: page.pageIndex * page.pageSize, take: page.pageSize }),
      );
      const items = result.items ?? [];
      this.zonePage.set(items);
      this.zoneCount.set(result.totalCount ?? 0);
      this.zoneNames.update((known) => {
        const names = new Map(known);
        for (const zone of items) {
          if (zone.id !== undefined && zone.name) names.set(zone.id, zone.name);
        }
        return names;
      });
    } catch (error) {
      this.zonePage.set([]);
      this.zonesError.set(extractErrorMessage(error, 'Could not load zones. Try again.'));
    } finally {
      this.zonesLoading.set(false);
    }
  }

  private zoneAccessChanged(): boolean {
    const saved = this.initialZoneIds;
    if (!this.limitZoneAccess()) return saved !== null;
    const selected = this.selectedZoneIds();
    return (
      saved === null ||
      saved.length !== selected.length ||
      saved.some((id) => !selected.includes(id))
    );
  }

  /** This method reports whether a role's checkbox is checked. */
  isRoleChecked(roleName: string): boolean {
    return this.assignedRoleNames().includes(roleName);
  }

  /** This method builds the checkbox `id` for a role, replacing characters unsafe in an `id`. */
  roleCheckboxId(roleName: string): string {
    return `role-${roleName.replace(/[^a-zA-Z0-9]+/g, '-')}`;
  }

  /** This method adds or removes one role at once, restoring the checkbox on failure. */
  async onRoleToggled(roleName: string, event: Event): Promise<void> {
    if (!this.userId || this.togglingRoleName()) return;

    const checked = (event.target as HTMLInputElement).checked;
    const previous = this.assignedRoleNames();
    this.assignedRoleNames.set(
      checked ? [...previous, roleName] : previous.filter((name) => name !== roleName),
    );
    this.togglingRoleName.set(roleName);

    try {
      if (checked) {
        await firstValueFrom(
          this.usersApi.apiUsersIdRolesPost({
            id: this.userId,
            body: { roleName },
          }),
        );
      } else {
        await firstValueFrom(
          this.usersApi.apiUsersIdRolesRoleNameDelete({ id: this.userId, roleName }),
        );
      }
      this.notification.success(
        checked ? `Granted role ${roleName}.` : `Revoked role ${roleName}.`,
      );
    } catch (error) {
      this.assignedRoleNames.set(previous);
      this.notification.error(extractErrorMessage(error, 'Could not update this role.'));
    } finally {
      this.togglingRoleName.set(null);
    }
  }

  /** This method grants or revokes one direct permission at once, restoring it on failure. */
  async onPermissionToggled(event: PermissionToggleEvent): Promise<void> {
    if (!this.userId || this.togglingPermission()) return;

    const previous = this.grantedPermissions();
    this.grantedPermissions.set(
      event.checked
        ? [...previous, event.permission]
        : previous.filter((permission) => permission !== event.permission),
    );
    this.togglingPermission.set(event.permission);

    try {
      if (event.checked) {
        await firstValueFrom(
          this.usersApi.apiUsersIdPermissionsPost({
            id: this.userId,
            body: { permission: event.permission },
          }),
        );
      } else {
        await firstValueFrom(
          this.usersApi.apiUsersIdPermissionsDelete({
            id: this.userId,
            body: { permission: event.permission },
          }),
        );
      }
      this.notification.success(
        event.checked ? `Granted ${event.permission}.` : `Revoked ${event.permission}.`,
      );
    } catch (error) {
      this.grantedPermissions.set(previous);
      this.notification.error(extractErrorMessage(error, 'Could not update this permission.'));
    } finally {
      this.togglingPermission.set(null);
    }
  }

  private async loadExistingUser(): Promise<void> {
    if (!this.userId) return;

    try {
      const user = await firstValueFrom(this.usersApi.apiUsersIdGet({ id: this.userId }));

      this.form.patchValue({
        userName: user.userName ?? '',
        displayName: user.displayName ?? '',
        email: user.email ?? '',
        isDisabled: user.isDisabled ?? false,
      });
      this.assignedRoleNames.set(user.roles ?? []);
      this.grantedPermissions.set(user.directPermissions ?? []);
      this.initialZoneIds = user.allowedZoneIds ?? null;
      this.limitZoneAccess.set(this.initialZoneIds !== null);
      this.selectedZoneIds.set(this.initialZoneIds ?? []);
      this.accountLoaded.set(true);
      if (this.initialZoneIds !== null && this.canEditZoneAccess()) {
        void this.loadZonePage();
      }
    } catch (error) {
      this.errorMessage.set(extractErrorMessage(error, 'Could not load this account.'));
    } finally {
      this.loading.set(false);
    }
  }

  /**
   * This method loads the role list and the permission list separately. The role list needs
   * `roles:read`, which a user administrator may lack; then only the role checkboxes are replaced
   * by a note ({@link rolesUnavailable}) and the rest of the form still works.
   */
  private async loadRolesAndPermissions(): Promise<void> {
    await Promise.all([this.loadRoles(), this.loadPermissions()]);
  }

  private async loadRoles(): Promise<void> {
    if (!this.authService.hasPermission('roles:read')) {
      this.rolesUnavailable.set(true);
      return;
    }

    try {
      const rolesPage = await firstValueFrom(
        this.rolesApi.apiRolesGet({ take: MAX_ROLES_PER_PAGE }),
      );
      this.allRoles.set(rolesPage.items ?? []);
    } catch (error) {
      this.rolesUnavailable.set(true);
      this.notification.error(extractErrorMessage(error, 'Could not load the role list.'));
    }
  }

  private async loadPermissions(): Promise<void> {
    try {
      this.allPermissions.set(await firstValueFrom(this.permissionsApi.apiPermissionsGet()));
    } catch (error) {
      this.notification.error(extractErrorMessage(error, 'Could not load the permission list.'));
    }
  }
}
