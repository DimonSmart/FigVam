import { t as translate } from "../i18n/language";
import type { CommandState, DocumentCommandOperation } from '../api/document-commands';

interface Entry<T> { documentId:string; key:string; operation:DocumentCommandOperation; value:T }

/** Retain the immutable operation until its rejection or successful synchronization.
 * A later, different intent cannot silently replace an uncertain write. */
export function createCommandRetrySlot<T>() {
  let entry:Entry<T>|null=null;
  return {
    prepare(documentId:string,key:string,create:()=>{operation:DocumentCommandOperation;value:T}):Entry<T> {
      if(entry){
        if(entry.documentId===documentId&&entry.key===key)return entry;
        throw new Error(translate("Сначала подтвердите результат предыдущей команды либо обновите документ."));
      }
      entry={documentId,key,...create()};
      return entry;
    },
    settle(current:Entry<T>,state:CommandState){
      if(entry===current&&(state.kind==='rejected'||state.kind==='conflict'||state.kind==='confirmed'&&state.synchronization==='synced'))entry=null;
    },
    discard(documentId?:string){if(documentId===undefined||entry?.documentId===documentId)entry=null;}
  };
}
