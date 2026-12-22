import { FormControl } from '@angular/forms';
import {
  DnssecAlgorithmEnum,
  DnssecKeyDetail,
  DnssecKeyLifecycleStateEnum,
  DnssecKeyRoleEnum,
} from '../../../api-client';
import {
  awaitingParentDsConfirmation,
  canStartRollover,
  dnssecAlgorithmNumber,
  isRsaAlgorithm,
  isSigningProhibited,
  SIGNING_DNSSEC_ALGORITHMS,
  SIGNING_PROHIBITED_DNSSEC_ALGORITHMS,
  lifecycleStateBadgeColor,
  rsaKeySizeValidator,
} from './dnssec-key.model';

/** This helper builds a valid Active ZSK, with the given fields overridden. */
function key(overrides: Partial<DnssecKeyDetail>): DnssecKeyDetail {
  return {
    id: 'key-1',
    zoneId: 'zone-1',
    role: DnssecKeyRoleEnum.Zsk,
    algorithm: DnssecAlgorithmEnum.Ecdsap256Sha256,
    keyTag: 1,
    isRetired: false,
    lifecycleState: DnssecKeyLifecycleStateEnum.Active,
    ...overrides,
  };
}

/**
 * These tests cover the DNSSEC key helpers: RSA detection, badge colors, rollover and DS
 * confirmation eligibility, and IANA algorithm numbers. Plain unit tests.
 */
describe('dnssec-key.model', () => {
  it('isRsaAlgorithm() is true for every RSA-family algorithm', () => {
    expect(isRsaAlgorithm(DnssecAlgorithmEnum.Rsamd5)).toBe(true);
    expect(isRsaAlgorithm(DnssecAlgorithmEnum.Rsasha1)).toBe(true);
    expect(isRsaAlgorithm(DnssecAlgorithmEnum.Rsasha1Nsec3Sha1)).toBe(true);
    expect(isRsaAlgorithm(DnssecAlgorithmEnum.Rsasha256)).toBe(true);
    expect(isRsaAlgorithm(DnssecAlgorithmEnum.Rsasha512)).toBe(true);
  });

  it('isRsaAlgorithm() is false for every non-RSA algorithm family', () => {
    expect(isRsaAlgorithm(DnssecAlgorithmEnum.Dsa)).toBe(false);
    expect(isRsaAlgorithm(DnssecAlgorithmEnum.DsaNsec3Sha1)).toBe(false);
    expect(isRsaAlgorithm(DnssecAlgorithmEnum.EccGost)).toBe(false);
    expect(isRsaAlgorithm(DnssecAlgorithmEnum.Ecdsap256Sha256)).toBe(false);
    expect(isRsaAlgorithm(DnssecAlgorithmEnum.Ecdsap384Sha384)).toBe(false);
    expect(isRsaAlgorithm(DnssecAlgorithmEnum.Ed25519)).toBe(false);
    expect(isRsaAlgorithm(DnssecAlgorithmEnum.Ed448)).toBe(false);
  });

  it('lifecycleStateBadgeColor() maps every real lifecycle state to a distinct badge color', () => {
    expect(lifecycleStateBadgeColor(DnssecKeyLifecycleStateEnum.Active)).toBe('success');
    expect(lifecycleStateBadgeColor(DnssecKeyLifecycleStateEnum.Published)).toBe('info');
    expect(lifecycleStateBadgeColor(DnssecKeyLifecycleStateEnum.DoubleSignature)).toBe('warning');
    expect(lifecycleStateBadgeColor(DnssecKeyLifecycleStateEnum.Retired)).toBe('secondary');
    expect(lifecycleStateBadgeColor(DnssecKeyLifecycleStateEnum.Removed)).toBe('dark');
  });

  it('lifecycleStateBadgeColor() falls back to a neutral color for an unset state', () => {
    expect(lifecycleStateBadgeColor(undefined)).toBe('secondary');
  });

  it('canStartRollover() is true only for a key currently Active', () => {
    expect(canStartRollover(key({ lifecycleState: DnssecKeyLifecycleStateEnum.Active }))).toBe(
      true,
    );
    expect(canStartRollover(key({ lifecycleState: DnssecKeyLifecycleStateEnum.Published }))).toBe(
      false,
    );
    expect(
      canStartRollover(key({ lifecycleState: DnssecKeyLifecycleStateEnum.DoubleSignature })),
    ).toBe(false);
    expect(canStartRollover(key({ lifecycleState: DnssecKeyLifecycleStateEnum.Retired }))).toBe(
      false,
    );
    expect(canStartRollover(key({ lifecycleState: DnssecKeyLifecycleStateEnum.Removed }))).toBe(
      false,
    );
  });

  it('awaitingParentDsConfirmation() is true only for an unconfirmed KSK mid-rollover', () => {
    expect(
      awaitingParentDsConfirmation(
        key({
          role: DnssecKeyRoleEnum.Ksk,
          lifecycleState: DnssecKeyLifecycleStateEnum.DoubleSignature,
          parentDsConfirmedAtUtc: null,
        }),
      ),
    ).toBe(true);
  });

  it('awaitingParentDsConfirmation() is false for a ZSK, even mid-rollover', () => {
    expect(
      awaitingParentDsConfirmation(
        key({
          role: DnssecKeyRoleEnum.Zsk,
          lifecycleState: DnssecKeyLifecycleStateEnum.DoubleSignature,
          parentDsConfirmedAtUtc: null,
        }),
      ),
    ).toBe(false);
  });

  it('awaitingParentDsConfirmation() is false for a KSK not currently mid-rollover', () => {
    expect(
      awaitingParentDsConfirmation(
        key({
          role: DnssecKeyRoleEnum.Ksk,
          lifecycleState: DnssecKeyLifecycleStateEnum.Active,
          parentDsConfirmedAtUtc: null,
        }),
      ),
    ).toBe(false);
  });

  it('awaitingParentDsConfirmation() is false once already confirmed', () => {
    expect(
      awaitingParentDsConfirmation(
        key({
          role: DnssecKeyRoleEnum.Ksk,
          lifecycleState: DnssecKeyLifecycleStateEnum.DoubleSignature,
          parentDsConfirmedAtUtc: '2026-09-17T00:00:00Z',
        }),
      ),
    ).toBe(false);
  });

  it('dnssecAlgorithmNumber() gives the IANA number a DS record carries', () => {
    expect(dnssecAlgorithmNumber(DnssecAlgorithmEnum.Rsasha256)).toBe(8);
    expect(dnssecAlgorithmNumber(DnssecAlgorithmEnum.Ecdsap256Sha256)).toBe(13);
    expect(dnssecAlgorithmNumber(DnssecAlgorithmEnum.Ed448)).toBe(16);
    expect(dnssecAlgorithmNumber(undefined)).toBeNull();
  });
});

describe('signing-prohibited DNSSEC algorithms', () => {
  it('lists exactly the six algorithms the server never signs with', () => {
    expect([...SIGNING_PROHIBITED_DNSSEC_ALGORITHMS].map((a) => dnssecAlgorithmNumber(a))).toEqual([
      1, 3, 5, 6, 7, 12,
    ]);
  });

  it('offers every other algorithm for signing', () => {
    expect(SIGNING_DNSSEC_ALGORITHMS.map((a) => dnssecAlgorithmNumber(a))).toEqual([
      8, 10, 13, 14, 15, 16,
    ]);
    expect(isSigningProhibited(DnssecAlgorithmEnum.Rsasha1)).toBe(true);
    expect(isSigningProhibited(DnssecAlgorithmEnum.Ed25519)).toBe(false);
  });
});

describe('rsaKeySizeValidator', () => {
  const error = (value: number | null) => rsaKeySizeValidator(new FormControl(value));

  it('accepts 0, the bounds and the multiples of 64 between them', () => {
    for (const size of [0, 2048, 2112, 3072, 4096]) expect(error(size)).toBeNull();
  });

  it('rejects sizes below, above or between the 64-bit steps, and an empty field', () => {
    for (const size of [512, 1024, 2047, 2056, 4160, 8192, -64, 2048.5, null]) {
      expect(error(size)).toEqual({ rsaKeySize: true });
    }
  });
});
