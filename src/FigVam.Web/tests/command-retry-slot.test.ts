import { describe,expect,it } from 'vitest';
import { createDocumentCommand } from '../src/api/document-commands';
import { createCommandRetrySlot } from '../src/app/command-retry-slot';

describe('command retry slot',()=>{
  it('keeps the original intent until confirmed and synchronized',()=>{
    const slot=createCommandRetrySlot<string>();
    const create=()=>({operation:createDocumentCommand('doc','rename-document',{name:'name'},'id'),value:'root'});
    const entry=slot.prepare('doc','intent',create);
    slot.settle(entry,{kind:'uncertain',error:new Error('lost response')});
    expect(slot.prepare('doc','intent',()=>{throw new Error('must not create another operation');})).toBe(entry);
    expect(()=>slot.prepare('doc','different',create)).toThrow();
    slot.settle(entry,{kind:'conflict',error:new Error('conflict')});
    expect(slot.prepare('doc','different',create)).not.toBe(entry);
    slot.discard('doc');
    expect(slot.prepare('next','intent',create).documentId).toBe('next');
  });
});
