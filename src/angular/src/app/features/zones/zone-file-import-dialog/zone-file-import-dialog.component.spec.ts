import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { ZoneFileImportMode, ZonesService } from '../../../api-client-legacy';
import { AuthService } from '../../../core/auth/auth.service';
import { ZoneFileImportDialogComponent } from './zone-file-import-dialog.component';

/** Exercises preview and apply with the generated zone API behind spies. */
describe('ZoneFileImportDialogComponent', () => {
  const text = '$ORIGIN example.test.\nwww 60 IN A 192.0.2.1';
  const preview = {
    origin: 'example.test',
    added: 1,
    removed: 2,
    unchanged: 3,
    dryRun: true,
    warnings: ['Managed records were retained.'],
  };
  let zones: { apiZonesIdImportPost: jasmine.Spy; apiZonesImportPost: jasmine.Spy };
  let canWrite: boolean;

  /** Creates the dialog in create mode or points it at a saved zone. */
  function create(zoneId: string | null = 'zone-1') {
    const fixture = TestBed.createComponent(ZoneFileImportDialogComponent);
    fixture.componentRef.setInput('zoneId', zoneId);
    fixture.componentInstance.setText(text);
    fixture.detectChanges();
    return fixture;
  }

  beforeEach(() => {
    canWrite = true;
    zones = jasmine.createSpyObj('ZonesService', ['apiZonesIdImportPost', 'apiZonesImportPost']);
    zones.apiZonesIdImportPost.and.returnValue(of(preview));
    zones.apiZonesImportPost.and.returnValue(of(preview));
    TestBed.configureTestingModule({
      imports: [ZoneFileImportDialogComponent],
      providers: [
        { provide: ZonesService, useValue: zones },
        { provide: AuthService, useValue: { hasPermission: () => canWrite } },
      ],
    });
  });

  it('previews the requested replacement and shows counts and warnings before applying', async () => {
    const fixture = create();
    const component = fixture.componentInstance;
    component.setMode(ZoneFileImportMode.Replace);
    const applied = jasmine.createSpy('imported');
    component.imported.subscribe(applied);

    await component.submit(false);
    expect(zones.apiZonesIdImportPost).not.toHaveBeenCalled();

    await component.submit(true);
    fixture.detectChanges();
    expect(zones.apiZonesIdImportPost).toHaveBeenCalledOnceWith({
      id: 'zone-1',
      zoneFileImportRequest: {
        text,
        origin: undefined,
        mode: ZoneFileImportMode.Replace,
        dryRun: true,
      },
    });
    expect(fixture.nativeElement.querySelector('#zone-file-preview')?.textContent).toContain(
      '1 added, 2 removed, 3 unchanged.',
    );
    expect(fixture.nativeElement.querySelector('#zone-file-preview')?.textContent).toContain(
      'Managed records were retained.',
    );

    const saved = { ...preview, zoneId: 'zone-1', dryRun: false };
    zones.apiZonesIdImportPost.and.returnValue(of(saved));
    await component.submit(false);
    expect(zones.apiZonesIdImportPost.calls.mostRecent().args[0]).toEqual({
      id: 'zone-1',
      zoneFileImportRequest: {
        text,
        origin: undefined,
        mode: ZoneFileImportMode.Replace,
        dryRun: false,
      },
    });
    expect(applied).toHaveBeenCalledOnceWith(saved);
  });

  it('requires another dry run when the text or mode changes', async () => {
    const component = create().componentInstance;
    await component.submit(true);
    component.setText(text + '\nmail 60 IN A 192.0.2.2');
    await component.submit(false);
    expect(component.result()).toBeNull();
    expect(zones.apiZonesIdImportPost).toHaveBeenCalledTimes(1);

    await component.submit(true);
    component.setMode(ZoneFileImportMode.Replace);
    await component.submit(false);
    expect(component.result()).toBeNull();
    expect(zones.apiZonesIdImportPost).toHaveBeenCalledTimes(2);
  });

  it('uses the create endpoint with the supplied origin', async () => {
    const component = create(null).componentInstance;
    component.setOrigin('example.test.');
    await component.submit(true);
    expect(zones.apiZonesImportPost).toHaveBeenCalledOnceWith({
      zoneFileImportRequest: {
        text,
        origin: 'example.test.',
        mode: ZoneFileImportMode.Merge,
        dryRun: true,
      },
    });
    expect(zones.apiZonesIdImportPost).not.toHaveBeenCalled();
  });

  it('retains a line-numbered error and keeps apply unavailable', async () => {
    const component = create().componentInstance;
    zones.apiZonesIdImportPost.and.returnValue(
      throwError(
        () =>
          new HttpErrorResponse({ status: 400, error: { detail: 'Line 2: invalid DNS name.' } }),
      ),
    );
    await component.submit(true);
    await component.submit(false);
    expect(component.errorMessage()).toContain('Line 2');
    expect(component.result()).toBeNull();
    expect(zones.apiZonesIdImportPost).toHaveBeenCalledTimes(1);
  });

  it('shows server denials and blocks submissions without write permission', async () => {
    const component = create().componentInstance;
    zones.apiZonesIdImportPost.and.returnValue(
      throwError(() => new HttpErrorResponse({ status: 403 })),
    );
    await component.submit(true);
    expect(component.errorMessage()).toContain('403');

    canWrite = false;
    await component.submit(true);
    expect(zones.apiZonesIdImportPost).toHaveBeenCalledTimes(1);
  });

  it('uses selected file text and invalidates the active preview', async () => {
    const fixture = create();
    const component = fixture.componentInstance;
    await component.submit(true);
    const upload: HTMLInputElement = fixture.nativeElement.querySelector('#zone-file-upload');
    const files = new DataTransfer();
    files.items.add(new File(['ns 60 IN A 192.0.2.2'], 'example.dns'));
    upload.files = files.files;
    await component.readFile(upload);

    expect(component.text()).toBe('ns 60 IN A 192.0.2.2');
    expect(component.result()).toBeNull();
  });
});
