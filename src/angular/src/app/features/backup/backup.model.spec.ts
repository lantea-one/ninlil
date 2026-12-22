import { buildBackupFileName, triggerBlobDownload } from './backup.model';

/**
 * These tests cover the backup file name pattern, its zero-padding and that it reads the UTC
 * fields of the instant, so the result is the same in every runner time zone.
 */
describe('buildBackupFileName', () => {
  it('builds a name matching the backend own ninlil-backup-{yyyyMMdd-HHmmss}.ltbk convention', () => {
    const fixedDate = new Date(Date.UTC(2026, 7, 31, 9, 5, 3));

    expect(buildBackupFileName(fixedDate)).toBe('ninlil-backup-20260831-090503.ltbk');
  });

  it('zero-pads every date/time component below 10', () => {
    const fixedDate = new Date(Date.UTC(2027, 0, 2, 3, 4, 5));

    expect(buildBackupFileName(fixedDate)).toBe('ninlil-backup-20270102-030405.ltbk');
  });

  it('uses the UTC date and time for an instant that is on another day in local time', () => {
    const fixedDate = new Date('2026-12-31T23:59:58Z');

    expect(buildBackupFileName(fixedDate)).toBe('ninlil-backup-20261231-235958.ltbk');
  });
});

/** These tests cover the hidden-link download, with spies on the object URL functions. */
describe('triggerBlobDownload', () => {
  it('creates an object URL, clicks a temporary anchor, then revokes the URL', () => {
    const blob = new Blob(['archive bytes'], { type: 'application/octet-stream' });
    const objectUrl = 'blob:fake-url';

    vi.spyOn(URL, 'createObjectURL').mockReturnValue(objectUrl);
    const revokeSpy = vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => {});
    const clickSpy = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});

    triggerBlobDownload(blob, 'archive.ltbk');

    expect(URL.createObjectURL).toHaveBeenCalledWith(blob);
    expect(clickSpy).toHaveBeenCalled();
    expect(revokeSpy).toHaveBeenCalledWith(objectUrl);
  });

  it('sets the anchor own download attribute to the supplied file name', () => {
    const blob = new Blob(['archive bytes']);
    vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:fake-url');
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => {});

    let capturedDownloadAttribute = '';
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (
      this: HTMLAnchorElement,
    ): void {
      capturedDownloadAttribute = this.download;
    });

    triggerBlobDownload(blob, 'my-archive.ltbk');

    expect(capturedDownloadAttribute).toBe('my-archive.ltbk');
  });
});
