import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

function addElement(tag: string, attributes: Record<string, string>): Element {
  const element = document.createElement(tag);
  for (const [key, value] of Object.entries(attributes)) element.setAttribute(key, value);
  document.head.appendChild(element);
  return element;
}

/** Adds the script element that runs. jsdom sets `currentScript` only for a script that it runs itself. */
function addScript(attributes: Record<string, string>): void {
  const script = addElement('script', attributes) as HTMLScriptElement;
  vi.spyOn(Document.prototype, 'currentScript', 'get').mockReturnValue(script);
}

const OTHER = { 'data-endpoint': 'https://other.example.sk', 'data-sdk-key': 'kybsdk_other', 'data-banner': 'true' };

describe('global IIFE entry', () => {
  beforeEach(() => {
    vi.resetModules();
    document.head.innerHTML = '';
    document.body.innerHTML = '';
    localStorage.clear();
    sessionStorage.clear();
  });

  afterEach(async () => {
    const mod = await import('../src/global');
    mod.getInstance()?.destroy();
    vi.restoreAllMocks();
  });

  it('boots from data-endpoint / data-sdk-key / data-banner on its own script tag', async () => {
    addScript({
      'data-endpoint': 'https://links.example.sk',
      'data-sdk-key': 'kybsdk_test',
      'data-banner': JSON.stringify({ appName: 'Zak', openUrl: 'https://links.example.sk/aB3xK9pQ', showOn: ['other', 'desktop', 'ios', 'android'] }),
    });

    const mod = await import('../src/global');
    const instance = mod.getInstance();

    expect(instance).not.toBeNull();
    expect(instance!.version).toBe(mod.VERSION);
    expect(instance!.getConsent()).toEqual({ analytics: false, attribution: false });
    const host = document.querySelector('[data-kyberware-banner]')!;
    expect(host).not.toBeNull();
    expect(host.shadowRoot!.querySelector('a.cta')!.textContent).toBe('Open');
    const { boot } = await import('../src/boot');
    expect(boot()).toBe(instance);
  });

  it('data-banner="true" uses the page title and URL', async () => {
    document.title = 'Zak – promo';
    addScript({
      'data-endpoint': 'https://links.example.sk',
      'data-sdk-key': 'kybsdk_test',
      'data-banner': 'true',
    });
    const mod = await import('../src/global');
    const kyberware = mod.getInstance()!;
    const handle = kyberware.showSmartBanner({ appName: document.title, openUrl: location.href, showOn: ['other'] });
    expect(handle).not.toBeNull();
    expect(handle!.shadowRoot.querySelector('.n')!.textContent).toBe('Zak – promo');
  });

  it('starts nothing without a script element that runs, and says so one time', async () => {
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => undefined);
    addElement('script', OTHER);
    const mod = await import('../src/global');
    expect(mod.getInstance()).toBeNull();
    expect(document.querySelector('[data-kyberware-banner]')).toBeNull();
    expect(warn).toHaveBeenCalledTimes(1);
    expect(warn.mock.calls[0]!.join(' ')).toContain('type="module"');
  });

  it('takes no attribute of another script when its own has none', async () => {
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => undefined);
    addElement('script', OTHER);
    addScript({});
    const mod = await import('../src/global');
    expect(mod.getInstance()).toBeNull();
    expect(warn).not.toHaveBeenCalled();
  });

  it('takes no configuration from an element with the name currentScript', async () => {
    vi.spyOn(console, 'warn').mockImplementation(() => undefined);
    addElement('img', { name: 'currentScript', ...OTHER });
    const mod = await import('../src/global');
    expect(mod.getInstance()).toBeNull();
  });

  it('starts from its own script element beside an element with the name currentScript', async () => {
    const fetchMock = vi.spyOn(globalThis, 'fetch').mockResolvedValue(new Response('{}', { status: 404 }));
    addElement('img', { name: 'currentScript', ...OTHER });
    addScript({ 'data-endpoint': 'https://links.example.sk', 'data-sdk-key': 'kybsdk_test' });
    const kyberware = (await import('../src/global')).getInstance()!;
    kyberware.setConsent({ analytics: true, attribution: true });
    await kyberware.resolve().catch(() => undefined);
    expect(new URL(fetchMock.mock.calls[0]![0] as string).origin).toBe('https://links.example.sk');
  });

  it('starts from a script element that another page created', async () => {
    const frame = document.createElement('iframe');
    document.body.appendChild(frame);
    const script = frame.contentDocument!.createElement('script');
    expect(script).not.toBeInstanceOf(HTMLScriptElement);
    script.dataset.endpoint = 'https://links.example.sk';
    script.dataset.sdkKey = 'kybsdk_test';
    vi.spyOn(Document.prototype, 'currentScript', 'get').mockReturnValue(script);
    expect((await import('../src/global')).getInstance()).not.toBeNull();
  });

  it('accepts only a script element', async () => {
    vi.spyOn(console, 'warn').mockImplementation(() => undefined);
    vi.spyOn(Document.prototype, 'currentScript', 'get').mockReturnValue(addElement('img', OTHER) as HTMLScriptElement);
    const mod = await import('../src/global');
    expect(mod.getInstance()).toBeNull();
  });

  it('starts, and shows no banner, when an element has the name title', async () => {
    const error = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    addElement('img', { name: 'title' });
    addScript({ ...OTHER, 'data-endpoint': 'https://links.example.sk' });
    const mod = await import('../src/global');
    expect(mod.getInstance()).not.toBeNull();
    expect(document.querySelector('[data-kyberware-banner]')).toBeNull();
    expect(error).toHaveBeenCalledTimes(1);
  });

  it('exposes the public names and no others', async () => {
    const mod = await import('../src/global');
    expect(Object.keys(mod).sort()).toEqual([
      'CHANNELS', 'KyberwareError', 'PROBLEM_CODES', 'VERSION', 'createKyberware', 'detect', 'getInstance', 'isDeterministic',
    ]);
  });
});
