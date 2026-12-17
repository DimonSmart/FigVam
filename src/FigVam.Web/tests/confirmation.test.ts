import { describe, expect, it, vi } from 'vitest';
import { createConfirmationService } from '../src/ui/confirmation';

describe('confirmation service', () => {
  it('resolves only the current request and publishes both transitions', async () => {
    const service = createConfirmationService(), listener = vi.fn();
    const unsubscribe = service.subscribe(listener);
    const result = service.request('Удалить страницу?\nВсе экраны будут удалены.', {action:'Удалить'});
    const request = service.getSnapshot()!;
    expect(request).toMatchObject({title:'Удалить страницу?',description:'Все экраны будут удалены.',action:'Удалить',destructive:true});
    service.settle(request,true);
    await expect(result).resolves.toBe(true);
    expect(service.getSnapshot()).toBeNull();
    expect(listener).toHaveBeenCalledTimes(2);
    unsubscribe();
  });
  it('cancels on navigation and rejects overlapping requests without replacing the original', async () => {
    const service = createConfirmationService();
    const first = service.request('First?'), stale = service.getSnapshot()!;
    await expect(service.request('Second?')).resolves.toBe(false);
    expect(service.getSnapshot()).toBe(stale);
    service.cancel();
    await expect(first).resolves.toBe(false);
    const next = service.request('Next?');
    service.settle(stale,true);
    expect(service.getSnapshot()?.title).toBe('Next?');
    service.cancel();
    await expect(next).resolves.toBe(false);
  });
});
