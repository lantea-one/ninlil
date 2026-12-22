import { Component, computed, inject, input, output, signal } from '@angular/core';
import {
  AlertComponent,
  ButtonDirective,
  FormControlDirective,
  FormLabelDirective,
  FormSelectDirective,
  FormTextDirective,
  ModalBodyComponent,
  ModalComponent,
  ModalFooterComponent,
  ModalHeaderComponent,
  ModalTitleDirective,
} from '@coreui/angular';
import { firstValueFrom } from 'rxjs';
import {
  ZoneFileImportMode,
  ZoneFileImportRequest,
  ZoneFileImportResult,
  ZonesService,
} from '../../../api-client-legacy';
import { AuthService } from '../../../core/auth/auth.service';
import { extractErrorMessage } from '../../../shared/http-error/http-error.util';

/** Matches the zone import endpoint's UTF-8 limit. */
const MAXIMUM_FILE_BYTES = 4 * 1024 * 1024;

/** Previews and applies a zone file through the create or existing-zone endpoint with zones:write. */
@Component({
  selector: 'app-zone-file-import-dialog',
  imports: [
    AlertComponent,
    ButtonDirective,
    FormControlDirective,
    FormLabelDirective,
    FormSelectDirective,
    FormTextDirective,
    ModalBodyComponent,
    ModalComponent,
    ModalFooterComponent,
    ModalHeaderComponent,
    ModalTitleDirective,
  ],
  templateUrl: './zone-file-import-dialog.component.html',
})
export class ZoneFileImportDialogComponent {
  private readonly zonesApi = inject(ZonesService);
  private readonly auth = inject(AuthService);

  /** The saved zone to update. A null ID creates a primary zone from the file. */
  readonly zoneId = input<string | null>(null);
  /** The saved zone described in the dialog heading. */
  readonly zoneName = input<string | null>(null);
  /** Dismisses the dialog without applying a file. */
  readonly dismissed = output<void>();
  /** Returns the server's summary after a successful write. */
  readonly imported = output<ZoneFileImportResult>();

  readonly mode = signal<ZoneFileImportMode>(ZoneFileImportMode.Merge);
  readonly text = signal('');
  readonly origin = signal('');
  readonly result = signal<ZoneFileImportResult | null>(null);
  readonly errorMessage = signal<string | null>(null);
  readonly pending = signal<'reading' | 'preview' | 'apply' | null>(null);
  readonly canPreview = computed(() => this.text().trim().length > 0 && this.pending() === null);
  readonly replacing = computed(
    () => !!this.zoneId() && this.mode() === ZoneFileImportMode.Replace,
  );

  /** Editing the file invalidates its dry-run summary. */
  setText(text: string): void {
    this.text.set(text);
    this.clearPreview();
  }

  /** Editing the origin requires a new dry run. */
  setOrigin(origin: string): void {
    this.origin.set(origin);
    this.clearPreview();
  }

  /** A merge preview cannot authorize a replacement. */
  setMode(value: string): void {
    this.mode.set(
      value === ZoneFileImportMode.Replace ? ZoneFileImportMode.Replace : ZoneFileImportMode.Merge,
    );
    this.clearPreview();
  }

  /** Reads an operator-selected UTF-8 file into the editable text field. */
  async readFile(input: HTMLInputElement): Promise<void> {
    const file = input.files?.item(0);
    input.value = '';
    if (!file || this.pending()) return;

    this.setText('');
    if (file.size > MAXIMUM_FILE_BYTES) {
      this.errorMessage.set('Select a zone file no larger than 4 MiB.');
      return;
    }

    this.pending.set('reading');
    try {
      this.setText(new TextDecoder('utf-8', { fatal: true }).decode(await file.arrayBuffer()));
    } catch {
      this.errorMessage.set('Could not read this file as UTF-8 text.');
    } finally {
      this.pending.set(null);
    }
  }

  /** Runs the dry run before any writes, or applies the settings that the preview covers. */
  async submit(dryRun: boolean): Promise<void> {
    if (
      !this.auth.hasPermission('zones:write') ||
      !this.canPreview() ||
      (!dryRun && !this.result())
    )
      return;

    this.clearPreview();
    const text = this.text();
    if (new TextEncoder().encode(text).byteLength > MAXIMUM_FILE_BYTES) {
      this.errorMessage.set('Enter zone file text no larger than 4 MiB.');
      return;
    }

    this.pending.set(dryRun ? 'preview' : 'apply');
    const zoneFileImportRequest: ZoneFileImportRequest = {
      text,
      origin: this.origin().trim() || undefined,
      mode: this.mode(),
      dryRun,
    };
    try {
      const id = this.zoneId();
      const result = await firstValueFrom(
        id
          ? this.zonesApi.apiZonesIdImportPost({ id, zoneFileImportRequest })
          : this.zonesApi.apiZonesImportPost({ zoneFileImportRequest }),
      );
      if (dryRun) {
        this.result.set(result);
      } else {
        this.imported.emit(result);
      }
    } catch (error) {
      this.errorMessage.set(extractErrorMessage(error, 'Could not import this zone file.'));
    } finally {
      this.pending.set(null);
    }
  }

  /** Keeps the dialog open while an operation is underway. */
  dismiss(): void {
    if (!this.pending()) this.dismissed.emit();
  }

  private clearPreview(): void {
    this.result.set(null);
    this.errorMessage.set(null);
  }
}
