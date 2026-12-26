import { describe,expect,it } from 'vitest';
import { readdirSync,readFileSync } from 'node:fs';
import { join } from 'node:path';
import ts from 'typescript';
import { messages as en } from '../src/i18n/en';
import { messages as ru } from '../src/i18n/ru';
import { messages as es } from '../src/i18n/es';
import { supportedLanguage,translateMessage } from '../src/i18n/language';

function sourceFiles(root:string):string[]{
  return readdirSync(root,{withFileTypes:true}).flatMap(entry=>{
    const path=join(root,entry.name);
    return entry.isDirectory()?(entry.name==='i18n'?[]:sourceFiles(path)):
      /\.tsx?$/.test(path)&&!path.endsWith('.generated.ts')&&!path.endsWith('.d.ts')?[path]:[];
  });
}
const placeholders=(s:string)=>Array.from(s.matchAll(/\{\d+\}/g),m=>m[0]).sort();
describe('FigVam localization',()=>{
  it('accepts English, Russian and Spanish',()=>{
    expect(['ru-RU','en-US','es-ES','EN-gb','fr-FR',undefined].map(supportedLanguage)).toEqual(['ru','en','es','en',undefined,undefined]);
  });
  it('interpolates values without translating or parsing authored content',()=>{
    expect(translateMessage('en','Страница {0}',3)).toBe('Page 3');
    expect(translateMessage('ru','Страница {0}',3)).toBe('Страница 3');
    expect(translateMessage('es','Страница {0}',3)).toBe('Página 3');
    const authored='Документы {0} <script>';
    expect(translateMessage('en','Слои · {0}',authored)).toContain(authored);
    expect(translateMessage('en','unknown authored content')).toBe('unknown authored content');
  });
  it('keeps new JSX text and accessible labels in the catalog',()=>{
    // Deliberately untranslated protocol identifiers, units, examples, and language autonyms.
    const technical=new Set(['px','Playground /','Playground','Preview','Aa','B)','; x=',', y=',
      'true','false','CSV','JSON (.json)','NormalizedValue (number)','NormalizedValue (percent)',
      '[{"type":"property","name":"items"}]','[{"type":"property","name":"image"}]',
      'TabControl','ID','figvam','client-name','Markdown','v','DSL','English','Русский','Español','HEX','OK','A']);
    const untranslated:string[]=[];
    for(const path of sourceFiles(join(process.cwd(),'src'))){
      const tree=ts.createSourceFile(path,readFileSync(path,'utf8'),ts.ScriptTarget.Latest,true);
      function visit(node:ts.Node){
        if(ts.isJsxText(node)||ts.isStringLiteral(node)&&ts.isJsxAttribute(node.parent)&&
          ['aria-label','title','placeholder','alt'].includes(node.parent.name.getText(tree))){
          const text=node.text.trim();
          if(/[A-Za-zА-Яа-яЁё]/.test(text)&&!technical.has(text))untranslated.push(path+': '+text);
        }
        ts.forEachChild(node,visit);
      }
      visit(tree);
    }
    expect(untranslated).toEqual([]);
  });
  it('preserves placeholders and checks every statically declared UI message',()=>{
    for(const catalog of [en,ru,es])
      for(const [source,target] of Object.entries(catalog)){
        expect(target.trim(),source).not.toBe('');
        expect(placeholders(target),source).toEqual(placeholders(source));
      }
    expect(Object.keys(es).sort()).toEqual([...new Set([...Object.keys(en),...Object.keys(ru)])].sort());
    const missing:string[]=[];
    for(const path of sourceFiles(join(process.cwd(),'src'))){
      const tree=ts.createSourceFile(path,readFileSync(path,'utf8'),ts.ScriptTarget.Latest,true);
      function visit(node:ts.Node){
        if(ts.isCallExpression(node)&&ts.isIdentifier(node.expression)&&['translate','t'].includes(node.expression.text)){
          const arg=node.arguments[0];
          if(arg&&ts.isStringLiteral(arg)){
            const key=arg.text;
            if(!Object.hasOwn(/[А-Яа-яЁё]/.test(key)?en:ru,key))
              missing.push(path+': '+key);
          }
        }
        ts.forEachChild(node,visit);
      }
      visit(tree);
    }
    expect(missing).toEqual([]);
  });
});
