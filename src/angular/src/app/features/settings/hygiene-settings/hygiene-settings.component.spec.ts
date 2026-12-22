import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { HygieneSettingsDetail, HygieneSettingsService } from '../../../api-client-legacy';
import { AuthService } from '../../../core/auth/auth.service';
import { NotificationService } from '../../../shared/notification/notification.service';
import { HygieneSettingsComponent } from './hygiene-settings.component';

/** Supplies the effective settings that the console reads from the server. */
const defaults: HygieneSettingsDetail = {
  answerPrivateReverseLocally: true,
  keepSingleLabelNamesLocal: true,
  rebindProtection: false,
  localDomain: '',
  localDomainZoneFound: false,
  rebindProtectionExemptDomains: [],
};

/** Exercises the home network page with spy-backed settings and permissions. */
describe('HygieneSettingsComponent', () => {
  let api: { apiHygieneSettingsGet: jasmine.Spy; apiHygieneSettingsPatch: jasmine.Spy };

  /** Loads the page under either a writable or read-only account. */
  async function createComponent(canWrite = true) {
    api = jasmine.createSpyObj('HygieneSettingsService', [
      'apiHygieneSettingsGet',
      'apiHygieneSettingsPatch',
    ]);
    api.apiHygieneSettingsGet.and.returnValue(of(defaults));
    api.apiHygieneSettingsPatch.and.returnValue(of({ note: 'Saved.' }));
    await TestBed.configureTestingModule({
      imports: [HygieneSettingsComponent],
      providers: [
        { provide: HygieneSettingsService, useValue: api },
        { provide: AuthService, useValue: { hasPermission: () => canWrite } },
        {
          provide: NotificationService,
          useValue: jasmine.createSpyObj('NotificationService', ['success']),
        },
      ],
    }).compileComponents();

    const fixture = TestBed.createComponent(HygieneSettingsComponent);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    return fixture;
  }

  it('saves only the rebind switch when the operator turns it on', async () => {
    const fixture = await createComponent();
    fixture.componentInstance.form.controls.rebindProtection.setValue(true);

    await fixture.componentInstance.save();

    expect(api.apiHygieneSettingsPatch).toHaveBeenCalledOnceWith({
      body: { rebindProtection: true },
    });
  });

  it('saves the local domain and warns when it has no hosted zone', async () => {
    const fixture = await createComponent();
    api.apiHygieneSettingsGet.and.returnValues(
      of(defaults),
      of({ ...defaults, localDomain: 'lan', localDomainZoneFound: false }),
    );
    fixture.componentInstance.form.controls.localDomain.setValue('lan');

    await fixture.componentInstance.save();
    fixture.detectChanges();

    expect(api.apiHygieneSettingsPatch).toHaveBeenCalledOnceWith({ body: { localDomain: 'lan' } });
    const warning: HTMLElement | null = fixture.nativeElement.querySelector(
      '#hygiene-local-domain-warning',
    );
    expect(warning?.textContent).toContain('does not host a zone');
  });

  it('saves one exempt domain per line as a JSON array', async () => {
    const fixture = await createComponent();
    fixture.componentInstance.form.controls.rebindProtectionExemptDomains.setValue(
      ' home.example \n\nprivate.example\n',
    );

    await fixture.componentInstance.save();

    expect(api.apiHygieneSettingsPatch).toHaveBeenCalledOnceWith({
      body: { rebindProtectionExemptDomains: ['home.example', 'private.example'] },
    });
  });

  it('disables edits and blocks saves for a read-only account', async () => {
    const fixture = await createComponent(false);
    fixture.componentInstance.form.controls.rebindProtection.setValue(true);

    await fixture.componentInstance.save();

    expect(fixture.componentInstance.form.disabled).toBeTrue();
    expect(fixture.nativeElement.querySelector('#hygiene-save')).toBeNull();
    expect(api.apiHygieneSettingsPatch).not.toHaveBeenCalled();
  });

  it('reports a forbidden response when the server rejects a save', async () => {
    const fixture = await createComponent();
    api.apiHygieneSettingsPatch.and.returnValue(
      throwError(() => new HttpErrorResponse({ status: 403, error: 'Access denied.' })),
    );
    fixture.componentInstance.form.controls.rebindProtection.setValue(true);

    await fixture.componentInstance.save();

    expect(fixture.componentInstance.errorMessage()).toBe('Access denied.');
  });
});
