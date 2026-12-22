import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { HostsFilesSettingsService } from '../../../api-client-legacy';
import { AuthService } from '../../../core/auth/auth.service';
import { NotificationService } from '../../../shared/notification/notification.service';
import { HostsFilesSettingsComponent } from './hosts-files-settings.component';

/** Exercises the Hosts Files form and status with a spy for the generated settings client. */
describe('HostsFilesSettingsComponent', () => {
  let api: {
    apiHostsFilesSettingsGet: jasmine.Spy;
    apiHostsFilesSettingsPatch: jasmine.Spy;
    apiHostsFilesSettingsStatusGet: jasmine.Spy;
  };
  let notification: jasmine.SpyObj<NotificationService>;

  /** Opens the settings page with known paths and a distinct scope for write permission. */
  async function render(canWrite = true) {
    api = jasmine.createSpyObj('HostsFilesSettingsService', [
      'apiHostsFilesSettingsGet',
      'apiHostsFilesSettingsPatch',
      'apiHostsFilesSettingsStatusGet',
    ]);
    api.apiHostsFilesSettingsGet.and.returnValue(
      of({
        paths: ['/etc/hosts', '/srv/hosts.d'],
        expandDomain: 'home.example',
        timeToLiveSeconds: 60,
        pollInterval: '00:00:30',
      }),
    );
    api.apiHostsFilesSettingsStatusGet.and.returnValue(
      of([
        {
          path: '/srv/hosts.d',
          kind: 'Directory',
          entriesLoaded: 0,
          invalidLines: 0,
          lastError: 'Directory cannot be read.',
        },
      ]),
    );
    api.apiHostsFilesSettingsPatch.and.returnValue(of({ note: 'Changes reload automatically.' }));
    notification = jasmine.createSpyObj('NotificationService', ['success']);

    await TestBed.configureTestingModule({
      imports: [HostsFilesSettingsComponent],
      providers: [
        { provide: AuthService, useValue: { hasPermission: () => canWrite } },
        { provide: HostsFilesSettingsService, useValue: api },
        { provide: NotificationService, useValue: notification },
      ],
    }).compileComponents();

    const fixture = TestBed.createComponent(HostsFilesSettingsComponent);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    return fixture;
  }

  it('saves the new path order and refreshes the loader status', async () => {
    const fixture = await render();
    const page: HTMLElement = fixture.nativeElement;
    const move = page.querySelector<HTMLButtonElement>('button[aria-label="Move path 2 up"]');
    expect(move).not.toBeNull();
    expect(fixture.componentInstance.hasUnsavedSettings()).toBeFalse();
    move?.click();
    expect(fixture.componentInstance.hasUnsavedSettings()).toBeTrue();
    await fixture.componentInstance.save();
    expect(fixture.componentInstance.hasUnsavedSettings()).toBeFalse();

    expect(api.apiHostsFilesSettingsPatch).toHaveBeenCalledOnceWith({
      hostsFilesSettingsPatchRequest: { paths: ['/srv/hosts.d', '/etc/hosts'] },
    });
    expect(api.apiHostsFilesSettingsStatusGet).toHaveBeenCalledTimes(2);
    expect(notification.success).toHaveBeenCalledWith('Changes reload automatically.');
  });

  it('writes an empty list when all paths are removed', async () => {
    const fixture = await render();
    const component = fixture.componentInstance;
    component.removePath(1);
    component.removePath(0);
    await component.save();
    expect(api.apiHostsFilesSettingsPatch).toHaveBeenCalledOnceWith({
      hostsFilesSettingsPatchRequest: { paths: [] },
    });
  });

  it('shows the failed directory and its error in the same status row', async () => {
    const fixture = await render();
    const page: HTMLElement = fixture.nativeElement;
    const row = page.querySelector('tbody tr');
    expect(row?.textContent).toContain('/srv/hosts.d');
    expect(row?.textContent).toContain('Directory');
    expect(row?.textContent).toContain('Directory cannot be read.');
  });

  it('lets a read-only operator inspect settings and status without editing', async () => {
    const fixture = await render(false);
    const page: HTMLElement = fixture.nativeElement;
    expect(page.querySelector<HTMLInputElement>('#hosts-files-path-0')?.readOnly).toBeTrue();
    expect(page.querySelector('button[type="submit"]')).toBeNull();
    expect(page.querySelector('tbody tr')).not.toBeNull();
    fixture.componentInstance.form.controls.timeToLiveSeconds.setValue(30);
    await fixture.componentInstance.save();
    expect(api.apiHostsFilesSettingsPatch).not.toHaveBeenCalled();
  });

  it('prevents a relative path and an out-of-range poll interval from being saved', async () => {
    const fixture = await render();
    const component = fixture.componentInstance;
    component.addPath('relative/hosts');
    expect(component.paths.at(2).invalid).toBeTrue();
    component.form.controls.pollInterval.setValue('1.00:00:01');
    expect(component.form.controls.pollInterval.invalid).toBeTrue();
    await component.save();
    expect(api.apiHostsFilesSettingsPatch).not.toHaveBeenCalled();
  });

  it('shows a permission error from a save attempt and preserves edits', async () => {
    const fixture = await render();
    const component = fixture.componentInstance;
    api.apiHostsFilesSettingsPatch.and.returnValue(
      throwError(
        () => new HttpErrorResponse({ status: 403, error: { detail: 'Permission denied.' } }),
      ),
    );
    component.form.controls.timeToLiveSeconds.setValue(120);
    await component.save();
    expect(component.errorMessage()).toContain('Permission denied.');
    expect(component.form.controls.timeToLiveSeconds.value).toBe(120);
  });
});
