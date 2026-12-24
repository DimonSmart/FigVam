import qrcode from 'qrcode-generator';

// The invite secret is a fragment, not a query parameter: it never reaches
// the web server or proxy access logs. The browser sends it in a CSRF POST.
export function registrationLink(origin: string, code: string): string {
  const url = new URL('/', origin);
  url.hash = 'invite=' + encodeURIComponent(code);
  return url.href;
}
export function readRegistrationCode(hash: string): string | null {
  const value = new URLSearchParams(hash.startsWith('#') ? hash.slice(1) : hash).get('invite');
  return value;
}
export function consumeRegistrationCode(): string | null {
  const code = readRegistrationCode(location.hash);
  if (code !== null) history.replaceState(history.state, '', location.pathname + location.search);
  return code;
}
export function invitationQr(link: string): { size: number; path: string } {
  const qr = qrcode(0, 'M');
  qr.addData(link, 'Byte');
  qr.make();
  const modules = qr.getModuleCount();
  const path: string[] = [];
  for (let row = 0; row < modules; row++)
    for (let col = 0; col < modules; col++)
      if (qr.isDark(row, col)) path.push('M' + (col + 4) + ' ' + (row + 4) + 'h1v1h-1z');
  return { size: modules + 8, path: path.join('') };
}
