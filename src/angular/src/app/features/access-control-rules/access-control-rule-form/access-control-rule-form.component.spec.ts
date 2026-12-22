import type { Mock } from 'vitest';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import { HttpErrorResponse } from '@angular/common/http';
import { DnsAccessControlRulesService } from '../../../api-client';
import { NotificationService } from '../../../shared/notification/notification.service';
import { AccessControlRuleFormComponent } from './access-control-rule-form.component';

function flushMicrotasks(): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, 0));
}

/**
 * These tests cover the rule form: create and edit modes, turning the two checkboxes into the
 * capabilities array and back, saving and errors. TestBed with a spy-backed
 * `DnsAccessControlRulesService` and a stubbed route.
 */
describe('AccessControlRuleFormComponent', () => {
  let apiSpy: {
    apiAccessControlRulesIdGet: Mock;
    apiAccessControlRulesPost: Mock;
    apiAccessControlRulesIdPut: Mock;
  };
  let notificationSpy: { success: Mock; error: Mock };
  let navigateSpy: Mock;

  async function createComponent(ruleId: string | null, configureApis?: () => void) {
    apiSpy = {
      apiAccessControlRulesIdGet: vi.fn(),
      apiAccessControlRulesPost: vi.fn(),
      apiAccessControlRulesIdPut: vi.fn(),
    };
    notificationSpy = { success: vi.fn(), error: vi.fn() };

    configureApis?.();

    await TestBed.configureTestingModule({
      imports: [AccessControlRuleFormComponent],
      providers: [
        provideRouter([]),
        { provide: DnsAccessControlRulesService, useValue: apiSpy },
        { provide: NotificationService, useValue: notificationSpy },
        {
          provide: ActivatedRoute,
          useValue: { snapshot: { paramMap: convertToParamMap(ruleId ? { id: ruleId } : {}) } },
        },
      ],
    }).compileComponents();

    navigateSpy = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);

    const fixture = TestBed.createComponent(AccessControlRuleFormComponent);
    fixture.detectChanges();
    await flushMicrotasks();
    fixture.detectChanges();
    return fixture;
  }

  it('create mode: does not load any rule', async () => {
    const fixture = await createComponent(null);

    expect(fixture.componentInstance.isEditMode).toBe(false);
    expect(apiSpy.apiAccessControlRulesIdGet).not.toHaveBeenCalled();
  });

  it('edit mode: loads the existing rule and expands its capabilities array back into the two checkboxes', async () => {
    const fixture = await createComponent('rule-1', () => {
      apiSpy.apiAccessControlRulesIdGet.mockReturnValue(
        of({
          id: 'rule-1',
          name: 'Trusted LAN',
          cidr: '192.168.1.0/24',
          capabilities: ['RecursionAccess'],
          isDisabled: false,
        }),
      );
    });

    expect(fixture.componentInstance.form.controls.name.value).toBe('Trusted LAN');
    expect(fixture.componentInstance.form.controls.cidr.value).toBe('192.168.1.0/24');
    expect(fixture.componentInstance.form.controls.grantsRecursionAccess.value).toBe(true);
    expect(fixture.componentInstance.form.controls.grantsRateLimitBypass.value).toBe(false);
  });

  it('save() in create mode collapses both checkboxes into the capabilities array and POSTs it', async () => {
    const fixture = await createComponent(null, () => {
      apiSpy.apiAccessControlRulesPost.mockReturnValue(of({ id: 'new-rule' }));
    });
    fixture.componentInstance.form.patchValue({
      name: 'Trusted LAN',
      cidr: '192.168.1.0/24',
      grantsRecursionAccess: true,
      grantsRateLimitBypass: true,
    });

    await fixture.componentInstance.save();

    expect(apiSpy.apiAccessControlRulesPost).toHaveBeenCalledWith({
      body: {
        name: 'Trusted LAN',
        cidr: '192.168.1.0/24',
        capabilities: ['RecursionAccess', 'RateLimitBypass'],
        isDisabled: false,
      },
    });
    expect(navigateSpy).toHaveBeenCalledWith(['/access-control-rules']);
  });

  it('save() with neither checkbox checked sends an empty capabilities array', async () => {
    const fixture = await createComponent(null, () => {
      apiSpy.apiAccessControlRulesPost.mockReturnValue(of({ id: 'new-rule' }));
    });
    fixture.componentInstance.form.patchValue({ name: 'Nothing granted', cidr: '10.0.0.0/8' });

    await fixture.componentInstance.save();

    expect(apiSpy.apiAccessControlRulesPost).toHaveBeenCalledWith({
      body: {
        name: 'Nothing granted',
        cidr: '10.0.0.0/8',
        capabilities: [],
        isDisabled: false,
      },
    });
  });

  it('save() in edit mode PUTs the built request', async () => {
    const fixture = await createComponent('rule-1', () => {
      apiSpy.apiAccessControlRulesIdGet.mockReturnValue(
        of({
          id: 'rule-1',
          name: 'Trusted LAN',
          cidr: '192.168.1.0/24',
          capabilities: ['RateLimitBypass'],
          isDisabled: false,
        }),
      );
      apiSpy.apiAccessControlRulesIdPut.mockReturnValue(of(undefined));
    });

    await fixture.componentInstance.save();

    expect(apiSpy.apiAccessControlRulesIdPut).toHaveBeenCalledWith({
      id: 'rule-1',
      body: {
        name: 'Trusted LAN',
        cidr: '192.168.1.0/24',
        capabilities: ['RateLimitBypass'],
        isDisabled: false,
      },
    });
    expect(navigateSpy).toHaveBeenCalledWith(['/access-control-rules']);
  });

  it('shows an error message and does not navigate when saving fails', async () => {
    const fixture = await createComponent(null, () => {
      apiSpy.apiAccessControlRulesPost.mockReturnValue(
        throwError(
          () =>
            new HttpErrorResponse({ status: 400, error: "'10.0.0.0/33' is not a valid network." }),
        ),
      );
    });
    fixture.componentInstance.form.patchValue({ name: 'Bad', cidr: '10.0.0.0/33' });

    await fixture.componentInstance.save();

    expect(fixture.componentInstance.errorMessage()).toBe("'10.0.0.0/33' is not a valid network.");
    expect(navigateSpy).not.toHaveBeenCalled();
  });

  it('save() does nothing while the form is invalid', async () => {
    const fixture = await createComponent(null);
    fixture.componentInstance.form.patchValue({ name: '', cidr: '' });

    await fixture.componentInstance.save();

    expect(apiSpy.apiAccessControlRulesPost).not.toHaveBeenCalled();
  });
});
