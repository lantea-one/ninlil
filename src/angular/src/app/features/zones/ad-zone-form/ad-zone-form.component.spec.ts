import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import { ZoneTemplatesService } from '../../../api-client-legacy';
import { NotificationService } from '../../../shared/notification/notification.service';
import { AdZoneFormComponent } from './ad-zone-form.component';

/** Exercises the template form through its controls and asserts the generated API calls. */
describe('AdZoneFormComponent', () => {
  let post: jasmine.Spy;
  let navigate: jasmine.Spy;

  /** Creates the form with domain and realm entered, plus a spy for the template endpoint. */
  async function createComponent() {
    post = jasmine
      .createSpy('apiZonesTemplatesActiveDirectoryPost')
      .and.returnValue(of({ domainZoneId: 'new-domain', msdcsZoneId: 'new-locator-zone' }));
    await TestBed.configureTestingModule({
      imports: [AdZoneFormComponent],
      providers: [
        provideRouter([]),
        { provide: ZoneTemplatesService, useValue: { apiZonesTemplatesActiveDirectoryPost: post } },
        { provide: NotificationService, useValue: { success: jasmine.createSpy('success') } },
      ],
    }).compileComponents();

    navigate = spyOn(TestBed.inject(Router), 'navigate').and.resolveTo(true);
    const fixture = TestBed.createComponent(AdZoneFormComponent);
    fixture.detectChanges();
    const element: HTMLElement = fixture.nativeElement;
    enterText(element, 'ad-domain', 'corp.example');
    enterText(element, 'ad-realm', 'CORP.EXAMPLE');
    fixture.detectChanges();
    return fixture;
  }

  /** Enters a value through its reactive form directive as a browser user would. */
  function enterText(root: HTMLElement, id: string, value: string): void {
    const field = root.querySelector<HTMLInputElement>(`#${id}`)!;
    field.value = value;
    field.dispatchEvent(new Event('input'));
  }

  it('creates the zone pair without a locator flag or controller list by default', async () => {
    const fixture = await createComponent();
    const element: HTMLElement = fixture.nativeElement;
    expect(element.querySelector<HTMLInputElement>('#ad-add-locators')?.checked).toBeFalse();

    await fixture.componentInstance.save();

    expect(post).toHaveBeenCalledOnceWith({
      activeDirectoryZoneTemplateRequest: { domain: 'corp.example', realm: 'CORP.EXAMPLE' },
    });
    expect(navigate).toHaveBeenCalledOnceWith(['/zones', 'new-domain', 'records']);
  });

  it('requires and sends controller targets when locator records are selected', async () => {
    const fixture = await createComponent();
    const element: HTMLElement = fixture.nativeElement;
    element.querySelector<HTMLInputElement>('#ad-add-locators')!.click();
    fixture.detectChanges();
    await fixture.componentInstance.save();
    expect(post).not.toHaveBeenCalled();

    enterText(element, 'ad-controller-host-0', 'dc1.corp.example');
    enterText(element, 'ad-controller-addresses-0', '192.0.2.10\n\n 2001:db8::10 ');
    await fixture.componentInstance.save();

    expect(post).toHaveBeenCalledOnceWith({
      activeDirectoryZoneTemplateRequest: {
        domain: 'corp.example',
        realm: 'CORP.EXAMPLE',
        addLocatorRecords: true,
        domainControllers: [
          { hostName: 'dc1.corp.example', addresses: ['192.0.2.10', '2001:db8::10'] },
        ],
      },
    });
  });

  it('omits locator inputs after the checkbox is cleared', async () => {
    const fixture = await createComponent();
    const element: HTMLElement = fixture.nativeElement;
    const checkbox = element.querySelector<HTMLInputElement>('#ad-add-locators')!;
    checkbox.click();
    fixture.detectChanges();
    enterText(element, 'ad-controller-host-0', 'dc1.corp.example');
    checkbox.click();

    await fixture.componentInstance.save();

    expect(post).toHaveBeenCalledOnceWith({
      activeDirectoryZoneTemplateRequest: { domain: 'corp.example', realm: 'CORP.EXAMPLE' },
    });
  });

  it('shows a zone conflict and keeps the form open with the entered values', async () => {
    const fixture = await createComponent();
    post.and.returnValue(
      throwError(
        () =>
          new HttpErrorResponse({
            status: 409,
            error: { detail: "A zone named '_msdcs.corp.example' already exists." },
          }),
      ),
    );

    await fixture.componentInstance.save();
    fixture.detectChanges();

    const element: HTMLElement = fixture.nativeElement;
    expect(element.querySelector('[role="alert"]')?.textContent).toContain(
      "A zone named '_msdcs.corp.example' already exists.",
    );
    expect(element.querySelector<HTMLInputElement>('#ad-domain')?.value).toBe('corp.example');
    expect(navigate).not.toHaveBeenCalled();
  });
});
