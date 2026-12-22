import { ChangeDetectorRef } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import {
  DhcpOptionCatalogService,
  DhcpOptionValueSourceEnum,
  DhcpOptionValueTypeEnum,
  DhcpScopesService,
  DhcpTagRuleOptionsService,
  DhcpTagRulesService,
  Dhcpv4TagMatchModeEnum,
} from '../../../../api-client';
import { NotificationService } from '../../../../shared/notification/notification.service';
import { DhcpTagRuleFormComponent } from './dhcp-tag-rule-form.component';

function flushMicrotasks(): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, 0));
}

/** The rule the edit-mode option specs load; a global rule, so it is a DHCPv4 rule. */
const RULE_GET = {
  id: 'rule-1',
  name: 'pxe',
  scopeId: null,
  priority: 0,
  isDisabled: false,
  vendorClassIdentifierMatch: null,
  vendorClassIdentifierMatchMode: 'Exact',
  vendorClassEnterpriseNumber: null,
  userClassMatch: null,
  userClassMatchMode: 'Exact',
  relayAgentCircuitIdHex: null,
  relayAgentRemoteIdHex: null,
  relayInterfaceIdHex: null,
  comments: null,
};

/**
 * These tests cover the tag rule form: create and edit, the match fields (including the DHCPv6
 * ones), and the options table (merged catalog, adding, encoding, server address, errors, tag
 * collisions between catalogs, and the create/update/delete calls). TestBed with spy-backed rule,
 * option, scope and catalog APIs and a stubbed route.
 */
describe('DhcpTagRuleFormComponent', () => {
  let tagRulesApiSpy: {
    apiDhcpTagRulesPost: jasmine.Spy;
    apiDhcpTagRulesIdPut: jasmine.Spy;
    apiDhcpTagRulesIdGet: jasmine.Spy;
  };
  let scopesApiSpy: { apiDhcpScopesGet: jasmine.Spy };
  let optionCatalogApiSpy: { apiDhcpOptionCatalogGet: jasmine.Spy };
  let tagRuleOptionsApiSpy: {
    apiDhcpTagRulesTagRuleIdOptionsGet: jasmine.Spy;
    apiDhcpTagRulesTagRuleIdOptionsPost: jasmine.Spy;
    apiDhcpTagRulesTagRuleIdOptionsIdPut: jasmine.Spy;
    apiDhcpTagRulesTagRuleIdOptionsIdDelete: jasmine.Spy;
  };
  let notificationSpy: { success: jasmine.Spy; error: jasmine.Spy };
  let navigateSpy: jasmine.Spy;

  async function createComponent(tagRuleId: string | null, configureApis?: () => void) {
    tagRulesApiSpy = jasmine.createSpyObj('DhcpTagRulesService', [
      'apiDhcpTagRulesPost',
      'apiDhcpTagRulesIdPut',
      'apiDhcpTagRulesIdGet',
    ]);
    scopesApiSpy = jasmine.createSpyObj('DhcpScopesService', ['apiDhcpScopesGet']);
    scopesApiSpy.apiDhcpScopesGet.and.returnValue(
      of({ items: [{ id: 'scope-1', name: 'lan' }], skip: 0, take: 200, totalCount: 1 }),
    );
    notificationSpy = jasmine.createSpyObj('NotificationService', ['success', 'error']);

    optionCatalogApiSpy = jasmine.createSpyObj('DhcpOptionCatalogService', [
      'apiDhcpOptionCatalogGet',
    ]);
    optionCatalogApiSpy.apiDhcpOptionCatalogGet.and.returnValue(of([]));

    tagRuleOptionsApiSpy = jasmine.createSpyObj('DhcpTagRuleOptionsService', [
      'apiDhcpTagRulesTagRuleIdOptionsGet',
      'apiDhcpTagRulesTagRuleIdOptionsPost',
      'apiDhcpTagRulesTagRuleIdOptionsIdPut',
      'apiDhcpTagRulesTagRuleIdOptionsIdDelete',
    ]);
    tagRuleOptionsApiSpy.apiDhcpTagRulesTagRuleIdOptionsGet.and.returnValue(
      of({ items: [], skip: 0, take: 500, totalCount: 0 }),
    );
    tagRuleOptionsApiSpy.apiDhcpTagRulesTagRuleIdOptionsPost.and.returnValue(
      of({ id: 'option-1' }),
    );
    tagRuleOptionsApiSpy.apiDhcpTagRulesTagRuleIdOptionsIdPut.and.returnValue(of(undefined));
    tagRuleOptionsApiSpy.apiDhcpTagRulesTagRuleIdOptionsIdDelete.and.returnValue(of(undefined));

    configureApis?.();

    await TestBed.configureTestingModule({
      imports: [DhcpTagRuleFormComponent],
      providers: [
        provideRouter([]),
        { provide: DhcpTagRulesService, useValue: tagRulesApiSpy },
        { provide: DhcpScopesService, useValue: scopesApiSpy },
        { provide: DhcpOptionCatalogService, useValue: optionCatalogApiSpy },
        { provide: DhcpTagRuleOptionsService, useValue: tagRuleOptionsApiSpy },
        { provide: NotificationService, useValue: notificationSpy },
        {
          provide: ActivatedRoute,
          useValue: {
            snapshot: { paramMap: convertToParamMap(tagRuleId ? { tagRuleId } : {}) },
          },
        },
      ],
    }).compileComponents();

    navigateSpy = spyOn(TestBed.inject(Router), 'navigate').and.resolveTo(true);

    const fixture = TestBed.createComponent(DhcpTagRuleFormComponent);
    fixture.detectChanges();
    await flushMicrotasks();
    fixture.detectChanges();
    return fixture;
  }

  it('is in create mode with no tagRuleId route param and loads the scope dropdown', async () => {
    const fixture = await createComponent(null);
    expect(fixture.componentInstance.isEditMode()).toBeFalse();
    expect(fixture.componentInstance.scopes().length).toBe(1);
  });

  it('posts a new rule with the real string match-mode values and navigates away', async () => {
    const fixture = await createComponent(null, () => {
      tagRulesApiSpy.apiDhcpTagRulesPost.and.returnValue(of({ id: 'rule-1' }));
    });

    fixture.componentInstance.form.patchValue({
      name: 'pxe',
      vendorClassIdentifierMatch: 'PXEClient',
      vendorClassIdentifierMatchMode: Dhcpv4TagMatchModeEnum.Prefix,
    });

    await fixture.componentInstance.save();

    expect(tagRulesApiSpy.apiDhcpTagRulesPost).toHaveBeenCalledWith(
      jasmine.objectContaining({
        body: jasmine.objectContaining({
          name: 'pxe',
          vendorClassIdentifierMatchMode: 'Prefix',
          scopeId: null,
        }),
      }),
    );
    expect(notificationSpy.success).toHaveBeenCalled();
    expect(navigateSpy).toHaveBeenCalledWith(['/dhcp-tag-rules']);
  });

  it('loads an existing rule in edit mode and PUTs on save', async () => {
    const fixture = await createComponent('rule-1', () => {
      tagRulesApiSpy.apiDhcpTagRulesIdGet.and.returnValue(
        of({
          id: 'rule-1',
          name: 'pxe',
          scopeId: 'scope-1',
          priority: 5,
          isDisabled: false,
          vendorClassIdentifierMatch: 'PXEClient',
          vendorClassIdentifierMatchMode: 'Exact',
          vendorClassEnterpriseNumber: null,
          userClassMatch: null,
          userClassMatchMode: 'Exact',
          relayAgentCircuitIdHex: null,
          relayAgentRemoteIdHex: null,
          relayInterfaceIdHex: null,
          comments: null,
        }),
      );
      tagRulesApiSpy.apiDhcpTagRulesIdPut.and.returnValue(of(undefined));
    });

    expect(fixture.componentInstance.form.controls.name.value).toBe('pxe');
    expect(fixture.componentInstance.form.controls.scopeId.value).toBe('scope-1');

    await fixture.componentInstance.save();

    expect(tagRulesApiSpy.apiDhcpTagRulesIdPut).toHaveBeenCalledWith(
      jasmine.objectContaining({ id: 'rule-1' }),
    );
    expect(notificationSpy.success).toHaveBeenCalled();
  });

  it('round-trips the DHCPv6-specific match fields (vendor class enterprise number, relay interface ID)', async () => {
    const fixture = await createComponent('rule-6', () => {
      tagRulesApiSpy.apiDhcpTagRulesIdGet.and.returnValue(
        of({
          id: 'rule-6',
          name: 'dhcpv6-clients',
          scopeId: 'scope-1',
          priority: 0,
          isDisabled: false,
          vendorClassIdentifierMatch: 'PXEClient:Arch',
          vendorClassIdentifierMatchMode: 'Prefix',
          vendorClassEnterpriseNumber: 32473,
          userClassMatch: null,
          userClassMatchMode: 'Exact',
          relayAgentCircuitIdHex: null,
          relayAgentRemoteIdHex: '00007ED9AABB',
          relayInterfaceIdHex: '65746830',
          comments: null,
        }),
      );
      tagRulesApiSpy.apiDhcpTagRulesIdPut.and.returnValue(of(undefined));
    });

    expect(fixture.componentInstance.form.controls.vendorClassEnterpriseNumber.value).toBe(32473);
    expect(fixture.componentInstance.form.controls.relayInterfaceIdHex.value).toBe('65746830');

    await fixture.componentInstance.save();

    expect(tagRulesApiSpy.apiDhcpTagRulesIdPut).toHaveBeenCalledWith(
      jasmine.objectContaining({
        id: 'rule-6',
        body: jasmine.objectContaining({
          vendorClassEnterpriseNumber: 32473,
          relayAgentRemoteIdHex: '00007ED9AABB',
          relayInterfaceIdHex: '65746830',
        }),
      }),
    );
  });

  describe('rule protocol', () => {
    const v4Entry = { code: 6, name: 'Domain Name Server', valueType: 'IPv4AddressList' };
    const v6Entry = { code: 23, name: 'DNS Servers', valueType: 'IPv6AddressList' };

    async function createWithScopes() {
      return createComponent(null, () => {
        scopesApiSpy.apiDhcpScopesGet.and.returnValue(
          of({
            items: [
              { id: 'scope-4', name: 'lan4', protocolVersion: 'IPv4' },
              { id: 'scope-6', name: 'lan6', protocolVersion: 'IPv6' },
            ],
            skip: 0,
            take: 500,
            totalCount: 2,
          }),
        );
        optionCatalogApiSpy.apiDhcpOptionCatalogGet.and.callFake(
          (params: { protocolVersion: string }) =>
            of(params.protocolVersion === 'IPv4' ? [v4Entry] : [v6Entry]),
        );
      });
    }

    it('offers only IPv4 options for a global rule and an IPv4 scope, and only IPv6 for an IPv6 scope', async () => {
      const fixture = await createWithScopes();
      const component = fixture.componentInstance;
      const codes = () => component.candidateCatalog().map((entry) => entry.selectionValue);

      expect(codes()).toEqual(['IPv4:6']);
      component.form.controls.scopeId.setValue('scope-4');
      expect(codes()).toEqual(['IPv4:6']);
      component.form.controls.scopeId.setValue('scope-6');
      expect(codes()).toEqual(['IPv6:23']);
    });

    it('shows the relay interface ID and enterprise number only for a v6 rule, and the circuit ID only for a v4 rule', async () => {
      const fixture = await createWithScopes();
      const page = () => fixture.nativeElement as HTMLElement;
      const has = (id: string) => page().querySelector(`#${id}`) !== null;

      expect(has('dhcp-tag-rule-circuit-id')).toBeTrue();
      expect(has('dhcp-tag-rule-interface-id')).toBeFalse();
      expect(has('dhcp-tag-rule-vc-enterprise')).toBeFalse();

      fixture.componentInstance.form.controls.scopeId.setValue('scope-6');
      fixture.detectChanges();

      expect(has('dhcp-tag-rule-circuit-id')).toBeFalse();
      expect(has('dhcp-tag-rule-interface-id')).toBeTrue();
      expect(has('dhcp-tag-rule-vc-enterprise')).toBeTrue();
    });

    it('clears the criteria the new protocol cannot evaluate and says so', async () => {
      const fixture = await createWithScopes();
      const component = fixture.componentInstance;

      component.form.patchValue({ relayAgentCircuitIdHex: 'AABB' });
      component.form.controls.scopeId.setValue('scope-6');

      expect(component.form.controls.relayAgentCircuitIdHex.value).toBe('');
      expect(component.clearedCriteriaHint()).toContain('Relay Agent Circuit ID');

      component.form.patchValue({
        relayInterfaceIdHex: '6574',
        vendorClassEnterpriseNumber: 32473,
      });
      component.form.controls.scopeId.setValue('');

      expect(component.form.controls.relayInterfaceIdHex.value).toBe('');
      expect(component.form.controls.vendorClassEnterpriseNumber.value).toBeNull();
      expect(component.clearedCriteriaHint()).toContain('Vendor Class enterprise number');
    });

    it('applies the v6 option code limits to a v6 rule and the v4 limits otherwise', async () => {
      const fixture = await createWithScopes();
      const component = fixture.componentInstance;
      component.addOptionRow();
      const tag = component.options.at(0).controls.optionTag;

      tag.setValue(2);
      expect(tag.valid).toBeTrue();
      tag.setValue(53);
      expect(tag.hasError('reservedTag')).toBeTrue();

      component.form.controls.scopeId.setValue('scope-6');
      expect(tag.valid).toBeTrue();
      tag.setValue(2);
      expect(tag.hasError('reservedTag')).toBeTrue();
    });

    it('says why a custom tag is refused, per protocol, and shows the DHCPv6 value length hint on DHCPv6 custom rows only', async () => {
      const fixture = await createWithScopes();
      const component = fixture.componentInstance;
      const element = fixture.nativeElement as HTMLElement;
      // The error text depends on form control state, not on a signal, so a programmatic
      // setValue needs the view marked for check (typing does it through the input event).
      const refresh = (): void => {
        fixture.componentRef.injector.get(ChangeDetectorRef).markForCheck();
        fixture.detectChanges();
      };
      component.addOptionRow();
      const tag = component.options.at(0).controls.optionTag;
      const errorText = (): string | null =>
        element.querySelector('.option-row .field-error')?.textContent?.trim() ?? null;
      const hasLengthHint = (): boolean =>
        (element.querySelector('.option-row')?.textContent ?? '').includes('At most 65,535 bytes');

      tag.setValue(53);
      refresh();
      expect(errorText()).toContain('Tag 53 is set by the server or the relay agent');
      tag.setValue(255);
      refresh();
      expect(errorText()).toContain('between 1 and 254');
      tag.setValue(66);
      refresh();
      expect(errorText()).toBeNull();
      expect(hasLengthHint()).toBeFalse();

      component.form.controls.scopeId.setValue('scope-6');
      refresh();
      tag.setValue(2);
      refresh();
      expect(errorText()).toContain('Code 2 (Server Identifier) is written by the server');
      tag.setValue(256);
      refresh();
      expect(errorText()).toContain('between 1 and 255');
      tag.setValue(200);
      refresh();
      expect(errorText()).toBeNull();
      expect(hasLengthHint()).toBeTrue();
    });

    it('turns a typed row of the other protocol into a custom row that keeps its bytes', async () => {
      const fixture = await createWithScopes();
      const component = fixture.componentInstance;
      component.addOptionRow();
      const row = component.options.at(0);
      row.controls.catalogSelection.setValue('IPv4:6');
      component.onOptionCatalogSelectionChange(0);
      row.controls.value.setValue('192.168.1.1');

      component.form.controls.scopeId.setValue('scope-6');

      expect(row.controls.catalogSelection.value).toBe('custom');
      expect(row.controls.value.value).toBe('C0A80101');
    });
  });

  describe('contributed options table', () => {
    const dnsServerCatalogEntry = {
      code: 6,
      name: 'Domain Name Server',
      description: 'DNS servers available to the client.',
      valueType: 'IPv4AddressList',
      isServerAddressEligible: true,
    };

    it('merges both protocols’ catalogs, each labeled with its own protocol', async () => {
      const fixture = await createComponent(null, () => {
        optionCatalogApiSpy.apiDhcpOptionCatalogGet.and.callFake(
          (params: { protocolVersion: string }) =>
            of(params.protocolVersion === 'IPv4' ? [dnsServerCatalogEntry] : []),
        );
      });

      expect(fixture.componentInstance.combinedCatalog().length).toBe(1);
      expect(fixture.componentInstance.combinedCatalog()[0].selectionValue).toBe('IPv4:6');
    });

    it('adds a row defaulting to the custom/raw tag, and removes it again', async () => {
      const fixture = await createComponent(null);

      fixture.componentInstance.addOptionRow();
      expect(fixture.componentInstance.options.length).toBe(1);
      expect(fixture.componentInstance.options.at(0).controls.catalogSelection.value).toBe(
        'custom',
      );

      fixture.componentInstance.removeOptionRow(0);
      expect(fixture.componentInstance.options.length).toBe(0);
    });

    it('picking a merged catalog entry syncs optionTag and resolves the value type/server-address eligibility', async () => {
      const fixture = await createComponent(null, () => {
        optionCatalogApiSpy.apiDhcpOptionCatalogGet.and.callFake(
          (params: { protocolVersion: string }) =>
            of(params.protocolVersion === 'IPv4' ? [dnsServerCatalogEntry] : []),
        );
      });

      fixture.componentInstance.addOptionRow();
      fixture.componentInstance.options.at(0).controls.catalogSelection.setValue('IPv4:6');
      fixture.componentInstance.onOptionCatalogSelectionChange(0);

      expect(fixture.componentInstance.options.at(0).controls.optionTag.value).toBe(6);
      expect(fixture.componentInstance.optionRowViewState()[0]).toEqual({
        valueType: DhcpOptionValueTypeEnum.IPv4AddressList,
        isServerAddressEligible: true,
      });
    });

    it('encodes a typed value and posts it as a new contributed option on save', async () => {
      const fixture = await createComponent(null, () => {
        optionCatalogApiSpy.apiDhcpOptionCatalogGet.and.callFake(
          (params: { protocolVersion: string }) =>
            of(params.protocolVersion === 'IPv4' ? [dnsServerCatalogEntry] : []),
        );
        tagRulesApiSpy.apiDhcpTagRulesPost.and.returnValue(of({ id: 'rule-1' }));
      });

      fixture.componentInstance.form.patchValue({ name: 'pxe' });
      fixture.componentInstance.addOptionRow();
      fixture.componentInstance.options.at(0).controls.catalogSelection.setValue('IPv4:6');
      fixture.componentInstance.onOptionCatalogSelectionChange(0);
      fixture.componentInstance.options.at(0).controls.value.setValue('192.168.1.1');

      await fixture.componentInstance.save();

      expect(tagRuleOptionsApiSpy.apiDhcpTagRulesTagRuleIdOptionsPost).toHaveBeenCalledWith(
        jasmine.objectContaining({
          tagRuleId: 'rule-1',
          body: jasmine.objectContaining({
            optionTag: 6,
            valueHex: 'C0A80101',
            valueSource: 'Custom',
          }),
        }),
      );
    });

    it('posts ServerAddress as the value source with a blank value', async () => {
      const fixture = await createComponent(null, () => {
        optionCatalogApiSpy.apiDhcpOptionCatalogGet.and.callFake(
          (params: { protocolVersion: string }) =>
            of(params.protocolVersion === 'IPv4' ? [dnsServerCatalogEntry] : []),
        );
        tagRulesApiSpy.apiDhcpTagRulesPost.and.returnValue(of({ id: 'rule-1' }));
      });

      fixture.componentInstance.form.patchValue({ name: 'pxe' });
      fixture.componentInstance.addOptionRow();
      fixture.componentInstance.options.at(0).controls.catalogSelection.setValue('IPv4:6');
      fixture.componentInstance.onOptionCatalogSelectionChange(0);
      fixture.componentInstance.options
        .at(0)
        .controls.valueSource.setValue(DhcpOptionValueSourceEnum.ServerAddress);

      await fixture.componentInstance.save();

      expect(tagRuleOptionsApiSpy.apiDhcpTagRulesTagRuleIdOptionsPost).toHaveBeenCalledWith(
        jasmine.objectContaining({
          body: jasmine.objectContaining({
            optionTag: 6,
            valueHex: '',
            valueSource: 'ServerAddress',
          }),
        }),
      );
    });

    it('blocks save and surfaces a row-identifying message when a value fails to encode', async () => {
      const fixture = await createComponent(null, () => {
        optionCatalogApiSpy.apiDhcpOptionCatalogGet.and.callFake(
          (params: { protocolVersion: string }) =>
            of(params.protocolVersion === 'IPv4' ? [dnsServerCatalogEntry] : []),
        );
      });

      fixture.componentInstance.form.patchValue({ name: 'pxe' });
      fixture.componentInstance.addOptionRow();
      fixture.componentInstance.options.at(0).controls.catalogSelection.setValue('IPv4:6');
      fixture.componentInstance.onOptionCatalogSelectionChange(0);
      fixture.componentInstance.options.at(0).controls.value.setValue('not-an-address');

      await fixture.componentInstance.save();

      expect(tagRulesApiSpy.apiDhcpTagRulesPost).not.toHaveBeenCalled();
      expect(fixture.componentInstance.errorMessage()).toContain('Option row 1');
    });

    it("resolves a loaded option whose tag collides across both catalogs by the rule's protocol (its scope)", async () => {
      // DHCPv4 option 23 (Default IP Time-to-live, UInt8, 1 byte) collides with DHCPv6 option 23
      // (DNS Recursive Name Server, an address list). The rule sits on an IPv6 scope, so only the
      // DHCPv6 entry is a candidate.
      const ipv4DefaultTtl = {
        code: 23,
        name: 'Default IP Time-to-live',
        description: '',
        valueType: 'UInt8',
        isServerAddressEligible: false,
      };
      const ipv6DnsServer = {
        code: 23,
        name: 'DNS Recursive Name Server',
        description: '',
        valueType: 'IPv6AddressList',
        isServerAddressEligible: true,
      };

      const fixture = await createComponent('rule-1', () => {
        scopesApiSpy.apiDhcpScopesGet.and.returnValue(
          of({
            items: [{ id: 'scope-6', name: 'lan6', protocolVersion: 'IPv6' }],
            skip: 0,
            take: 500,
            totalCount: 1,
          }),
        );
        optionCatalogApiSpy.apiDhcpOptionCatalogGet.and.callFake(
          (params: { protocolVersion: string }) =>
            of(params.protocolVersion === 'IPv4' ? [ipv4DefaultTtl] : [ipv6DnsServer]),
        );
        tagRulesApiSpy.apiDhcpTagRulesIdGet.and.returnValue(
          of({
            id: 'rule-1',
            name: 'pxe',
            scopeId: 'scope-6',
            priority: 0,
            isDisabled: false,
            vendorClassIdentifierMatch: null,
            vendorClassIdentifierMatchMode: 'Exact',
            vendorClassEnterpriseNumber: null,
            userClassMatch: null,
            userClassMatchMode: 'Exact',
            relayAgentCircuitIdHex: null,
            relayAgentRemoteIdHex: null,
            relayInterfaceIdHex: null,
            comments: null,
          }),
        );
        tagRuleOptionsApiSpy.apiDhcpTagRulesTagRuleIdOptionsGet.and.returnValue(
          of({
            items: [
              {
                id: 'opt-1',
                tagRuleId: 'rule-1',
                optionTag: 23,
                // 2001:db8::1, 16 bytes. Decoding as UInt8 requires exactly 1 byte and throws,
                // which is what tells the two entries apart.
                valueHex: '20010DB8000000000000000000000001',
              },
            ],
            skip: 0,
            take: 500,
            totalCount: 1,
          }),
        );
      });

      expect(fixture.componentInstance.options.at(0).controls.catalogSelection.value).toBe(
        'IPv6:23',
      );
      expect(fixture.componentInstance.options.at(0).controls.value.value).toBe(
        '2001:db8:0:0:0:0:0:1',
      );
      expect(fixture.componentInstance.optionRowViewState()[0]).toEqual({
        valueType: DhcpOptionValueTypeEnum.IPv6AddressList,
        isServerAddressEligible: true,
      });
    });

    it('marks tag 0, 255 and the server-owned tags invalid', async () => {
      const fixture = await createComponent(null);
      fixture.componentInstance.addOptionRow();
      const tagControl = fixture.componentInstance.options.at(0).controls.optionTag;

      for (const tag of [0, 255, 52, 53, 82]) {
        tagControl.setValue(tag);
        expect(tagControl.invalid).toBeTrue();
      }
      tagControl.setValue(67);
      expect(tagControl.valid).toBeTrue();
    });

    it('blocks save with a row-identifying message when a value is over 255 bytes', async () => {
      const fixture = await createComponent(null);

      fixture.componentInstance.form.patchValue({ name: 'pxe' });
      fixture.componentInstance.addOptionRow();
      fixture.componentInstance.options.at(0).controls.optionTag.setValue(200);
      fixture.componentInstance.options.at(0).controls.value.setValue('AA'.repeat(256));

      await fixture.componentInstance.save();

      expect(tagRulesApiSpy.apiDhcpTagRulesPost).not.toHaveBeenCalled();
      expect(fixture.componentInstance.errorMessage()).toContain('Option row 1');
      expect(fixture.componentInstance.errorMessage()).toContain('255');
    });

    it('shows a stored value that no catalog type decodes as a custom raw-hex row and saves it unchanged', async () => {
      // Option 3 (Router) is an address list; two bytes cannot decode as one.
      const fixture = await createComponent('rule-1', () => {
        optionCatalogApiSpy.apiDhcpOptionCatalogGet.and.callFake(
          (params: { protocolVersion: string }) =>
            of(
              params.protocolVersion === 'IPv4'
                ? [
                    {
                      code: 3,
                      name: 'Router',
                      description: '',
                      valueType: 'IPv4AddressList',
                      isServerAddressEligible: true,
                    },
                  ]
                : [],
            ),
        );
        tagRulesApiSpy.apiDhcpTagRulesIdGet.and.returnValue(of(RULE_GET));
        tagRulesApiSpy.apiDhcpTagRulesIdPut.and.returnValue(of(undefined));
        tagRuleOptionsApiSpy.apiDhcpTagRulesTagRuleIdOptionsGet.and.returnValue(
          of({
            items: [{ id: 'odd', tagRuleId: 'rule-1', optionTag: 3, valueHex: '0102' }],
            skip: 0,
            take: 500,
            totalCount: 1,
          }),
        );
      });

      const row = fixture.componentInstance.options.at(0);
      expect(row.controls.catalogSelection.value).toBe('custom');
      expect(row.controls.value.value).toBe('0102');
      expect(fixture.nativeElement.textContent).toContain('does not fit the Router format');

      await fixture.componentInstance.save();

      expect(fixture.componentInstance.errorMessage()).toBeNull();
      expect(tagRuleOptionsApiSpy.apiDhcpTagRulesTagRuleIdOptionsIdPut).toHaveBeenCalledWith(
        jasmine.objectContaining({
          id: 'odd',
          body: jasmine.objectContaining({
            optionTag: 3,
            valueHex: '0102',
          }),
        }),
      );
    });

    it('refuses two rows with the same tag before any call and names both rows', async () => {
      const fixture = await createComponent(null);
      fixture.componentInstance.form.patchValue({ name: 'pxe' });
      for (let count = 0; count < 2; count++) {
        fixture.componentInstance.addOptionRow();
        fixture.componentInstance.options.at(count).controls.optionTag.setValue(200);
      }

      await fixture.componentInstance.save();

      expect(tagRulesApiSpy.apiDhcpTagRulesPost).not.toHaveBeenCalled();
      expect(tagRuleOptionsApiSpy.apiDhcpTagRulesTagRuleIdOptionsPost).not.toHaveBeenCalled();
      expect(fixture.componentInstance.errorMessage()).toContain('Option rows 1 and 2');
      expect(fixture.componentInstance.errorMessage()).toContain('tag 200');
    });

    it('says the rule was saved when an option fails, stays on the page, and edits that rule on retry', async () => {
      const fixture = await createComponent(null, () => {
        tagRulesApiSpy.apiDhcpTagRulesPost.and.returnValue(of({ id: 'rule-9' }));
        tagRulesApiSpy.apiDhcpTagRulesIdPut.and.returnValue(of(undefined));
        tagRuleOptionsApiSpy.apiDhcpTagRulesTagRuleIdOptionsPost.and.returnValues(
          throwError(() => new HttpErrorResponse({ status: 400, error: { detail: 'Refused.' } })),
          of({ id: 'option-9' }),
        );
      });
      fixture.componentInstance.form.patchValue({ name: 'pxe' });
      fixture.componentInstance.addOptionRow();
      fixture.componentInstance.options.at(0).controls.optionTag.setValue(200);
      fixture.componentInstance.options.at(0).controls.value.setValue('AA');

      await fixture.componentInstance.save();

      expect(fixture.componentInstance.errorMessage()).toContain('The rule was saved');
      expect(fixture.componentInstance.errorMessage()).toContain('option row 1 (tag 200)');
      expect(fixture.componentInstance.errorMessage()).toContain('Refused.');
      expect(navigateSpy).not.toHaveBeenCalled();

      await fixture.componentInstance.save();

      expect(tagRulesApiSpy.apiDhcpTagRulesPost).toHaveBeenCalledTimes(1);
      expect(tagRulesApiSpy.apiDhcpTagRulesIdPut).toHaveBeenCalledWith(
        jasmine.objectContaining({ id: 'rule-9' }),
      );
      expect(navigateSpy).toHaveBeenCalledWith(['/dhcp-tag-rules']);
    });

    it('keeps the id of an option that was created, so the retry updates it and posts only the failed row', async () => {
      const fixture = await createComponent(null, () => {
        tagRulesApiSpy.apiDhcpTagRulesPost.and.returnValue(of({ id: 'rule-9' }));
        tagRulesApiSpy.apiDhcpTagRulesIdPut.and.returnValue(of(undefined));
        tagRuleOptionsApiSpy.apiDhcpTagRulesTagRuleIdOptionsPost.and.returnValues(
          of({ id: 'option-a' }),
          throwError(() => new HttpErrorResponse({ status: 400, error: { detail: 'Refused.' } })),
          of({ id: 'option-b' }),
        );
      });
      fixture.componentInstance.form.patchValue({ name: 'pxe' });
      for (const [index, tag] of [200, 201].entries()) {
        fixture.componentInstance.addOptionRow();
        fixture.componentInstance.options.at(index).controls.optionTag.setValue(tag);
        fixture.componentInstance.options.at(index).controls.value.setValue('AA');
      }

      await fixture.componentInstance.save();
      expect(fixture.componentInstance.errorMessage()).toContain('option row 2 (tag 201)');

      await fixture.componentInstance.save();

      const posts = tagRuleOptionsApiSpy.apiDhcpTagRulesTagRuleIdOptionsPost;
      expect(posts).toHaveBeenCalledTimes(3);
      expect(posts.calls.argsFor(2)[0].body.optionTag).toBe(201);
      expect(tagRuleOptionsApiSpy.apiDhcpTagRulesTagRuleIdOptionsIdPut).toHaveBeenCalledWith(
        jasmine.objectContaining({ tagRuleId: 'rule-9', id: 'option-a' }),
      );
      expect(navigateSpy).toHaveBeenCalledWith(['/dhcp-tag-rules']);
    });

    it('deletes a removed row before it creates a new row with the same tag', async () => {
      const calls: string[] = [];
      const fixture = await createComponent('rule-1', () => {
        tagRulesApiSpy.apiDhcpTagRulesIdGet.and.returnValue(of(RULE_GET));
        tagRulesApiSpy.apiDhcpTagRulesIdPut.and.returnValue(of(undefined));
        tagRuleOptionsApiSpy.apiDhcpTagRulesTagRuleIdOptionsGet.and.returnValue(
          of({
            items: [{ id: 'old', tagRuleId: 'rule-1', optionTag: 6, valueHex: 'C0A80101' }],
            skip: 0,
            take: 500,
            totalCount: 1,
          }),
        );
        tagRuleOptionsApiSpy.apiDhcpTagRulesTagRuleIdOptionsIdDelete.and.callFake(() => {
          calls.push('delete');
          return of(undefined);
        });
        tagRuleOptionsApiSpy.apiDhcpTagRulesTagRuleIdOptionsPost.and.callFake(() => {
          calls.push('post');
          return of({ id: 'new' });
        });
      });

      fixture.componentInstance.removeOptionRow(0);
      fixture.componentInstance.addOptionRow();
      fixture.componentInstance.options.at(0).controls.optionTag.setValue(6);
      fixture.componentInstance.options.at(0).controls.value.setValue('AA');

      await fixture.componentInstance.save();

      expect(calls).toEqual(['delete', 'post']);
    });

    it('reconciles an edited existing option as a PUT and a removed one as a DELETE', async () => {
      const fixture = await createComponent('rule-1', () => {
        tagRulesApiSpy.apiDhcpTagRulesIdGet.and.returnValue(
          of({
            id: 'rule-1',
            name: 'pxe',
            scopeId: null,
            priority: 0,
            isDisabled: false,
            vendorClassIdentifierMatch: null,
            vendorClassIdentifierMatchMode: 'Exact',
            vendorClassEnterpriseNumber: null,
            userClassMatch: null,
            userClassMatchMode: 'Exact',
            relayAgentCircuitIdHex: null,
            relayAgentRemoteIdHex: null,
            relayInterfaceIdHex: null,
            comments: null,
          }),
        );
        tagRulesApiSpy.apiDhcpTagRulesIdPut.and.returnValue(of(undefined));
        tagRuleOptionsApiSpy.apiDhcpTagRulesTagRuleIdOptionsGet.and.returnValue(
          of({
            items: [
              { id: 'kept', tagRuleId: 'rule-1', optionTag: 66, valueHex: '414243' },
              { id: 'removed', tagRuleId: 'rule-1', optionTag: 67, valueHex: '5A5A' },
            ],
            skip: 0,
            take: 500,
            totalCount: 2,
          }),
        );
      });

      expect(fixture.componentInstance.options.length).toBe(2);

      fixture.componentInstance.removeOptionRow(1);

      await fixture.componentInstance.save();

      expect(tagRuleOptionsApiSpy.apiDhcpTagRulesTagRuleIdOptionsIdPut).toHaveBeenCalledWith(
        jasmine.objectContaining({ tagRuleId: 'rule-1', id: 'kept' }),
      );
      expect(tagRuleOptionsApiSpy.apiDhcpTagRulesTagRuleIdOptionsIdDelete).toHaveBeenCalledWith(
        jasmine.objectContaining({ tagRuleId: 'rule-1', id: 'removed' }),
      );
      expect(tagRuleOptionsApiSpy.apiDhcpTagRulesTagRuleIdOptionsPost).not.toHaveBeenCalled();
    });
  });
});
