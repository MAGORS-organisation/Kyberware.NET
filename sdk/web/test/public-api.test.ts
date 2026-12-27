import { describe, expect, it } from 'vitest';

import * as web from '../src/index';
// `npm run typecheck` fails when a type of this list is gone.
import type {
  Channel,
  DevicePlatform,
  DismissReason,
  KyberwareClient,
  KyberwareConfig,
  KyberwareConsent,
  KyberwareErrorCode,
  KyberwareEvent,
  KyberwareEventType,
  LogLevel,
  LoginHintOptions,
  LoginHintResult,
  MatchType,
  PlatformHints,
  PlatformInfo,
  ProblemDocument,
  ResolveLink,
  ResolveOptions,
  ResolveResult,
  SmartBannerHandle,
  SmartBannerOptions,
  SmartBannerStrings,
} from '../src/index';

/** Every public type, so that the import above is used. */
export type PublicTypes = [
  Channel, DevicePlatform, DismissReason, KyberwareClient, KyberwareConfig, KyberwareConsent, KyberwareErrorCode,
  KyberwareEvent, KyberwareEventType, LogLevel, LoginHintOptions, LoginHintResult, MatchType, PlatformHints, PlatformInfo,
  ProblemDocument, ResolveLink, ResolveOptions, ResolveResult, SmartBannerHandle, SmartBannerOptions, SmartBannerStrings,
];

describe('public API', () => {
  it('has these values and no others', () => {
    // Each site can use these names. Do not add the wire format or a helper of the SDK to them.
    expect(Object.keys(web).sort()).toEqual([
      'BANNER_STRINGS', 'CHANNELS', 'KyberwareError', 'PROBLEM_CODES', 'VERSION', 'createKyberware', 'detect',
      'isDeterministic', 'requiresUserTapForAppLink',
    ]);
  });
});
