import type { Mock } from 'vitest';
import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { BackupService as BackupApiService } from '../../api-client';
import { AuthService } from '../../core/auth/auth.service';
import { NotificationService } from '../../shared/notification/notification.service';
import { BackupDownloadService } from './backup-download.service';
import { BackupComponent } from './backup.component';

/**
 * These tests cover the Backup page: whether restore is offered, the create form (matching and
 * length checks, no passphrase, the warning, download, errors) and restore (file required,
 * confirmation, summary, errors). TestBed with spies for `AuthService`, `BackupDownloadService`,
 * the backup API and `NotificationService`.
 */
describe('BackupComponent', () => {
  let backupApiSpy: { apiBackupRestorePost: Mock };
  let backupDownloadSpy: { downloadBackup: Mock };
  let authServiceStub: { hasPermission: Mock };
  let notificationSpy: { success: Mock; error: Mock };

  async function createComponent(canRestore: boolean) {
    backupApiSpy = { apiBackupRestorePost: vi.fn() };
    backupDownloadSpy = { downloadBackup: vi.fn() };
    authServiceStub = { hasPermission: vi.fn().mockReturnValue(canRestore) };
    notificationSpy = { success: vi.fn(), error: vi.fn() };

    await TestBed.configureTestingModule({
      imports: [BackupComponent],
      providers: [
        { provide: BackupApiService, useValue: backupApiSpy },
        { provide: BackupDownloadService, useValue: backupDownloadSpy },
        { provide: AuthService, useValue: authServiceStub },
        { provide: NotificationService, useValue: notificationSpy },
      ],
    }).compileComponents();

    const fixture = TestBed.createComponent(BackupComponent);
    fixture.detectChanges();
    return fixture;
  }

  it('checks backup:write via AuthService.hasPermission to decide whether restore is offered', async () => {
    const fixture = await createComponent(true);

    expect(authServiceStub.hasPermission).toHaveBeenCalledWith('backup:write');
    expect(fixture.componentInstance.canRestore).toBe(true);
  });

  it('hides restore capability when the session lacks backup:write', async () => {
    const fixture = await createComponent(false);

    expect(fixture.componentInstance.canRestore).toBe(false);
  });

  it('rejects create when the two passphrase fields do not match, without calling the API', async () => {
    const fixture = await createComponent(true);
    const component = fixture.componentInstance;

    component.createForm.setValue({
      passphrase: 'a-strong-test-passphrase',
      confirmPassphrase: 'a-different-passphrase',
    });

    await component.createBackup();

    expect(backupDownloadSpy.downloadBackup).not.toHaveBeenCalled();
    expect(component.createErrorMessage()).toContain('do not match');
  });

  it('downloads and triggers a save of the archive when the create form is valid', async () => {
    const fixture = await createComponent(true);
    const component = fixture.componentInstance;
    const archiveBlob = new Blob(['archive bytes']);
    backupDownloadSpy.downloadBackup.mockResolvedValue(archiveBlob);
    vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:fake-url');
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => {});
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});

    component.createForm.setValue({
      passphrase: 'a-strong-test-passphrase',
      confirmPassphrase: 'a-strong-test-passphrase',
    });

    await component.createBackup();

    expect(backupDownloadSpy.downloadBackup).toHaveBeenCalledWith('a-strong-test-passphrase');
    expect(URL.createObjectURL).toHaveBeenCalledWith(archiveBlob);
    expect(notificationSpy.success).toHaveBeenCalled();
    expect(component.createErrorMessage()).toBeNull();
  });

  it('shows a prominent unencrypted-backup warning while the passphrase field is empty', async () => {
    const fixture = await createComponent(true);
    const component = fixture.componentInstance;

    expect(component.passphraseOmitted()).toBe(true);

    component.createForm.controls.passphrase.setValue('a-strong-test-passphrase');
    expect(component.passphraseOmitted()).toBe(false);

    component.createForm.controls.passphrase.setValue('');
    expect(component.passphraseOmitted()).toBe(true);
  });

  it('allows creating a backup with no passphrase at all (skips encryption deliberately)', async () => {
    const fixture = await createComponent(true);
    const component = fixture.componentInstance;
    const archiveBlob = new Blob(['unencrypted archive bytes']);
    backupDownloadSpy.downloadBackup.mockResolvedValue(archiveBlob);
    vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:fake-url');
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => {});
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});

    component.createForm.setValue({ passphrase: '', confirmPassphrase: '' });

    await component.createBackup();

    expect(backupDownloadSpy.downloadBackup).toHaveBeenCalledWith('');
    expect(notificationSpy.success).toHaveBeenCalled();
    expect(component.createErrorMessage()).toBeNull();
  });

  it('rejects a create with a non-empty passphrase shorter than the minimum length', async () => {
    const fixture = await createComponent(true);
    const component = fixture.componentInstance;

    component.createForm.setValue({ passphrase: 'short', confirmPassphrase: 'short' });

    await component.createBackup();

    expect(backupDownloadSpy.downloadBackup).not.toHaveBeenCalled();
    expect(component.createForm.controls.passphrase.hasError('minlength')).toBe(true);
  });

  it('rejects a whitespace-only passphrase with the blank error and disables Create', async () => {
    const fixture = await createComponent(true);
    const component = fixture.componentInstance;
    const spaces = ' '.repeat(12);

    component.createForm.setValue({ passphrase: spaces, confirmPassphrase: spaces });
    fixture.detectChanges();

    expect(component.createForm.controls.passphrase.hasError('blank')).toBe(true);
    expect(fixture.nativeElement.textContent).toContain('A passphrase cannot be only spaces.');
    const submit = fixture.nativeElement.querySelector(
      'button[type="submit"]',
    ) as HTMLButtonElement | null;
    expect(submit?.disabled).toBe(true);

    await component.createBackup();
    expect(backupDownloadSpy.downloadBackup).not.toHaveBeenCalled();
  });

  it('still shows the unencrypted warning and no blank error for an empty passphrase', async () => {
    const fixture = await createComponent(true);
    const component = fixture.componentInstance;

    component.createForm.setValue({ passphrase: '', confirmPassphrase: '' });
    fixture.detectChanges();

    expect(component.createForm.controls.passphrase.hasError('blank')).toBe(false);
    expect(component.passphraseOmitted()).toBe(true);
    expect(fixture.nativeElement.textContent).toContain('this backup will NOT be encrypted');
  });

  it('surfaces a failed backup creation as a visible error message, not a toast', async () => {
    const fixture = await createComponent(true);
    const component = fixture.componentInstance;
    backupDownloadSpy.downloadBackup.mockRejectedValue(new Error('The passphrase is incorrect.'));

    component.createForm.setValue({
      passphrase: 'a-strong-test-passphrase',
      confirmPassphrase: 'a-strong-test-passphrase',
    });

    await component.createBackup();

    expect(component.createErrorMessage()).toBe('The passphrase is incorrect.');
    expect(notificationSpy.success).not.toHaveBeenCalled();
  });

  it('requires an archive file to be selected before attempting a restore', async () => {
    const fixture = await createComponent(true);
    const component = fixture.componentInstance;
    component.restoreForm.setValue({ passphrase: 'a-strong-test-passphrase' });

    await component.confirmAndRestoreBackup();

    expect(component.confirmDialogVisible()).toBe(false);
    expect(component.restoreErrorMessage()).toContain('Choose a backup archive');
  });

  it('never calls the restore API when the confirmation dialog is dismissed', async () => {
    const fixture = await createComponent(true);
    const component = fixture.componentInstance;
    component.selectedArchiveFile.set(new File(['bytes'], 'backup.ltbk'));
    component.restoreForm.setValue({ passphrase: 'a-strong-test-passphrase' });

    const restorePromise = component.confirmAndRestoreBackup();
    component.onConfirmDialogResolved(false);
    await restorePromise;

    expect(backupApiSpy.apiBackupRestorePost).not.toHaveBeenCalled();
  });

  it('restores and shows the returned summary once the destructive confirmation is accepted', async () => {
    const fixture = await createComponent(true);
    const component = fixture.componentInstance;
    const archiveFile = new File(['bytes'], 'backup.ltbk');
    component.selectedArchiveFile.set(archiveFile);
    component.restoreForm.setValue({ passphrase: 'a-strong-test-passphrase' });
    backupApiSpy.apiBackupRestorePost.mockReturnValue(
      of({
        totalEntitiesImported: 3,
        entityCounts: { Zones: 1, Records: 2 },
        note: 'Restart this process now.',
      }),
    );

    const restorePromise = component.confirmAndRestoreBackup();
    component.onConfirmDialogResolved(true);
    await restorePromise;

    expect(backupApiSpy.apiBackupRestorePost).toHaveBeenCalledWith({
      body: {
        archive: archiveFile,
        passphrase: 'a-strong-test-passphrase',
      },
    });
    expect(component.lastRestoreSummary()?.totalEntitiesImported).toBe(3);
    expect(component.restoredEntityCounts()).toEqual([
      ['Records', 2],
      ['Zones', 1],
    ]);
    expect(notificationSpy.success).toHaveBeenCalled();
  });

  it('restores with a blank passphrase when the archive being restored was unencrypted', async () => {
    const fixture = await createComponent(true);
    const component = fixture.componentInstance;
    const archiveFile = new File(['bytes'], 'backup.ltbk');
    component.selectedArchiveFile.set(archiveFile);
    component.restoreForm.setValue({ passphrase: '' });
    backupApiSpy.apiBackupRestorePost.mockReturnValue(
      of({
        totalEntitiesImported: 1,
        entityCounts: { Zones: 1 },
        note: 'Restart this process now.',
      }),
    );

    const restorePromise = component.confirmAndRestoreBackup();
    component.onConfirmDialogResolved(true);
    await restorePromise;

    expect(backupApiSpy.apiBackupRestorePost).toHaveBeenCalledWith({
      body: {
        archive: archiveFile,
        passphrase: '',
      },
    });
    expect(component.lastRestoreSummary()?.totalEntitiesImported).toBe(1);
  });

  it('surfaces a failed restore as a visible error message, not a toast', async () => {
    const fixture = await createComponent(true);
    const component = fixture.componentInstance;
    component.selectedArchiveFile.set(new File(['bytes'], 'backup.ltbk'));
    component.restoreForm.setValue({ passphrase: 'the-wrong-passphrase' });
    backupApiSpy.apiBackupRestorePost.mockReturnValue(
      throwError(
        () =>
          new HttpErrorResponse({
            status: 400,
            error: { detail: 'Failed to decrypt this backup archive.' },
          }),
      ),
    );

    const restorePromise = component.confirmAndRestoreBackup();
    component.onConfirmDialogResolved(true);
    await restorePromise;

    expect(component.restoreErrorMessage()).toBe('Failed to decrypt this backup archive.');
    expect(notificationSpy.success).not.toHaveBeenCalled();
    expect(component.lastRestoreSummary()).toBeNull();
  });
});
