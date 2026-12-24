import {describe,expect,it} from 'vitest';
import {invitationQr,readRegistrationCode,registrationLink} from '../src/features/home/registration-invitation';
describe('registration invitation links',()=>{
  it('keeps the secret exclusively in a URL fragment',()=>{
    const link=new URL(registrationLink('https://figvam.example', 'abc_123'));
    expect(link.origin).toBe('https://figvam.example');
    expect(link.pathname).toBe('/');
    expect(link.search).toBe('');
    expect(readRegistrationCode(link.hash)).toBe('abc_123');
    expect(readRegistrationCode('#content')).toBeNull();
  });
  it('builds a QR matrix with a four-module quiet zone',()=>{
    const qr=invitationQr(registrationLink('https://figvam.example','a'.repeat(43)));
    expect(qr.size).toBeGreaterThan(21+8);
    expect(qr.path.startsWith('M4 4h1v1h-1z')).toBe(true);
    expect(qr.path).toContain('M4 10h1v1h-1z');
  });
});
